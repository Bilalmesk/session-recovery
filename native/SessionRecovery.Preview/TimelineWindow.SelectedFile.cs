using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private CancellationTokenSource? _openFileRequest;
    private SelectedSnapshot? _openedSnapshot;
    private bool _openedFromHome;
    private readonly bool _probeFilePicker = Environment.GetCommandLineArgs().Contains("--preview-picker-probe");

    private void PickerPhase(string phase)
    {
        if (!_probeFilePicker) return;
        try { Console.Error.WriteLine("SR synthetic file picker: " + phase); }
        catch (IOException) { }
    }

    private bool FileCommandAvailable => !_benchmark && _docsImageDirectory is null;

    private void ConfigureFileCommand()
    {
        StudioOpenFile.Content = Local("Open snapshot file…", "فتح ملف لقطة…");
        AutomationProperties.SetHelpText(StudioOpenFile,
            Local("Open one file for review. Does not change your history. Ctrl+O",
                "افتح ملفًا واحدًا للمراجعة دون تغيير سجلك. Ctrl+O"));
        RefreshFileCommand();
    }

    private void RefreshFileCommand()
    {
        var available = FileCommandAvailable;
        var enabled = available && _openFileRequest is null && !_ownedLayoutBusy;
        StudioOpenFile.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        StudioOpenFile.IsEnabled = enabled;
        _home?.SetFileCommand(available, enabled);
    }

    private void SetFileMessage(bool home, string message)
    {
        if (home) _home?.SetFileMessage(message);
        else
        {
            StudioFileMessage.Text = message;
            StudioFileMessage.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private async void StudioOpenFileClicked(object sender, RoutedEventArgs args) => await ChooseFileAsync(false);

    private async void OpenFileShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!FileCommandAvailable || _ownedLayoutBusy || _stage != ReviewStage.Timeline || _openFileRequest is not null) return;
        args.Handled = true;
        await ChooseFileAsync(_insideHome);
    }

    private async Task ChooseFileAsync(bool home)
    {
        if (!FileCommandAvailable || _ownedLayoutBusy || home != _insideHome || _stage != ReviewStage.Timeline ||
            _openFileRequest is not null || _lifetime.IsCancellationRequested) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _openFileRequest = request;
        RefreshFileCommand();
        SetFileMessage(home, "");
        bool CanPresent() => !request.IsCancellationRequested && _openFileRequest == request &&
            _insideHome == home && _stage == ReviewStage.Timeline;
        try
        {
            PickerPhase("start");
            var picker = new FileOpenPicker(AppWindow.Id);
            PickerPhase("constructed");
            picker.Title = Local("Choose one Session Recovery snapshot", "اختر لقطة واحدة من استعادة الجلسة");
            picker.CommitButtonText = Local("Open for review", "فتح للمراجعة");
            // The OS filter applies to the ending extension. Core separately
            // verifies .json/.json.gz and refuses a .gz with another inner type.
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add(".gz");
            PickerPhase("awaiting native picker");
            var chosen = await picker.PickSingleFileAsync();
            PickerPhase(chosen is null ? "cancelled" : "returned one file");
            if (chosen is null || !CanPresent()) return;

            SetFileMessage(home, Local("Checking the selected file…", "جارٍ التحقق من الملف المحدد…"));
            var snapshot = await SnapshotReader.ReadSelectedFileAsync(chosen.Path, request.Token);
            if (!CanPresent()) return;
            SetFileMessage(home, snapshot.CanReview ? "" : DescribeFileIssue(snapshot.Status));
            if (!snapshot.CanReview) return;

            _openedSnapshot = snapshot;
            _openedFromHome = home;
            _reviewFromHome = false;
            _reviewRow = null;
            _studioSearchFocusPending = false;
            _pending?.Cancel();
            ShowStudioHost();
            PreviewBadge.Text = Local("Opened file · read only", "ملف مفتوح · للقراءة فقط");
            IncludeBrowsers.IsChecked = true;
            IncludePositions.IsChecked = true;
            await ShowInspectionAsync(ReviewStage.Preview);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Never print provider exception messages. They may contain a user path.
            PickerPhase($"failed 0x{unchecked((uint)error.HResult):X8}");
            if (CanPresent()) SetFileMessage(home, DescribeFileIssue(SelectedSnapshotStatus.Unavailable));
        }
        finally
        {
            if (_openFileRequest == request)
            {
                _openFileRequest = null;
                if (!_lifetime.IsCancellationRequested)
                {
                    RefreshFileCommand();
                    if (!request.IsCancellationRequested && _insideHome == home && _stage == ReviewStage.Timeline)
                        QueueFileCommandFocus(home);
                }
            }
        }
    }

    private void QueueFileCommandFocus(bool home)
    {
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            if (_lifetime.IsCancellationRequested || _insideHome != home || _stage != ReviewStage.Timeline) return;
            if (home && _home is { } current) await current.FocusEntryAsync(file: true);
            else StudioOpenFile.Focus(FocusState.Programmatic);
        });
    }

    private void ForgetOpenedSnapshot()
    {
        _choosingRows = [];
        _appScope = AppReviewScope.NewPreview;
        _openedSnapshot = null;
        _openedFromHome = false;
        PreviewBadge.Text = Local("Sample workspace", "مساحة تجريبية");
    }

    private string DescribeFileIssue(SelectedSnapshotStatus status) => status switch
    {
        SelectedSnapshotStatus.UnsupportedType => Local("Choose an individual .json or .json.gz snapshot. Recovery Kits are not supported here.",
            "اختر لقطة فردية بصيغة ‎.json‎ أو ‎.json.gz‎. حزم الاستعادة غير مدعومة هنا."),
        SelectedSnapshotStatus.NotLocal => Local("Choose a snapshot on a local drive, not a network location.",
            "اختر لقطة من قرص محلي، وليس من موقع على الشبكة."),
        SelectedSnapshotStatus.LinkedOrOffline => Local("This file is linked or online-only. Open an ordinary local copy.",
            "هذا الملف مرتبط أو متاح عبر الإنترنت فقط. افتح نسخة محلية عادية."),
        SelectedSnapshotStatus.TooLarge => Local("This snapshot exceeds the preview size or item limit. The original was not changed.",
            "تتجاوز هذه اللقطة حد حجم المعاينة أو عدد عناصرها. لم يتغيّر الملف الأصلي."),
        SelectedSnapshotStatus.Locked => Local("This snapshot is locked. Try the Windows account that originally protected it.",
            "هذه اللقطة مقفلة. جرّب حساب ويندوز الذي حماها أصلًا."),
        SelectedSnapshotStatus.Damaged => Local("This snapshot could not be validated. Try another copy; nothing was changed.",
            "تعذّر التحقق من هذه اللقطة. جرّب نسخة أخرى؛ لم يتغيّر شيء."),
        SelectedSnapshotStatus.Unsupported => Local("This snapshot uses a format this preview does not recognize.",
            "تستخدم هذه اللقطة تنسيقًا لا تتعرّف عليه هذه المعاينة."),
        _ => Local("Could not open the selected file. Choose an available local file and try again.",
            "تعذّر فتح الملف المحدد. اختر ملفًا محليًا متاحًا وحاول مجددًا.")
    };
}
