#if SESSION_RECOVERY_DESKTOP_TEST
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;
using SessionRecovery.Presentation;
using Windows.ApplicationModel.DataTransfer;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private Button? _desktopSupportButton;
    private ContentDialog? _desktopSupportDialog;
    private DesktopTestSupportReview? _desktopSupportReview;

    private bool MayReviewDesktopReport => DesktopTestBuild.Active && _profile == CaptureDataProfile.DesktopTest
        && _visiblePage && _phase == Phase.History && !_windowToken.IsCancellationRequested;

    partial void ConfigureDesktopTestReport()
    {
        if (!DesktopTestBuild.Active || _profile != CaptureDataProfile.DesktopTest ||
            CaptureActions.Child is not StackPanel actions) return;
        var button = new Button
        {
            Content = L("Support report", "تقرير الدعم"),
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(button, "LocalDesktopSupportReport");
        button.Click += ShowDesktopTestReport;
        _desktopSupportButton = button;
        ConfigureProtection(actions, button);
        ConfigureOrganizer(actions);
    }

    partial void UpdateDesktopTestReport()
    {
        UpdateOrganizer();
        if (_utilities != null) _utilities.Visibility = MayReviewDesktopReport ? Visibility.Visible : Visibility.Collapsed;
        if (_desktopSupportButton is { } button)
            button.Visibility = MayReviewDesktopReport ? Visibility.Visible : Visibility.Collapsed;
        if (MayReviewDesktopReport || _desktopSupportDialog is not { } dialog) return;
        _desktopSupportReview?.Retire();
        _desktopSupportReview = null;
        _desktopSupportDialog = null;
        try { dialog.Hide(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // The root may already be closing. The preview was retired above.
        }
    }

    private async void ShowDesktopTestReport(object sender, RoutedEventArgs args)
    {
        if (!MayReviewDesktopReport || _desktopSupportDialog is not null || XamlRoot is not { } xamlRoot)
            return;

        var reportReview = new DesktopTestSupportReview();
        DesktopTestSupportPreview? reviewed = null;
        var capture = ReportChoice(L("Capture result", "نتيجة الالتقاط"),
            L("Not run", "لم يُشغّل"), L("The app showed Saved", "عرض التطبيق رسالة الحفظ"),
            L("The app showed unavailable", "عرض التطبيق أن الالتقاط غير متاح"));
        var restore = ReportChoice(L("Restore confirmation", "تأكيد الاستعادة"),
            L("Not run", "لم تُشغّل"), L("Saw review only", "عرضت المراجعة فقط"),
            L("Declined", "رفضت الاستعادة"), L("Confirmed", "أكّدت الاستعادة"));
        var visible = ReportChoice(L("What opened after confirming?", "ما الذي فُتح بعد التأكيد؟"),
            L("Not observed", "لم ألاحظ النتيجة"), L("Nothing opened", "لم يُفتح شيء"),
            L("Some items opened", "فُتحت بعض العناصر"), L("Expected items opened", "فُتحت العناصر المتوقعة"));
        visible.IsEnabled = false;
        var generate = new Button { Content = L("Generate report", "إنشاء التقرير") };
        var copy = new Button { Content = L("Copy report", "نسخ التقرير"), IsEnabled = false };
        AutomationProperties.SetAutomationId(generate, "LocalDesktopSupportGenerate");
        AutomationProperties.SetAutomationId(copy, "LocalDesktopSupportCopy");

        var status = ReportText(L("Nothing has been copied.", "لم يُنسخ شيء."));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var reportText = ReportText("");
        reportText.FlowDirection = FlowDirection.LeftToRight;
        reportText.IsTextSelectionEnabled = false;
        AutomationProperties.SetAutomationId(reportText, "LocalDesktopSupportPreview");

        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        commands.Children.Add(generate);
        commands.Children.Add(copy);
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(ReportText(L(
            "Describe one trial using the choices below, or leave them unknown. Review the report before copying. It is not sent anywhere.",
            "صِف تجربة واحدة باستخدام الخيارات، أو اتركها غير معروفة. راجع التقرير قبل نسخه. لن يُرسل إلى أي مكان.")));
        content.Children.Add(capture);
        content.Children.Add(restore);
        content.Children.Add(visible);
        content.Children.Add(commands);
        content.Children.Add(status);
        content.Children.Add(ReportText(L("Report preview", "معاينة التقرير")));
        content.Children.Add(reportText);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = L("Desktop Test support report", "تقرير دعم نسخة الاختبار"),
            Content = new ScrollViewer
            {
                Content = content, MaxHeight = 445,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = L("Close", "إغلاق"),
            DefaultButton = ContentDialogButton.Close,
            FlowDirection = _culture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        AutomationProperties.SetAutomationId(dialog, "LocalDesktopSupportDialog");

        bool Current() => MayReviewDesktopReport && ReferenceEquals(_desktopSupportDialog, dialog);
        void Invalidate(bool retired)
        {
            if (retired) reportReview.Retire();
            else reportReview.Invalidate();
            reviewed = null;
            copy.IsEnabled = false;
            reportText.Text = "";
        }
        void AnswersChanged(object changed, SelectionChangedEventArgs change)
        {
            Invalidate(false);
            if (Current())
                status.Text = L("Choices changed. Generate a new preview.", "تغيّرت الاختيارات. أنشئ معاينة جديدة.");
        }

        capture.SelectionChanged += AnswersChanged;
        restore.SelectionChanged += (changed, change) =>
        {
            visible.IsEnabled = restore.SelectedIndex == 4; // Confirmed
            if (!visible.IsEnabled) visible.SelectedIndex = 0;
            AnswersChanged(changed, change);
        };
        visible.SelectionChanged += AnswersChanged;
        generate.Click += (_, _) =>
        {
            if (!Current()) return;
            var notes = new DesktopTestOperatorNotes(
                Choice(capture, DesktopTestCaptureObservation.Unknown, DesktopTestCaptureObservation.NotRun,
                    DesktopTestCaptureObservation.SavedShown, DesktopTestCaptureObservation.UnavailableShown),
                Choice(restore, DesktopTestRestoreObservation.Unknown, DesktopTestRestoreObservation.NotRun,
                    DesktopTestRestoreObservation.ReviewOnly, DesktopTestRestoreObservation.Declined,
                    DesktopTestRestoreObservation.Confirmed),
                Choice(visible, DesktopTestVisibleObservation.Unknown, DesktopTestVisibleObservation.NotObserved,
                    DesktopTestVisibleObservation.NothingOpened, DesktopTestVisibleObservation.SomeOpened,
                    DesktopTestVisibleObservation.ExpectedOpened));
            reviewed = reportReview.Generate(typeof(App).Assembly, DesktopTestReportRuntime.Current(), notes,
                LastCaptureStage, RestoreSurface.LastRestoreStage);
            if (reviewed is null) return;
            reportText.Text = reviewed.Text;
            copy.IsEnabled = true;
            status.Text = L("Preview ready. Nothing copied yet.", "المعاينة جاهزة. لم يُنسخ شيء بعد.");
        };
        copy.Click += (_, _) =>
        {
            if (!Current() || reportReview.TextForCopy(reviewed) is not { } text) return;
            bool copied;
            try
            {
                var contentToCopy = new DataPackage();
                contentToCopy.SetText(text);
                copied = Clipboard.SetContentWithOptions(contentToCopy,
                    new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                copied = false;
            }
            status.Text = copied
                ? L("Copied. Paste it where you choose to share it.", "نُسخ التقرير. الصقه في المكان الذي تختار مشاركته فيه.")
                : L("Could not copy. Your preview is still here.", "تعذّر النسخ. ما زالت المعاينة معروضة.");
        };
        dialog.Closing += (_, _) => Invalidate(true);

        _desktopSupportReview = reportReview;
        _desktopSupportDialog = dialog;
        try { await dialog.ShowAsync(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (Current())
                Status.Text = L("Could not open the support report.", "تعذّر فتح تقرير الدعم.");
        }
        finally
        {
            Invalidate(true);
            if (ReferenceEquals(_desktopSupportDialog, dialog))
            {
                _desktopSupportDialog = null;
                _desktopSupportReview = null;
                if (_desktopSupportButton is { } button)
                    FocusWhenVisible(button, Phase.History);
            }
        }
    }

    private ComboBox ReportChoice(string label, params string[] options)
    {
        var choice = new ComboBox
        {
            Header = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { L("Unknown", "غير معروف") }.Concat(options).ToArray(),
            SelectedIndex = 0,
        };
        AutomationProperties.SetName(choice, label);
        return choice;
    }

    private static T Choice<T>(ComboBox control, T unknown, params T[] options) where T : struct, Enum =>
        control.SelectedIndex > 0 && control.SelectedIndex <= options.Length
            ? options[control.SelectedIndex - 1] : unknown;

    private static TextBlock ReportText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
#endif
