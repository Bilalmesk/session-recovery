using System.Globalization;
using System.Security.Cryptography;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;
using CaptureProgress = SessionRecovery.Presentation.CaptureStage;

namespace SessionRecovery.Preview;

public sealed record CaptureChoiceRow(int Index, string Title, string Details)
{
    public string AccessibleName => $"{Title}. {Details}";
}

public sealed record CaptureHistoryRow(string Title, string Details, Guid Id = default, string? Digest = null)
{
    public string AccessibleName => $"{Title}. {Details}";
    public bool CanRestore => Id != Guid.Empty && Digest is { Length: 64 };
}

public sealed partial class StudioCapture : UserControl
{
    private readonly CultureInfo _culture;
    private bool _ready;
    private bool _visiblePage;
    private CancellationToken _windowToken;
    private CancellationTokenSource? _request;
    private LocalCaptureService? _service;
    private LocalCaptureDraft? _draft;
    private enum Phase { History, Inspecting, Review, Writing, Restoring }
    private Phase _phase;
    internal CaptureProgress LastCaptureStage { get; private set; }
    private readonly Func<LocalCaptureService> _openService;
    private readonly Func<CancellationToken, IReadOnlyList<LocalCaptureSummary>> _readHistory;

    private readonly CaptureDataProfile _profile;

    public StudioCapture() : this(CultureInfo.GetCultureInfo("en-US"), DesktopTestBuild.Profile) { }

