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
    private readonly bool _probeRendering;
    private readonly string? _docsImageDirectory;
    private CancellationTokenSource? _pending;
    private string? _boundSearch;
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
        var flags = Environment.GetCommandLineArgs();
        bool arabic = flags.Contains("--preview-ar") ||
            (!flags.Contains("--preview-en") && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar");
        _culture = CultureInfo.GetCultureInfo(arabic ? "ar-MA" : "en-US");
        _stress = flags.Contains("--preview-stress");
        _probeRendering = flags.Contains("--preview-render-probe");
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
        if (_docsImageDirectory is not null)
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1024, 740));
        Title = Local("Session Recovery · Read-only preview", "استعادة الجلسة · معاينة للقراءة فقط");
        Header.Text = Local("Snapshots", "اللقطات");
        Explanation.Text = _stress
            ? Local("Preview only. Repeated sample rows for scrolling tests.",
                    "معاينة فقط. صفوف اختبار مكررة لتجربة التمرير.")
            : Local("Read-only preview. These are examples, not your saved sessions.",
                    "معاينة للقراءة فقط. هذه أمثلة وليست جلساتك المحفوظة.");
        var pause = flags.Contains("--preview-paused") ? SamplePause.Active :
            flags.Contains("--preview-pause-expired") ? SamplePause.Expired :
            flags.Contains("--preview-pause-invalid") ? SamplePause.Invalid : SamplePause.None;
        PauseStatus.Text = _review.PauseMessage(pause);
        PauseStatus.Visibility = PauseStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OpenPreview.Content = Local("Preview snapshot", "معاينة اللقطة");
        Next.Content = Local("Review restore choices", "مراجعة خيارات الاستعادة");
        IncludeBrowsers.Content = Local("Include browser items in the review", "تضمين عناصر المتصفح في المراجعة");
        IncludePositions.Content = Local("Include saved window positions", "تضمين مواضع النوافذ المحفوظة");
        NoRestore.Text = Local("Read-only preview. No files, apps or links will open.",
            "معاينة للقراءة فقط. لن تُفتح ملفات أو تطبيقات أو روابط.");
        AutomationProperties.SetName(ReviewItems, Local("Items in this snapshot", "العناصر في هذه اللقطة"));
        Search.PlaceholderText = Local("Search apps, folders, tabs or dates (Ctrl+F)",
                                       "ابحث في التطبيقات والمجلدات وعلامات التبويب والتواريخ (Ctrl+F)");
        Retry.Content = Local("Try again", "إعادة المحاولة");
        AutomationProperties.SetName(Search, Local("Search snapshots", "البحث في اللقطات"));
        AutomationProperties.SetName(Sessions, Header.Text);
        Sessions.ContainerContentChanging += FirstRow;
        Surface.Loaded += Start;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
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
        await LoadAsync();
    }

    private async void RetryClicked(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        var token = _lifetime.Token;
        Retry.Visibility = Visibility.Collapsed;
        TimelineCount.Text = Local("Loading samples…", "جارٍ تحميل الأمثلة…");
        try
        {
            var timeline = await Timeline.LoadSamplesAsync(_culture, _stress, token);
            if (token.IsCancellationRequested) return;
            _timeline = timeline;
            PreviewMetrics.Log.CatalogReady(timeline.Count);
            Search.IsEnabled = true;
            await ApplyAsync(false);
            await ProbeRenderingAsync(TimelineCount, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            TimelineCount.Text = Local("Could not load the preview samples.", "تعذر تحميل أمثلة المعاينة.");
            Retry.Visibility = Visibility.Visible;
        }
    }

    private void FocusSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_stage != ReviewStage.Timeline || !Search.IsEnabled) return;
        Search.Focus(FocusState.Keyboard);
        Search.SelectAll();
        args.Handled = true;
    }

    private async void SearchChanged(object sender, TextChangedEventArgs args)
    {
        if (_stage == ReviewStage.Timeline && _timeline is not null && !_lifetime.IsCancellationRequested)
            await ApplyAsync(true);
    }

    private async Task ApplyAsync(bool debounce)
    {
        if (_timeline is null) return;
        _pending?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pending = request;
        string query = Search.Text;
        RefreshPreviewAvailability();
        try
        {
            if (debounce) await Task.Delay(120, request.Token);
            var results = await _timeline.FilterAsync(query, request.Token);
            if (request.IsCancellationRequested || _pending != request ||
                !string.Equals(query, Search.Text, StringComparison.Ordinal)) return;
            var selected = Sessions.SelectedItem as TimelineRow;
            Sessions.ItemsSource = results;
            Sessions.SelectedItem = selected is not null && results.Contains(selected)
                ? selected : results.FirstOrDefault();
            if (Sessions.SelectedItem is { } item) Sessions.ScrollIntoView(item);
            TimelineCount.Text = results.Count switch
            {
                0 when _timeline.Count == 0 => Local("No sample snapshots.", "لا توجد لقطات تجريبية."),
                0 => Local("No matches. Try another search.", "لا توجد نتائج. جرّب بحثًا آخر."),
                _ => Local($"Showing {results.Count} of {_timeline.Count}", $"عرض {results.Count} من {_timeline.Count}")
            };
            _boundSearch = query;
            PreviewMetrics.Log.ResultsBound(results.Count);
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
        if (_docsImageDirectory is not null && string.Equals(query, _boundSearch, StringComparison.Ordinal))
        {
            string? image = query switch
            {
                "2026-12-13" when TimelineCount.Text == "Showing 2 of 4" => "timeline.png",
                "timetable" when TimelineCount.Text == "Showing 1 of 4" => "search.png",
                _ => null
            };
            if (image is not null)
                await CaptureDocsAsync(image, () => _stage == ReviewStage.Timeline && _pending is null &&
                    Search.Text == query && _boundSearch == query, _lifetime.Token);
        }
    }

    private bool PreviewSelectionIsCurrent() =>
        !_lifetime.IsCancellationRequested && _stage == ReviewStage.Timeline && _pending is null &&
        string.Equals(_boundSearch, Search.Text, StringComparison.Ordinal) &&
        Sessions.SelectedItem is TimelineRow;

    private void RefreshPreviewAvailability()
    {
        if (OpenPreview is { } button) button.IsEnabled = PreviewSelectionIsCurrent();
    }

    private void SessionSelected(object sender, SelectionChangedEventArgs args)
    {
        var row = Sessions.SelectedItem as TimelineRow;
        Detail.Text = row?.Detail ?? "";
        Footer.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshPreviewAvailability();
    }

    private async void OpenPreviewClicked(object sender, RoutedEventArgs args)
    {
        // Equal result counts can hide a pending selection change. Do not open
        // any snapshot until the exact current search has been applied.
        if (!PreviewSelectionIsCurrent() || Sessions.SelectedItem is not TimelineRow row) return;
        _reviewRow = row;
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
        _reviewRequest?.Cancel();
        _stage = ReviewStage.Timeline;
        _reviewRow = null;
        ReviewItems.ItemsSource = null;
        ReviewPane.Visibility = Visibility.Collapsed;
        TimelinePane.Visibility = Visibility.Visible;
        await ApplyAsync(false);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_lifetime.IsCancellationRequested && _stage == ReviewStage.Timeline)
                OpenPreview.Focus(FocusState.Programmatic);
        });
    }

    private async Task ShowInspectionAsync(ReviewStage stage)
    {
        if (_reviewRow is not { } row || _lifetime.IsCancellationRequested) return;
        _reviewRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reviewRequest = request;
        _stage = stage;
        ReviewTitle.Text = stage == ReviewStage.Preview
            ? Local("Snapshot preview", "معاينة اللقطة")
            : Local("Restore review", "مراجعة الاستعادة");
        Back.Content = stage == ReviewStage.Preview
            ? Local("Back to timeline", "العودة إلى المخطط الزمني")
            : Local("Back to preview", "العودة إلى المعاينة");
        TimelinePane.Visibility = Visibility.Collapsed;
        ReviewPane.Visibility = Visibility.Visible;
        ReviewDate.Text = row.Date;
        ReviewStatus.Text = Local("Checking the selected snapshot…", "جارٍ التحقق من اللقطة المحددة…");
        ReviewTrust.Text = "";
        ReviewOptions.Text = "";
        ReviewItems.ItemsSource = null;
        PreviewOptionsPane.Visibility = Visibility.Collapsed;
        Next.Visibility = Visibility.Collapsed;
        Next.IsEnabled = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_lifetime.IsCancellationRequested && _stage == stage && _reviewRow == row)
                Back.Focus(FocusState.Programmatic);
        });
        try
        {
            // The preview describes captured items. The review applies the chosen
            // options and independently checks that the source has not changed.
            var result = await _review.InspectAsync(row,
                stage == ReviewStage.Preview || IncludeBrowsers.IsChecked == true,
                stage == ReviewStage.Preview || IncludePositions.IsChecked == true, request.Token);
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
            if (stage == ReviewStage.Review)
            {
                await ProbeRenderingAsync(ReviewStatus, request.Token);
                if (result.Available && result.Items.Count == 6 && IncludeBrowsers.IsChecked == false)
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
        if (!_probeRendering || token.IsCancellationRequested) return;
        string part = marker == TimelineCount ? "timeline" : "review";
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
