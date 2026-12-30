using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private bool _ownedLayoutBusy;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    private OwnedWindowFrame? MeasureOwnWindow()
    {
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == 0 || GetWindowThreadProcessId(hwnd, out uint owner) == 0 ||
            owner != Environment.ProcessId ||
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })
            return null;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.None);
        if (area is null) return null;
        var location = AppWindow.Position;
        var size = AppWindow.Size;
        var work = area.WorkArea;
        var outer = area.OuterBounds;
        // WorkArea offsets are relative to this display, while AppWindow
        // positions and MoveAndResize use absolute screen coordinates.
        var frame = new OwnedWindowFrame(new(location.X, location.Y, size.Width, size.Height),
            new(outer.X + work.X, outer.Y + work.Y, work.Width, work.Height), area.DisplayId.Value, GetDpiForWindow(hwnd));
        return frame.Valid ? frame : null;
    }

    private async Task ShowOwnedLayoutAsync()
    {
        if (_ownedLayoutBusy || _lifetime.IsCancellationRequested || !_insideHome ||
            _openFileRequest is not null || Surface.XamlRoot is null || !FileCommandAvailable) return;
        _ownedLayoutBusy = true;
        RefreshFileCommand();
        var token = _lifetime.Token;
        var homeRoute = _homeFocusRoute;
        bool InThisHome() => !token.IsCancellationRequested && _insideHome && _homeFocusRoute == homeRoute &&
            Surface.XamlRoot is not null;
        string idle = Local("Save or review its position and size. Other apps are not affected.",
            "احفظ موضعها وحجمها أو راجعهما. لا تتأثر التطبيقات الأخرى.");
        string status = idle;

        void Stage(string message)
        {
            status = message;
            if (InThisHome()) _home?.SetOwnedLayoutStatus(message, busy: true);
        }

        try
        {
            Stage(Local("Reading this preview’s layout…", "جارٍ قراءة تخطيط هذه المعاينة…"));
            var workspace = OwnedWindowWorkspace.OpenPreviewProfile();
            var state = await Task.Run(workspace.ReadState, token);
            if (!InThisHome()) return;

            var content = LayoutText(
                Local("This tool affects only this window. It cannot move, start or reopen another app.",
                    "تؤثر الأداة على هذه النافذة وحدها. لا يمكنها نقل تطبيق آخر أو فتحه من جديد."),
                state.Saved is { } existing
                    ? Local($"Saved {existing.CapturedAt.ToLocalTime().ToString("g", _culture)} · {Dimensions(existing.Window)}",
                        $"تم الحفظ في {existing.CapturedAt.ToLocalTime().ToString("g", _culture)} · {Dimensions(existing.Window)}")
                    : Local("No layout saved. Resize or move this window first, then save it here.",
                        "لا يوجد تخطيط محفوظ. غيّر موضع هذه النافذة أو حجمها أولاً ثم احفظه هنا."));
            if (state.LastReceipt is { } earlier)
                AddReceipt(content, earlier);
            var choose = LayoutDialog(Local("Window layout", "تخطيط النافذة"), content,
                Local("Close", "إغلاق"), "OwnLayoutDialog");
            choose.PrimaryButtonText = state.Saved is null
                ? Local("Save current layout", "حفظ التخطيط الحالي")
                : Local("Replace saved layout", "استبدال التخطيط المحفوظ");
            if (state.Saved is not null) choose.SecondaryButtonText = Local("Review saved layout", "مراجعة التخطيط المحفوظ");
            if (state.Saved is not null)
                content.Children.Add(LayoutLine(Local("Replacing the saved position does not delete prior move receipts.",
                    "استبدال الموضع المحفوظ لا يحذف إيصالات النقل السابقة.")));
            var choice = await choose.ShowAsync();
            status = idle;
            if (!InThisHome()) return;

            if (choice == ContentDialogResult.Primary)
            {
                if (MeasureOwnWindow() is not { } frame)
                {
                    status = OwnWindowOutOfBounds();
                    await LayoutNoticeAsync(status);
                    return;
                }
                Stage(Local("Protecting the saved layout locally…", "جارٍ حماية التخطيط المحفوظ محليًا…"));
                var saved = await Task.Run(() => workspace.SaveOwnedLayout(frame, state.Saved), token);
                if (!InThisHome()) return;
                status = Local($"Layout saved · {Dimensions(saved.Window)}. Nothing moved.",
                    $"تم حفظ التخطيط · {Dimensions(saved.Window)}. لم يُنقل شيء.");
                await LayoutNoticeAsync(status);
                return;
            }
            if (choice != ContentDialogResult.Secondary || state.Saved is not { } capture) return;

            if (MeasureOwnWindow() is not { } before)
            {
                status = OwnWindowOutOfBounds();
                await LayoutNoticeAsync(status);
                return;
            }
            if (!before.SameDisplayAs(capture.Window))
            {
                status = Local("The display, scale or available desktop area changed. Save a new layout here.",
                    "تغيّرت الشاشة أو نسبة التحجيم أو المساحة المتاحة. احفظ تخطيطًا جديدًا هنا.");
                await LayoutNoticeAsync(status);
                return;
            }
            if (before.Matches(capture.Window))
            {
                status = Local("This window already matches the saved layout. Nothing moved.",
                    "تطابق النافذة التخطيط المحفوظ بالفعل. لم يُنقل شيء.");
                await LayoutNoticeAsync(status);
                return;
            }

            var review = LayoutDialog(Local("Review one window move", "مراجعة نقل نافذة واحدة"),
                LayoutText(
                    Local($"Current layout: {Dimensions(before)} at ({before.Bounds.X}, {before.Bounds.Y})",
                        $"التخطيط الحالي: {Dimensions(before)} عند ({before.Bounds.X}، {before.Bounds.Y})"),
                    Local($"Saved layout: {Dimensions(capture.Window)} at ({capture.Window.Bounds.X}, {capture.Window.Bounds.Y})",
                        $"التخطيط المحفوظ: {Dimensions(capture.Window)} عند ({capture.Window.Bounds.X}، {capture.Window.Bounds.Y})"),
                    Local("Only this preview window will move. A protected copy of its current layout is saved first.",
                        "ستُنقل نافذة المعاينة هذه وحدها. تُحفظ أولًا نسخة محمية من تخطيطها الحالي.")),
                Local("Cancel", "إلغاء"), "OwnLayoutReviewDialog");
            review.PrimaryButtonText = Local("Move this window", "نقل هذه النافذة");
            if (await review.ShowAsync() != ContentDialogResult.Primary || !InThisHome()) return;

            if (MeasureOwnWindow() is not { } afterReview)
            {
                status = OwnWindowOutOfBounds();
                await LayoutNoticeAsync(status);
                return;
            }
            Stage(Local("Verifying approval and saving the previous layout…", "جارٍ التحقق من الموافقة وحفظ التخطيط السابق…"));
            var claim = await Task.Run(() => workspace.ClaimReviewedMove(capture, before, afterReview), token);
            using var ticket = claim.Move;
            if (ticket is null)
            {
                status = Local("The window or saved layout changed. Review it again. Nothing moved.",
                    "تغيّرت النافذة أو تغيّر التخطيط المحفوظ. راجعه مجددًا. لم يُنقل شيء.");
                if (InThisHome()) await LayoutNoticeAsync(status);
                return;
            }

            // The claim wrote the pre-move checkpoint before this point. Never
            // call a window method with a changed HWND, desktop or geometry.
            if (!InThisHome() || MeasureOwnWindow() is not { } checkedWindow || !checkedWindow.Matches(afterReview))
            {
                await Task.Run(ticket.MarkNotStarted);
                status = Local("Window changed before movement. Nothing moved.", "تغيّرت النافذة قبل النقل. لم يُنقل شيء.");
                return;
            }

            Stage(Local("Moving only this preview window…", "جارٍ نقل نافذة المعاينة وحدها…"));
            var target = ticket.Target.Bounds;
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(target.X, target.Y, target.Width, target.Height));
            await Task.Run(ticket.MarkRequested); // one caller, no retry after a side effect or failure
            Stage(Local("Checking the result on screen…", "جارٍ التحقق من النتيجة على الشاشة…"));
            for (int i = 0; i < 12 && !token.IsCancellationRequested; i++)
            {
                if (MeasureOwnWindow() is { } moved && ticket.Target.Matches(moved))
                {
                    await Task.Run(() => ticket.MarkVerified(moved));
                    break;
                }
                await Task.Delay(70);
            }
            status = DescribeOutcome(ticket.Receipt.Outcome);
            if (InThisHome())
            {
                var result = LayoutText(status);
                AddReceipt(result, ticket.Receipt, includeOutcome: false);
                await LayoutDialog(Local("Window move receipt", "إيصال نقل النافذة"), result, Local("Done", "تم"),
                    "OwnLayoutReceiptDialog").ShowAsync();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            COMException or ArgumentException or InvalidOperationException)
        {
            status = Local("Could not finish or verify this layout action. It will not be retried automatically.",
                "تعذّر إنهاء إجراء التخطيط أو التحقق منه. لن تتم إعادة المحاولة تلقائيًا.");
            if (InThisHome()) await LayoutNoticeAsync(status);
        }
        finally
        {
            _ownedLayoutBusy = false;
            if (!token.IsCancellationRequested)
            {
                _home?.SetOwnedLayoutStatus(status, busy: false);
                RefreshFileCommand();
            }
            if (InThisHome())
            {
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (InThisHome()) _home?.FocusOwnedLayout();
                });
            }
        }
    }

    private string Dimensions(OwnedWindowFrame frame) => $"{frame.Bounds.Width} × {frame.Bounds.Height}";

    private string OwnWindowOutOfBounds() => Local(
        "Return this preview window to normal size, fully on the current display, then try again.",
        "أعد نافذة المعاينة إلى حجمها العادي وضعها بالكامل على الشاشة الحالية، ثم حاول مجددًا.");

    private string DescribeOutcome(OwnedMoveOutcome outcome) => outcome switch
    {
        OwnedMoveOutcome.Verified => Local("Verified: this preview window matches the saved layout.",
            "تم التحقق: تطابق نافذة المعاينة التخطيط المحفوظ."),
        OwnedMoveOutcome.Requested => Local("Windows accepted the request, but the window’s final layout was not verified. It will not be retried.",
            "قبِل ويندوز الطلب لكن تعذّر التحقق من التخطيط النهائي للنافذة. لن تتم إعادة المحاولة."),
        OwnedMoveOutcome.NotStarted => Local("The window move was not started.", "لم يبدأ نقل النافذة."),
        _ => Local("The previous window move was interrupted. Its outcome is unknown and it will not restart.",
            "انقطع نقل النافذة السابقة. نتيجته غير معروفة ولن يُستأنف تلقائيًا.")
    };

    private void AddReceipt(StackPanel content, OwnedLayoutReceipt receipt, bool includeOutcome = true)
    {
        if (includeOutcome) content.Children.Add(LayoutLine(DescribeOutcome(receipt.Outcome)));
        if (receipt.PreviousForUndo is not { } previous) return;
        var review = new Button { Content = Local("Review previous layout", "مراجعة التخطيط السابق") };
        AutomationProperties.SetAutomationId(review, "OwnLayoutReviewUndo");
        var before = LayoutLine(Local($"Before this move: {Dimensions(previous)} at ({previous.Bounds.X}, {previous.Bounds.Y}). Reviewing it does not move the window.",
            $"قبل هذا النقل: {Dimensions(previous)} عند ({previous.Bounds.X}، {previous.Bounds.Y}). لا تؤدي مراجعته إلى نقل النافذة."));
        AutomationProperties.SetLiveSetting(before, AutomationLiveSetting.Polite);
        before.Visibility = Visibility.Collapsed;
        review.Click += (_, _) => before.Visibility = Visibility.Visible;
        content.Children.Add(review);
        content.Children.Add(before);
    }

    private static TextBlock LayoutLine(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static StackPanel LayoutText(params string[] lines)
    {
        var text = new StackPanel { Spacing = 9, MaxWidth = 430 };
        foreach (var line in lines) text.Children.Add(LayoutLine(line));
        return text;
    }

    private ContentDialog LayoutDialog(string title, StackPanel content, string close, string automationId)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Surface.XamlRoot,
            Title = title,
            Content = content,
            CloseButtonText = close,
            DefaultButton = ContentDialogButton.Close,
            FlowDirection = Surface.FlowDirection,
            RequestedTheme = Surface.ActualTheme
        };
        AutomationProperties.SetAutomationId(dialog, automationId);
        return dialog;
    }

    private async Task LayoutNoticeAsync(string message)
    {
        if (!_lifetime.IsCancellationRequested && Surface.XamlRoot is not null)
            await LayoutDialog(Local("Window layout", "تخطيط النافذة"), LayoutText(message), Local("Done", "تم"),
                "OwnLayoutNotice").ShowAsync();
    }
}