    internal StudioCapture(CultureInfo culture, CaptureDataProfile profile)
    {
        _culture = DesktopTestBuild.Active ? NativeLanguage.Load() : culture;
        _profile = profile;
        _openService = () => profile==CaptureDataProfile.DesktopTest
            ? LocalCaptureService.OpenForReview(profile) : LocalCaptureService.OpenProfile(profile);
        _readHistory = token => LocalCaptureStore.OpenProfile(profile).List(token);
        InitializeComponent();
        if (DesktopTestBuild.Active)
        {
            Language = _culture.Name;
            FlowDirection = _culture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        ConfigureDesktopTestReport();
#if SESSION_RECOVERY_DESKTOP_TEST
        StartControlServer();
#endif
        Eyebrow.Text = L("RECOVERY STUDIO  /  THIS PC", "استوديو الاستعادة · هذا الكمبيوتر");
        CaptureNow.Content = L("Capture now", "التقاط الآن");
        OpenRestore.Content = L("Review a restore", "مراجعة الاستعادة");
        if (DesktopTestBuild.Active) OpenRestore.Content=L("Restore selected snapshot","استعادة اللقطة المحددة");
        RestoreSurface.ReturnToHistory += (_, _) =>
        {
            if (!_visiblePage || _phase != Phase.Restoring) return;
            Present(Phase.History);
#if SESSION_RECOVERY_DESKTOP_TEST
            if (_preferences?.Protection.BeforeRestore == true) _ = RefreshHistoryAsync();
#endif
            FocusWhenVisible(OpenRestore.IsEnabled ? OpenRestore : CaptureNow, Phase.History);
        };
        SaveSelection.Content = L("Save capture", "حفظ اللقطة");
        CancelReview.Content = L("Cancel", "إلغاء");
        AutomationProperties.SetName(Choices, L("Apps and folders to capture", "التطبيقات والمجلدات المراد التقاطها"));
        AutomationProperties.SetName(History, L("Local capture history", "سجل اللقطات المحلية"));
        _ready = true;
        Present(Phase.History);
    }

    private string L(string en, string ar) => NativeLanguage.Label(_culture,en,ar);
    internal bool IsWriting => _phase == Phase.Writing;

    internal async Task EnterAsync(CancellationToken token)
    {
        _windowToken = token;
        _visiblePage = true;
        Present(Phase.History);
        FocusWhenVisible(CaptureNow, Phase.History);
        await RefreshHistoryAsync();
#if SESSION_RECOVERY_DESKTOP_TEST
        StartProtection();
#endif
    }

    internal void Leave()
    {
        _visiblePage = false;
#if SESSION_RECOVERY_DESKTOP_TEST
        EndPage();
        _reviewWindow?.Close();
        StopSchedule();
#endif
        RestoreSurface.Leave();
        _request?.Cancel();
        _draft = null;
        Choices.ItemsSource = null;
        History.ItemsSource = null;
        Present(Phase.History);
        Status.Text = "";
    }

    internal bool HandleEscape()
    {
#if SESSION_RECOVERY_DESKTOP_TEST
        if (_pageResult!=null) { EndPage(); return true; }
        if (_review!=null) return _review.HandleEscape();
#endif
        if (_phase == Phase.Restoring) return RestoreSurface.HandleEscape();
        if (_phase == Phase.Writing) return true; // Commit already confirmed.
        if (_phase == Phase.History) return false;
        _ = CancelAsync();
        return true;
    }

    private CancellationTokenSource StartRequest()
    {
        _request?.Cancel();
        var request = CancellationTokenSource.CreateLinkedTokenSource(_windowToken);
        _request = request;
        return request;
    }

    private bool Current(CancellationTokenSource request) =>
        _visiblePage && !request.IsCancellationRequested && ReferenceEquals(_request, request);

    private void Complete(CancellationTokenSource request)
    {
        if (ReferenceEquals(_request, request)) _request = null;
    }

    private async Task RefreshHistoryAsync(string? result = null)
    {
        using var request = StartRequest();
        if (result is null) Status.Text = L("Reading local capture history…", "جارٍ قراءة سجل اللقطات المحلية…");
        try
        {
            var rows = await Task.Run(() => _readHistory(request.Token), request.Token);
            if (!Current(request)) return;
            var displayedRows = rows.Select(row => row.Status == LocalCaptureStatus.Ready && row.CapturedAt is { } date
                ? new CaptureHistoryRow((row.Imported ? L("Imported · ","مستورد · ") : "") + date.ToLocalTime().ToString("f", _culture), Counts(row.Apps, row.Folders) + (DesktopTestBuild.Active ? L($" · Tabs: {row.Tabs} · Browsers: {row.Browsers}",$" · تبويبات: {row.Tabs}") : ""),
                    row.Id, row.SourceSha256)
                : new CaptureHistoryRow(L("Capture unavailable", "اللقطة غير متاحة"),
                    L("Kept on this PC. It may be locked or damaged.", "حُفظت على هذا الكمبيوتر. قد تكون مقفلة أو تالفة.")))
                .ToArray();
            History.ItemsSource = displayedRows;
            Status.Text = result ?? (rows.Count == 0
                ? L("No local captures yet. Choose Capture now to get started.",
                    "لا توجد لقطات محلية بعد. اختر «التقاط الآن» للبدء.")
                : L("These captures stay on this PC and are protected for your Windows account.",
                    "تبقى هذه اللقطات على هذا الكمبيوتر وهي محمية لحسابك في ويندوز."));
#if SESSION_RECOVERY_DESKTOP_TEST
            _latestSummary=rows.FirstOrDefault(x=>x.SourceSha256!=null);
            var history=rows.Where(x=>x.SourceSha256!=null).Take(12).Select(x=>x.Tabs).Reverse().ToArray();
            TabTrend.Visibility=history.Length>1?Visibility.Visible:Visibility.Collapsed;
            if(history.Length>1)
            {
                var points=new Microsoft.UI.Xaml.Media.PointCollection();
                double peak=Math.Max(1,history.Max());
                for(int i=0;i<history.Length;i++)
                    points.Add(new Windows.Foundation.Point(2+60.0*i/(history.Length-1),22-20*history[i]/peak));
                TabTrend.Points=points;
                string summary=L("Saved tabs, oldest to newest","التبويبات المحفوظة من الأقدم إلى الأحدث")+" · "+string.Join(" → ",history);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TabTrend,summary);
                ToolTipService.SetToolTip(TabTrend,summary);
            }
            ShowOrganizedRows(displayedRows);
            ApplyProtection();
#endif
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageError(ex))
        {
            if (!Current(request)) return;
            History.ItemsSource = null;
#if SESSION_RECOVERY_DESKTOP_TEST
            _allRows = [];
#endif
            Status.Text = result is null
                ? L("Could not read local capture history. No records were changed.",
                    "تعذرت قراءة سجل اللقطات المحلية. لم يتغيّر أي سجل.")
                : result + L(" Could not refresh history.", " تعذر تحديث السجل.");
        }
        finally { Complete(request); }
    }

