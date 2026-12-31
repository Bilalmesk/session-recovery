using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CultureInfo _culture;
    private readonly bool _stress;
    private readonly int _syntheticRows;
    private readonly bool _benchmark;
    private readonly bool _probeRendering;
    private readonly bool _probeHome;
    private readonly string? _docsImageDirectory;
    private CancellationTokenSource? _pending;
    private string? _boundSearch;
    private StudioFilter _boundFilter;
    private bool _wide;
    private bool _overviewFits;
    private bool _compactSelection;
    private bool _stackedReview;
    private bool _rebindingTimeline;
    private TimelineRow? _presentedSelection;
    private StudioFilter Filter => (StudioFilter)Math.Clamp(StatusFilter.SelectedIndex, 0, 2);
    private Timeline? _timeline;
    private readonly ReviewWorkflow _review;
    private ReviewStage _stage;
    private TimelineRow? _reviewRow;
    private CancellationTokenSource? _reviewRequest;
    private enum ReviewStage { Timeline, Preview, Review }
    private bool Arabic => _culture.TwoLetterISOLanguageName == "ar";
    private string Local(string en, string ar) => Arabic ? ar : en;

    public TimelineWindow()
    {
        var flags = DesktopTestBuild.Active ? Array.Empty<string>() : Environment.GetCommandLineArgs();
        // The shipped build has a language setting, and this window ignored it: the rail and the
        // window title stayed English and left-to-right while the page inside was Arabic. The
        // chosen language is the app's, not the system's, so it is read the same way the page
        // reads it.
        bool arabic = DesktopTestBuild.Active
            ? NativeLanguage.Load().TextInfo.IsRightToLeft
            : flags.Contains("--preview-ar") ||
              (!flags.Contains("--preview-en") && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar");
        _culture = DesktopTestBuild.Active ? NativeLanguage.Load() : CultureInfo.GetCultureInfo(arabic ? "ar-MA" : "en-US");
        _benchmark = flags.Contains("--preview-benchmark");
        _syntheticRows = _benchmark && flags.Contains("--preview-stress-10000") ? 10000 : 2000;
        _stress = _syntheticRows == 10000 || flags.Contains("--preview-stress");
        _probeRendering = flags.Contains("--preview-render-probe");
        _probeHome = !DesktopTestBuild.Active && Environment.GetEnvironmentVariable("SR_SYNTHETIC_HOME_RENDER_PROBE") == "1";
        _docsImageDirectory = !arabic && !_stress && _probeRendering && flags.Contains("--preview-doc-images")
            ? FindHostedDocumentationTarget() : null;
        _review = new ReviewWorkflow(_culture);
        SyntheticStartupDiagnostics.Mark("timeline XAML starting");
        InitializeComponent();
        SyntheticStartupDiagnostics.Mark("timeline XAML ready");

        Surface.FlowDirection = Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Surface.Language = _culture.Name;
        if (flags.Contains("--preview-compact"))
            AppWindow.Resize(new Windows.Graphics.SizeInt32(880, 640));
        else if (_probeRendering && flags.Contains("--preview-wide"))
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1160, 760));
        if (_docsImageDirectory is not null || _benchmark)
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1160, 760));
        Title = DesktopTestBuild.Active
            // The brand stays Latin in both languages; only the words around it translate.
            ? Local("Session Recovery Studio", "Session Recovery · استوديو")
            : Local("Session Recovery · Recovery Studio", "استعادة الجلسة · استوديو الاستعادة");
        StudioName.Text = Local("Recovery Studio", "استوديو الاستعادة");
        PreviewBadge.Text = Local("Sample workspace", "مساحة تجريبية");
        Header.Text = Local("Snapshot timeline", "المخطط الزمني للقطات");
        SelectionTitle.Text = Local("Selected snapshot", "اللقطة المحددة");
        SelectedAppsLabel.Text = Local("Apps", "التطبيقات");
        SelectedFoldersLabel.Text = Local("Folders", "المجلدات");
        SelectedTabsLabel.Text = Local("Tabs", "التبويبات");
        StatusFilter.ItemsSource = new[]
        {
            Local("All statuses", "كل الحالات"),
            Local("Readable", "قابلة للقراءة"),
            Local("Needs attention", "تحتاج إلى مراجعة")
        };
        StatusFilter.SelectedIndex = 0;
        AutomationProperties.SetName(StatusFilter, Local("Snapshot status filter", "تصفية حسب حالة اللقطة"));
        Explanation.Text = _stress
            ? Local("Preview only. Repeated sample rows for scrolling tests.",
                    "معاينة فقط. صفوف اختبار مكررة لتجربة التمرير.")
            : Local("Sample snapshots. Open a local file to inspect a different capture.",
                    "لقطات تجريبية. افتح ملفًا محليًا لفحص لقطة أخرى.");
        var pause = flags.Contains("--preview-paused") ? SamplePause.Active :
            flags.Contains("--preview-pause-expired") ? SamplePause.Expired :
            flags.Contains("--preview-pause-invalid") ? SamplePause.Invalid : SamplePause.None;
        PauseStatus.Text = _review.PauseMessage(pause);
        PauseStatus.Visibility = PauseStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OpenPreview.Content = Local("Preview snapshot", "معاينة اللقطة");
        Next.Content = Local("Review restore choices", "مراجعة خيارات الاستعادة");
        IncludeCaption.Text = Local("Include in this preview", "تضمين في هذه المعاينة");
        SetChoice(IncludeBrowsers, Local("Include browser items", "تضمين عناصر المتصفح"));
        SetChoice(IncludePositions, Local("Include saved window positions", "تضمين مواضع النوافذ المحفوظة"));
        NoRestore.Text = Local("Read-only preview. No files, apps or links will open.",
            "معاينة للقراءة فقط. لن تُفتح ملفات أو تطبيقات أو روابط.");
        AutomationProperties.SetName(ReviewItems, Local("Items in this snapshot", "العناصر في هذه اللقطة"));
        Search.PlaceholderText = Local("Search snapshots (Ctrl+F)", "البحث في اللقطات (Ctrl+F)");
        AutomationProperties.SetHelpText(Search, Local("Find apps, folders, tabs or dates.",
            "ابحث عن التطبيقات أو المجلدات أو علامات التبويب أو التواريخ."));
        Retry.Content = Local("Try again", "إعادة المحاولة");
        AutomationProperties.SetName(Search, Local("Search snapshots", "البحث في اللقطات"));
        AutomationProperties.SetName(Sessions, Header.Text);
        Sessions.ContainerContentChanging += FirstRow;
        ConfigureWorkspace(openStudio: _benchmark || (_probeRendering && _docsImageDirectory is null));
        Surface.Loaded += Start;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            LeaveCapture();
            _lifetime.Dispose();
        };
    }

    private static void SetChoice(CheckBox control, string content)
    {
        control.Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(control, content);
    }

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width <= 0) return;
        bool wide = args.NewSize.Width >= 798;
        bool overviewFits = args.NewSize.Width >= 680;
        if (_wide != wide)
        {
            _wide = wide;
            TimelineWorkspace.ColumnDefinitions[1].Width = new GridLength(wide ? 278 : 0);
            TimelineWorkspace.ColumnSpacing = wide ? 10 : 0;
            Grid.SetColumn(Footer, wide ? 1 : 0);
            Grid.SetRow(Footer, wide ? 0 : 1);
            Footer.Margin = new Thickness(0, wide ? 0 : 8, 0, 0);
            Footer.VerticalAlignment = wide ? VerticalAlignment.Top : VerticalAlignment.Stretch;
            UpdateSelectionMetricsVisibility();
        }
        bool compactSelection = args.NewSize.Width < 665;
        if (_compactSelection != compactSelection)
        {
            _compactSelection = compactSelection;
            UpdateSelectionMetricsVisibility();
        }
        if (_overviewFits != overviewFits)
        {
            _overviewFits = overviewFits;
            RefreshOverview();
        }
    }

    private void ReviewSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width <= 0 || IncludePositions is null) return;
        bool stacked = args.NewSize.Width < 540;
        if (_stackedReview == stacked) return;
        _stackedReview = stacked;
        Grid.SetColumn(IncludePositions, stacked ? 0 : 1);
        // Row 0 is the group caption; the switches live under it whether or not they stack.
        Grid.SetRow(IncludeBrowsers, 1);
        Grid.SetRow(IncludePositions, stacked ? 2 : 1);
        Grid.SetColumnSpan(IncludeBrowsers, stacked ? 2 : 1);
        Grid.SetColumnSpan(IncludePositions, stacked ? 2 : 1);
    }

    private void RefreshOverview()
    {
        OverviewCard.Visibility = _overviewFits && _timeline is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowEmpty(string title, string hint)
    {
        EmptyTitle.Text = title;
        EmptyHint.Text = hint;
        EmptyHistory.Visibility = Visibility.Visible;
    }

    private void FirstRow(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue) return;
        sender.ContainerContentChanging -= FirstRow;
        PreviewMetrics.Log.FirstContainerPrepared();
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        Surface.Loaded -= Start;
        PreviewMetrics.Log.ShellLoaded();
        if (DesktopTestBuild.Active)
            await OpenCaptureAsync();
        else
            await LoadAsync();
    }

    private async void RetryClicked(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        if (DesktopTestBuild.Active) return;
        var token = _lifetime.Token;
        Retry.Visibility = Visibility.Collapsed;
        _catalogFailed = false;
        _home?.Present(null);
        TimelineCount.Text = Local("Loading samples…", "جارٍ تحميل الأمثلة…");
        try
        {
            var timeline = await Timeline.LoadSamplesAsync(_culture, _stress, token, _syntheticRows);
            if (token.IsCancellationRequested) return;
            _timeline = timeline;
            _home?.Present(timeline);
            PreviewMetrics.Log.CatalogReady(timeline.Count);
            Overview.Text = Local($"{timeline.ReadableCount} readable · {timeline.AttentionCount} need attention",
                $"{timeline.ReadableCount} قابلة للقراءة · {timeline.AttentionCount} تحتاج إلى مراجعة");
            OverviewLatest.Text = timeline.MostRecentReadable is { } recent
                ? Local($"Latest readable · {recent.Date}", $"أحدث لقطة قابلة للقراءة · {recent.Date}") : "";
            OverviewLatest.Visibility = OverviewLatest.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshOverview();
            Search.IsEnabled = true;
            StatusFilter.IsEnabled = true;
            ApplyStudioSearchFocus();
            if (_insideHome)
            {
                // Home does not construct timeline list containers. The
                // synthetic harness can prove its own XAML pixels in memory.
                if ((_probeHome || _docsImageDirectory is not null) && _home is { } home)
                    await ProbeRenderingAsync(home.ReadinessMarker, token);
                if (_docsImageDirectory is not null)
                    await CaptureOverviewForDocsAsync(token);
                return;
            }
            await ApplyAsync(false);
            if (_benchmark)
            {
                await MarkBenchmarkFrameAsync(TimelineCount, "ready",
                    () => _stage == ReviewStage.Timeline &&
                          Sessions.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 }, token);
                ObserveScrollBenchmark();
            }
            await ProbeRenderingAsync(TimelineCount, token);
            if (_docsImageDirectory is not null)
                await CaptureStudioTimelineForDocsAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            _catalogFailed = true;
            _timeline = null;
            _boundSearch = null;
            Sessions.ItemsSource = null;
            Search.IsEnabled = false;
            StatusFilter.IsEnabled = false;
            RefreshOverview();
            _home?.Present(null, failed: true);
            TimelineCount.Text = Local("Could not load the preview samples.", "تعذر تحميل أمثلة المعاينة.");
            ShowEmpty(Local("Samples unavailable", "الأمثلة غير متاحة"),
                Local("Try loading the samples again, or open one local snapshot file.", "أعد تحميل الأمثلة أو افتح ملف لقطة محليًا."));
            Retry.Visibility = Visibility.Visible;
        }
    }

    private async void FocusSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (DesktopTestBuild.Active) return;
        if (_insideCapture && _capturePage?.IsWriting == true)
        {
            args.Handled = true;
            return;
        }
        if (_insideHome || _insideCapture)
        {
            args.Handled = true;
            await OpenStudioAsync(focusSearch: true);
            return;
        }
        if (_stage != ReviewStage.Timeline || !Search.IsEnabled) return;
        Search.Focus(FocusState.Keyboard);
        Search.SelectAll();
        args.Handled = true;
    }

    private async void SearchChanged(object sender, TextChangedEventArgs args)
    {
        if (!_insideHome && _stage == ReviewStage.Timeline && _timeline is not null && !_lifetime.IsCancellationRequested)
            await ApplyAsync(true);
    }

    private async void StatusChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_insideHome && _stage == ReviewStage.Timeline && _timeline is not null && !_lifetime.IsCancellationRequested)
            await ApplyAsync(false, true);
    }

    private async Task ApplyAsync(bool debounce, bool filterChange = false)
    {
        if (_timeline is null) return;
        _pending?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pending = request;
        string query = Search.Text;
        StudioFilter filter = Filter;
        RefreshPreviewAvailability();
        try
        {
            if (debounce) await Task.Delay(75, request.Token);
            var results = await _timeline.StudioFilterAsync(query, filter, request.Token);
            if (request.IsCancellationRequested || _insideHome || _pending != request || filter != Filter ||
                !string.Equals(query, Search.Text, StringComparison.Ordinal)) return;
            var selected = (Sessions.SelectedItem as StudioTimelineEntry)?.Row;
            if (!ReferenceEquals(Sessions.ItemsSource, results))
            {
                var next = (selected is null ? null : results.FirstOrDefault(entry => entry.Row == selected)) ??
                    results.FirstOrDefault();
                // ListView raises an intermediate deselection when replacing
                // ItemsSource. Present only the final selected entry.
                _rebindingTimeline = true;
                try
                {
                    Sessions.ItemsSource = results;
                    Sessions.SelectedItem = next;
                }
                finally { _rebindingTimeline = false; }
                PresentCurrentSelection();
                if (next is not null) Sessions.ScrollIntoView(next);
            }
            if (results.Count == 0)
                ShowEmpty(Local("Nothing to display", "لا يوجد ما يمكن عرضه"),
                    Local("Try another search or choose All statuses.", "جرّب بحثًا آخر أو اختر كل الحالات."));
            else EmptyHistory.Visibility = Visibility.Collapsed;
            TimelineCount.Text = results.Count switch
            {
                0 when _timeline.Count == 0 => Local("No sample snapshots.", "لا توجد لقطات تجريبية."),
                0 => Local("No matches. Try another search.", "لا توجد نتائج. جرّب بحثًا آخر."),
                _ => Local($"Showing {results.Count} of {_timeline.Count}", $"عرض {results.Count} من {_timeline.Count}")
            };
            _boundSearch = query;
            _boundFilter = filter;
            PreviewMetrics.Log.ResultsBound(results.Count);
            if (_benchmark && (debounce || filterChange))
                QueueBenchmarkFrame(TimelineCount, filterChange ? "filter" : "search",
                    () => _stage == ReviewStage.Timeline && _boundSearch == query &&
                          Search.Text == query && Filter == filter && _boundFilter == filter);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                RefreshPreviewAvailability();
            }
        }
    }

    private bool PreviewSelectionIsCurrent() =>
        !_lifetime.IsCancellationRequested && !_insideHome && _stage == ReviewStage.Timeline && _pending is null &&
        string.Equals(_boundSearch, Search.Text, StringComparison.Ordinal) && _boundFilter == Filter &&
        Sessions.SelectedItem is StudioTimelineEntry;

    private void RefreshPreviewAvailability()
    {
        if (OpenPreview is { } button) button.IsEnabled = PreviewSelectionIsCurrent();
    }

    private void SessionSelected(object sender, SelectionChangedEventArgs args)
    {
        if (!_rebindingTimeline) PresentCurrentSelection();
    }

    private void PresentCurrentSelection()
    {
        var row = (Sessions.SelectedItem as StudioTimelineEntry)?.Row;
        if (ReferenceEquals(row, _presentedSelection)) return;
        _presentedSelection = row;
        SelectionDate.Text = row?.Date ?? "";
        SelectionHealth.Text = row?.Status ?? "";
        SelectionSummary.Text = row?.Summary ?? "";
        Detail.Text = row?.Detail ?? "";
        if (row?.ReadableContents is { } counts)
        {
            SetSelectedCount(SelectedApps, SelectedAppsLabel, counts.Apps);
            SetSelectedCount(SelectedFolders, SelectedFoldersLabel, counts.Folders);
            SetSelectedCount(SelectedTabs, SelectedTabsLabel, counts.Tabs);
        }
        UpdateSelectionMetricsVisibility();
        Footer.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshPreviewAvailability();
    }

    private void SetSelectedCount(TextBlock target, TextBlock label, int count)
    {
        target.Text = count.ToString(_culture);
        AutomationProperties.SetName(target, $"{label.Text}: {target.Text}");
    }

    private void UpdateSelectionMetricsVisibility()
    {
        bool table = _wide && _presentedSelection?.ReadableContents is not null;
        SelectionMetrics.Visibility = table ? Visibility.Visible : Visibility.Collapsed;
        SelectionSummary.Visibility = !table && !_compactSelection ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OpenPreviewClicked(object sender, RoutedEventArgs args)
    {
        // Equal result counts can hide a pending selection change. Do not open
        // any snapshot until the exact current search has been applied.
        if (!PreviewSelectionIsCurrent() || Sessions.SelectedItem is not StudioTimelineEntry entry) return;
        _studioSearchFocusPending = false;
        _reviewFromHome = false;
        ForgetOpenedSnapshot();
        _reviewRow = entry.Row;
        IncludeBrowsers.IsChecked = true;
        IncludePositions.IsChecked = true;
        await ShowInspectionAsync(ReviewStage.Preview);
    }

    private async void NextClicked(object sender, RoutedEventArgs args)
    {
        if (_stage == ReviewStage.Preview && Next.IsEnabled)
            await ShowInspectionAsync(ReviewStage.Review);
    }

    private async void GoBackClicked(object sender, RoutedEventArgs args) => await GoBackAsync();

    private async void GoBackShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_insideCapture)
        {
            args.Handled = _capturePage?.HandleEscape() == true;
            return;
        }
        if (_stage == ReviewStage.Timeline) return;
        args.Handled = true;
        await GoBackAsync();
    }

    private async Task GoBackAsync()
    {
        if (_stage == ReviewStage.Review)
        {
            await ShowInspectionAsync(ReviewStage.Preview);
            return;
        }
        if (_stage != ReviewStage.Preview) return;
        bool openedFile = _openedSnapshot is not null;
        if (_reviewFromHome || (openedFile && _openedFromHome))
        {
            ShowHome(focus: true, recent: !openedFile, file: openedFile);
            return;
        }
        _reviewRequest?.Cancel();
        ForgetOpenedSnapshot();
        _stage = ReviewStage.Timeline;
        _reviewRow = null;
        ReviewItems.ItemsSource = null;
        ReviewPane.Visibility = Visibility.Collapsed;
        TimelinePane.Visibility = Visibility.Visible;
        // Timeline remains alive underneath review. Do not reset its list/scroll.
        if (!string.Equals(_boundSearch, Search.Text, StringComparison.Ordinal) || _boundFilter != Filter)
            await ApplyAsync(false);
        else RefreshPreviewAvailability();
        if (openedFile) QueueFileCommandFocus(false);
        else DispatcherQueue.TryEnqueue(() =>
        {
            if (!_lifetime.IsCancellationRequested && _stage == ReviewStage.Timeline)
                OpenPreview.Focus(FocusState.Programmatic);
        });
    }

    private async Task ShowInspectionAsync(ReviewStage stage)
    {
        var row = _reviewRow;
        var selectedFile = _openedSnapshot;
        if ((row is null && selectedFile is null) || _lifetime.IsCancellationRequested) return;
        _reviewRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reviewRequest = request;
        _stage = stage;
        ReviewTitle.Text = stage == ReviewStage.Preview
            ? Local("Snapshot preview", "معاينة اللقطة")
            : Local("Restore review", "مراجعة الاستعادة");
        Back.Content = stage == ReviewStage.Preview
            ? (_reviewFromHome || (selectedFile is not null && _openedFromHome)
                ? Local("Back to overview", "العودة إلى النظرة العامة")
                              : Local("Back to timeline", "العودة إلى المخطط الزمني"))
            : Local("Back to preview", "العودة إلى المعاينة");
        TimelinePane.Visibility = Visibility.Collapsed;
        ReviewPane.Visibility = Visibility.Visible;
        ReviewStep.Text = stage == ReviewStage.Preview
            ? Local("2 / 3 · Inspect this capture", "2 / 3 · فحص اللقطة")
            : Local("3 / 3 · Review only", "3 / 3 · للمراجعة فقط");
        ReviewDate.Text = selectedFile is not null ? _review.FormatSelectedDate(selectedFile) : row!.Date;
        NoRestore.Text = selectedFile is null
            ? Local("Read-only preview. No files, apps or links will open.", "معاينة للقراءة فقط. لن تُفتح ملفات أو تطبيقات أو روابط.")
            : Local("Review only. No captured apps, folders or tabs will open.",
                "للمراجعة فقط. لن تُفتح التطبيقات أو المجلدات أو علامات التبويب الملتقطة.");
        ReviewStatus.Text = Local("Checking the selected snapshot…", "جارٍ التحقق من اللقطة المحددة…");
        ReviewTrust.Text = "";
        ReviewOptions.Text = "";
        ReviewItems.ItemsSource = null;
        PreviewOptionsPane.Visibility = Visibility.Collapsed;
        Next.Visibility = Visibility.Collapsed;
        Next.IsEnabled = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_lifetime.IsCancellationRequested && _stage == stage && _reviewRow == row &&
                ReferenceEquals(_openedSnapshot, selectedFile))
                Back.Focus(FocusState.Programmatic);
        });
        try
        {
            // The preview describes captured items. The review applies the chosen
            // options and independently checks that the source has not changed.
            bool browsers = stage == ReviewStage.Preview || IncludeBrowsers.IsChecked == true;
            bool positions = stage == ReviewStage.Preview || IncludePositions.IsChecked == true;
            var result = selectedFile is null
                ? await _review.InspectAsync(row!, browsers, positions, request.Token)
                : await Task.Run(() => _review.InspectSelected(selectedFile, browsers, positions, request.Token), request.Token);
            if (request.IsCancellationRequested || _reviewRequest != request) return;
            ReviewStatus.Text = result.Message;
            ReviewTrust.Text = result.Trust;
            ReviewOptions.Text = stage == ReviewStage.Review ? result.Options : "";
            ReviewItems.ItemsSource = result.Items;
            if (stage == ReviewStage.Preview && result.Available)
            {
                PreviewOptionsPane.Visibility = Visibility.Visible;
                Next.Visibility = Visibility.Visible;
                Next.IsEnabled = true;
            }
            if (_benchmark)
                QueueBenchmarkFrame(ReviewStatus, stage == ReviewStage.Preview ? "preview" : "review",
                    () => _stage == stage && _reviewRow == row && ReviewStatus.Text == result.Message);
            if (stage == ReviewStage.Review)
            {
                await ProbeRenderingAsync(ReviewStatus, request.Token);
                if (selectedFile is null && result.Available && result.Items.Count == 6 && IncludeBrowsers.IsChecked == false)
                    await CaptureDocsAsync("restore-review.png", () => _stage == stage && _reviewRequest == request,
                        request.Token);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (_reviewRequest == request) _reviewRequest = null;
        }
    }


    // A test-only render of our own fictional sample surface, never the
    // desktop or other windows. Pixel bytes stay in memory and are not logged.
    private async Task ProbeRenderingAsync(TextBlock marker, CancellationToken token)
    {
        if ((!_probeRendering && !_probeHome) || token.IsCancellationRequested) return;
        string part = marker == TimelineCount ? "timeline" : marker == ReviewStatus ? "review" : "home";
        // The window can still be resizing and realizing rows when data binds.
        // Demand real pixels, but allow a bounded settle window for the compositor.
        // Also try its unscaled overload if the scaled bitmap isn't representative.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(100 + attempt * 100, token);
            try
            {
                Surface.UpdateLayout();
                var image = new RenderTargetBitmap();
                if (attempt < 2) await image.RenderAsync(Surface, 192, 120);
                else await image.RenderAsync(Surface);
                if (token.IsCancellationRequested) return;
                var buffer = await image.GetPixelsAsync();
                if (token.IsCancellationRequested) return;
                int width = image.PixelWidth, height = image.PixelHeight;
                if (width < 80 || height < 50 || buffer.Length != (long)width * height * 4 ||
                    buffer.Length > 8 * 1024 * 1024)
                {
                    SyntheticStartupDiagnostics.Mark($"render {part} attempt={attempt + 1} size={width}x{height} bytes={buffer.Length} invalid");
                    continue;
                }

                using var reader = DataReader.FromBuffer(buffer);
                var pixels = new byte[(int)buffer.Length];
                reader.ReadBytes(pixels);
                int solid = 0, changes = 0, last = -1;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if (pixels[i + 3] < 192) continue;
                    solid++;
                    int color = pixels[i] | (pixels[i + 1] << 8) | (pixels[i + 2] << 16);
                    if (last >= 0 && last != color) changes++;
                    last = color;
                }
                bool nonblank = solid >= pixels.Length / 8 && changes >= 16;
                SyntheticStartupDiagnostics.Mark($"render {part} attempt={attempt + 1} size={width}x{height} solid={solid} changes={changes} nonblank={nonblank}");
                if (nonblank)
                {
                    AutomationProperties.SetHelpText(marker, $"Synthetic render verified {width}x{height}");
                    return;
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                if (token.IsCancellationRequested) return;
                SyntheticStartupDiagnostics.Mark($"render {part} attempt={attempt + 1} HRESULT=0x{ex.HResult:X8}");
            }
        }
        if (!token.IsCancellationRequested) AutomationProperties.SetHelpText(marker, "Synthetic render unavailable");
    }

}
