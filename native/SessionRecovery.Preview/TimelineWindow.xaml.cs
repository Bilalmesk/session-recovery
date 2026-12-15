using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CultureInfo _culture;
    private readonly bool _stress;
    private CancellationTokenSource? _pending;
    private Timeline? _timeline;
    private bool Arabic => _culture.TwoLetterISOLanguageName == "ar";
    private string Local(string en, string ar) => Arabic ? ar : en;

    public TimelineWindow()
    {
        var flags = Environment.GetCommandLineArgs();
        bool arabic = flags.Contains("--preview-ar") ||
            (!flags.Contains("--preview-en") && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar");
        _culture = CultureInfo.GetCultureInfo(arabic ? "ar-MA" : "en-US");
        _stress = flags.Contains("--preview-stress");
        InitializeComponent();

        Surface.FlowDirection = Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Surface.Language = _culture.Name;
        Title = Local("Session Recovery · Read-only preview", "استعادة الجلسة · معاينة للقراءة فقط");
        Header.Text = Local("Snapshots", "اللقطات");
        Explanation.Text = _stress
            ? Local("Preview only. Repeated sample rows for scrolling tests.",
                    "معاينة فقط. صفوف اختبار مكررة لتجربة التمرير.")
            : Local("Read-only preview. These are examples, not your saved sessions.",
                    "معاينة للقراءة فقط. هذه أمثلة وليست جلساتك المحفوظة.");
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
        Summary.Text = Local("Loading samples…", "جارٍ تحميل الأمثلة…");
        try
        {
            var timeline = await Timeline.LoadSamplesAsync(_culture, _stress, token);
            if (token.IsCancellationRequested) return;
            _timeline = timeline;
            PreviewMetrics.Log.CatalogReady(timeline.Count);
            Search.IsEnabled = true;
            await ApplyAsync(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            Summary.Text = Local("Could not load the preview samples.", "تعذر تحميل أمثلة المعاينة.");
            Retry.Visibility = Visibility.Visible;
        }
    }

    private void FocusSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!Search.IsEnabled) return;
        Search.Focus(FocusState.Keyboard);
        Search.SelectAll();
        args.Handled = true;
    }

    private async void SearchChanged(object sender, TextChangedEventArgs args)
    {
        if (_timeline is not null && !_lifetime.IsCancellationRequested)
            await ApplyAsync(true);
    }

    private async Task ApplyAsync(bool debounce)
    {
        if (_timeline is null) return;
        _pending?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pending = request;
        try
        {
            if (debounce) await Task.Delay(120, request.Token);
            var results = await _timeline.FilterAsync(Search.Text, request.Token);
            if (request.IsCancellationRequested || _pending != request) return;
            var selected = Sessions.SelectedItem as TimelineRow;
            Sessions.ItemsSource = results;
            Sessions.SelectedItem = selected is not null && results.Contains(selected)
                ? selected : results.FirstOrDefault();
            if (Sessions.SelectedItem is { } item) Sessions.ScrollIntoView(item);
            Summary.Text = results.Count switch
            {
                0 when _timeline.Count == 0 => Local("No sample snapshots.", "لا توجد لقطات تجريبية."),
                0 => Local("No matches. Try another search.", "لا توجد نتائج. جرّب بحثًا آخر."),
                _ => Local($"Showing {results.Count} of {_timeline.Count}", $"عرض {results.Count} من {_timeline.Count}")
            };
            PreviewMetrics.Log.ResultsBound(results.Count);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (_pending == request) _pending = null;
        }
    }

    private void SessionSelected(object sender, SelectionChangedEventArgs args)
    {
        var row = Sessions.SelectedItem as TimelineRow;
        Detail.Text = row?.Detail ?? "";
        Footer.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