    private async void OpenRestoreClicked(object sender, RoutedEventArgs args)
    {
        if (!_visiblePage || _phase != Phase.History || _windowToken.IsCancellationRequested ||
            History.SelectedItem is not CaptureHistoryRow { CanRestore: true, Digest: { } digest } row) return;
        _request?.Cancel();
        Present(Phase.Restoring);
#if SESSION_RECOVERY_DESKTOP_TEST
        Status.Text=L("Restoring in its own window. Close it to come back here.",
            "الاستعادة في نافذة مستقلة. أغلقها للعودة إلى هنا.");
#endif
#if SESSION_RECOVERY_DESKTOP_TEST
        await ShowReviewWindowAsync(row.Id,digest,_windowToken);
#else
        await RestoreSurface.EnterAsync(_culture, _profile, row.Id, digest, _windowToken);
#endif
    }

    private void HistorySelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready) return;
#if SESSION_RECOVERY_DESKTOP_TEST
        UpdateOrganizer();
        RefreshThumbnails();
#endif
        OpenRestore.IsEnabled = _phase == Phase.History && History.SelectedItem is CaptureHistoryRow { CanRestore: true };
    }

    private async void CaptureClicked(object sender, RoutedEventArgs args)
    {
        if (!_visiblePage || _phase != Phase.History || _windowToken.IsCancellationRequested) return;
        using var request = StartRequest();
#if SESSION_RECOVERY_DESKTOP_TEST
        ResetScheduleChoice();
#endif
        LastCaptureStage = CaptureProgress.Inspecting;
        Present(Phase.Inspecting);
        FocusWhenVisible(CancelReview, Phase.Inspecting);
        Status.Text = L("Looking for eligible apps and folders…", "جارٍ البحث عن التطبيقات والمجلدات المؤهلة…");
        try
        {
            _service ??= _openService();
            var draft = await _service.DiscoverAsync(request.Token);
            if (!Current(request)) return;
            if (draft.Items.Count == 0)
            {
                Present(Phase.History);
                LastCaptureStage = CaptureProgress.Empty;
                Status.Text = L("No eligible desktop apps or local Explorer folders were found.",
                    "لم يُعثر على تطبيقات سطح مكتب مؤهلة أو مجلدات محلية في مستكشف الملفات.");
                Status.Text += ExcludedSummary(draft);
                FocusWhenVisible(CaptureNow, Phase.History);
                return;
            }
            LastCaptureStage = CaptureProgress.Review;
            _draft = draft;
            DisplayChoices(draft);
            Present(Phase.Review);
            UpdateReviewStatus();
#if SESSION_RECOVERY_DESKTOP_TEST
            if (_preferences?.Protection.Browser==0)
                Status.Text+=" Browser capture is off. Cancel and choose Enable browser tabs on the dashboard.";
            else if(draft.Items.Any(item=>item.Summary.Contains("browser tabs",StringComparison.Ordinal)))
                Status.Text+=" Select the browser row to include its tabs.";
            else Status.Text+=" No saved tab addresses found. Browser-managed recovery may still be available.";
#endif
            FocusWhenVisible(Choices, Phase.Review);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (TimeoutException)
        {
            if (!Current(request)) return;
            Present(Phase.History);
            LastCaptureStage = CaptureProgress.Timeout;
            Status.Text = L("Windows didn’t finish scanning. Nothing was saved. Try again after it responds.",
                "لم يُكمل ويندوز الفحص. لم يُحفظ شيء. حاول مجددًا عندما يستجيب.");
            FocusWhenVisible(CaptureNow, Phase.History);
        }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidOperationException)
        {
            if (!Current(request)) return;
            Present(Phase.History);
            LastCaptureStage = CaptureProgress.ScanFailed;
            Status.Text = L("Could not inspect this workspace right now. Nothing was saved.",
                "تعذّر فحص مساحة العمل الآن. لم يُحفظ شيء.");
            FocusWhenVisible(CaptureNow, Phase.History);
        }
        finally { Complete(request); }
    }

    private void DisplayChoices(LocalCaptureDraft draft)
    {
            Choices.ItemsSource = draft.Items.Select(item => new CaptureChoiceRow(item.Index, item.Name,
                (item.Kind == LocalCaptureTargetKind.Application ? L("App", "تطبيق") : L("Folder", "مجلد")) +
                $" · {(item.Index + 1).ToString(_culture)}" + (item.Summary.Length == 0 ? "" : " · " + item.Summary))).ToArray();
    }

    private async void SaveClicked(object sender, RoutedEventArgs args)
    {
        if (!_visiblePage || _phase != Phase.Review || _service is not { } service || _draft is not { } draft) return;
        int[] selected = Choices.SelectedItems.OfType<CaptureChoiceRow>().Select(row => row.Index).ToArray();
        if (selected.Length == 0) return;
        using var request = StartRequest();
        LastCaptureStage = CaptureProgress.Saving;
        Present(Phase.Writing);
        Status.Text = L("Protecting and saving this capture…", "جارٍ حماية هذه اللقطة وحفظها…");
        try
        {
            var saved = await service.SaveAsync(draft, selected, request.Token);
            if (!Current(request)) return;
            _draft = null;
            Choices.ItemsSource = null;
            Present(Phase.History);
            FocusWhenVisible(CaptureNow, Phase.History);
            LastCaptureStage = CaptureProgress.Saved;
#if SESSION_RECOVERY_DESKTOP_TEST
            BeginScheduleIfRequested(service, draft, selected);
#endif
            int apps = saved.Targets.Count(target => target.Kind == LocalCaptureTargetKind.Application);
            /* Reload before naming the new workspace. */
            await RefreshHistoryAsync(L("Capture saved · ", "تم حفظ اللقطة · ") + Counts(apps, saved.Targets.Count - apps));
#if SESSION_RECOVERY_DESKTOP_TEST
            if(_section=="Workspaces" && _allRows.Any(r=>r.Id==saved.Id && r.CanRestore) && _view!=null && _filter!=null)
            {
                _filter.Text="";
                _view.SelectedIndex=0;
                History.SelectedItem=History.Items.OfType<CaptureHistoryRow>().FirstOrDefault(r=>r.Id==saved.Id);
                if(History.SelectedItem is CaptureHistoryRow chosen && chosen.Id==saved.Id)
                    EditPreferences("NewWorkspace",null!);
            }
#endif
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageError(ex) || ex is ArgumentException)
        {
            if (!Current(request)) return;
            Present(Phase.Review);
            LastCaptureStage = CaptureProgress.SaveFailed;
            Status.Text = L("Could not save this selection. Check exclusions, item availability and local storage.",
                "تعذّر حفظ هذه العناصر. ربما تغيّر أحدها أو أصبح التخزين المحلي غير متاح.");
            FocusWhenVisible(SaveSelection, Phase.Review);
        }
        finally { Complete(request); }
    }

    private async void CancelClicked(object sender, RoutedEventArgs args) => await CancelAsync();

    private Task CancelAsync()
    {
        if (_phase is not (Phase.Inspecting or Phase.Review)) return Task.CompletedTask;
        if (LastCaptureStage != CaptureProgress.SaveFailed) LastCaptureStage = CaptureProgress.Cancelled;
        _request?.Cancel();
        _draft = null;
        Choices.ItemsSource = null;
        Present(Phase.History);
        FocusWhenVisible(CaptureNow, Phase.History);
        return RefreshHistoryAsync(L("Capture cancelled. Nothing was saved.", "أُلغي الالتقاط. لم يُحفظ شيء."));
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_phase != Phase.Review || !_ready) return;
        UpdateReviewStatus();
    }

    private string ExcludedSummary(LocalCaptureDraft? draft) =>
        draft is { Excluded: > 0 } ? L($" Excluded by settings: {draft.Excluded}", $" تم استثناء {draft.Excluded} حسب الإعدادات") : "";

    private void UpdateReviewStatus()
    {
        int count = Choices.SelectedItems.Count;
        SaveSelection.IsEnabled = count != 0;
        bool retry=DesktopTestBuild.Active && _draft?.NeedsBrowserRetry==true;
        Status.Text = (count == 0 ? L("Choose the items to save.", "اختر العناصر التي تريد حفظها.")
            : L($"Selected: {count.ToString(_culture)}", $"العناصر المحددة: {count.ToString(_culture)}")) +
            ExcludedSummary(_draft) +
            (_draft?.Limited == true ? L(" Some eligible items may be missing.", " قد لا تظهر بعض العناصر المؤهلة.") : "");
        if(retry) Status.Text+=" [B10] Select your browser and choose Read open tabs. Use regular windows only. Tabs switch briefly. Review addresses before restore. Hidden schemes default to HTTPS.";
    }

    private void Present(Phase phase)
    {
        _phase = phase;
        bool restoring = phase == Phase.Restoring;
        Heading.Text = restoring ? L("Open from a saved capture", "الفتح من لقطة محفوظة")
            : L("Capture this workspace", "التقاط مساحة العمل الحالية");
        Intro.Text = restoring ? L("Review the apps and folders you want Windows to open. Nothing opens without your confirmation.",
            "راجع التطبيقات والمجلدات التي تريد أن يفتحها ويندوز. لن يُفتح أي عنصر دون تأكيدك.")
            : L("Choose what to save. Protection settings control window layout, browser sessions and file references.",
                "اختر ما تريد حفظه. تتحكم الحماية في تخطيط النوافذ وجلسات المتصفح ومراجع الملفات.");
        // In the desktop build the restore surface opens in its own window, so this page stays the
        // snapshot page behind it. Hiding both cards left a blank window behind the restore one.
        bool restoreElsewhere = restoring && DesktopTestBuild.Active;
        CaptureActions.Visibility = restoring && !restoreElsewhere ? Visibility.Collapsed : Visibility.Visible;
        CaptureList.Visibility = restoring && !restoreElsewhere ? Visibility.Collapsed : Visibility.Visible;
        RestorePanel.Visibility = restoring && !DesktopTestBuild.Active ? Visibility.Visible : Visibility.Collapsed;
        OpenRestore.Visibility = phase == Phase.History ? Visibility.Visible : Visibility.Collapsed;
        OpenRestore.IsEnabled = phase == Phase.History && History.SelectedItem is CaptureHistoryRow { CanRestore: true };
        bool choosing = phase is Phase.Review or Phase.Writing;
        CaptureNow.Visibility = phase == Phase.History ? Visibility.Visible : Visibility.Collapsed;
        SaveSelection.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
        SaveSelection.IsEnabled = phase == Phase.Review && Choices.SelectedItems.Count != 0;
        RetryTabs.Visibility=DesktopTestBuild.Active && phase==Phase.Review && _draft?.NeedsBrowserRetry==true?Visibility.Visible:Visibility.Collapsed;
        // "Cancel" under a line about a restore reads as cancelling the restore. Say which it is.
        CancelReview.Content = restoring ? L("Cancel the restore", "إلغاء الاستعادة") : L("Cancel", "إلغاء");
        CancelReview.Visibility = phase == Phase.History ? Visibility.Collapsed : Visibility.Visible;
        CancelReview.IsEnabled = phase != Phase.Writing;
        Working.Visibility = phase is Phase.Inspecting or Phase.Writing ? Visibility.Visible : Visibility.Collapsed;
        Choices.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
        Choices.IsEnabled = phase != Phase.Writing;
        // Keep prior history visible but clearly labeled while scanning.
        History.Visibility = choosing ? Visibility.Collapsed : Visibility.Visible;
        Section.Text = choosing ? L("Scope of this capture", "نطاق هذه اللقطة")
            : L("Local capture history", "سجل اللقطات المحلية");
        UpdateDesktopTestReport();
#if SESSION_RECOVERY_DESKTOP_TEST
        if(phase!=Phase.History) WindowStrip.Visibility=Visibility.Collapsed;
        UpdateDashboard();
#endif
    }

    partial void ConfigureDesktopTestReport();
    partial void UpdateDesktopTestReport();

    private void FocusWhenVisible(Control target, Phase phase) =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_visiblePage && _phase == phase && target.IsEnabled && target.Visibility == Visibility.Visible)
                target.Focus(FocusState.Programmatic);
        });

    private string Counts(int apps, int folders) => L($"Apps: {apps.ToString(_culture)} · Folders: {folders.ToString(_culture)}",
        $"التطبيقات: {apps.ToString(_culture)} · المجلدات: {folders.ToString(_culture)}");

    private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or
        CryptographicException or PlatformNotSupportedException;
}
