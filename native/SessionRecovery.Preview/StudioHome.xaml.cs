using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class StudioHome : UserControl
{
    private readonly CultureInfo _culture;
    private bool _compactCards;

    internal event Action? StudioRequested;
    internal event Action? LatestRequested;
    internal event Action? RetryRequested;
    internal TextBlock ReadinessMarker => LatestDate;

    public StudioHome() : this(CultureInfo.GetCultureInfo("en-US")) { }

    internal StudioHome(CultureInfo culture)
    {
        _culture = culture;
        InitializeComponent();
        HomeTitle.Text = Text("Recovery overview", "نظرة عامة على الاستعادة");
        HomeIntroduction.Text = Text("Session Recovery · local sample workspace", "استعادة الجلسة · مساحة تجريبية محلية");
        SampleBadge.Text = Text("Read-only preview", "معاينة للقراءة فقط");
        HeroHeading.Text = Text("Get back to the work that matters.", "عُد إلى العمل الذي يهمك.");
        HeroDetails.Text = Text("Start with a saved moment. See its apps, folders and browser tabs before you review recovery choices.",
            "ابدأ من لقطة محفوظة. اطّلع على تطبيقاتها ومجلداتها وعلامات تبويبها قبل مراجعة خيارات الاستعادة.");
        OpenStudio.Content = Text("Open Recovery Studio", "فتح استوديو الاستعادة");
        TotalLabel.Text = Text("Sample captures", "لقطات تجريبية");
        ReadableLabel.Text = Text("Readable", "قابلة للقراءة");
        AttentionLabel.Text = Text("Need attention", "تحتاج إلى مراجعة");
        LatestTitle.Text = Text("Latest readable sample", "أحدث لقطة تجريبية قابلة للقراءة");
        InspectLatest.Content = Text("Inspect latest sample", "فحص أحدث لقطة تجريبية");
        Reload.Content = Text("Reload samples", "إعادة تحميل الأمثلة");
        HomeDisclaimer.Text = Text("Fictional snapshots only. No protection status is reported, and no files, apps or links will open.",
            "لقطات خيالية فقط. لا تُعرض حالة حماية، ولن تُفتح ملفات أو تطبيقات أو روابط.");
        Present(null);
    }

    private string Text(string english, string arabic) => _culture.TwoLetterISOLanguageName == "ar" ? arabic : english;

    internal void Present(Timeline? timeline, bool failed = false)
    {
        static void Metric(TextBlock value, TextBlock label, int? count, CultureInfo culture)
        {
            value.Text = count?.ToString(culture) ?? "—";
            AutomationProperties.SetName(value, $"{label.Text}: {value.Text}");
        }
        Metric(TotalValue, TotalLabel, timeline?.Count, _culture);
        Metric(ReadableValue, ReadableLabel, timeline?.ReadableCount, _culture);
        Metric(AttentionValue, AttentionLabel, timeline?.AttentionCount, _culture);

        var recent = timeline?.MostRecentReadable;
        LatestDate.Text = recent?.Date ?? (failed
            ? Text("The sample catalog could not be read.", "تعذرت قراءة دليل الأمثلة.")
            : timeline is null
                ? Text("Looking for sample captures…", "جارٍ البحث عن لقطات تجريبية…")
                : Text("No readable sample to inspect.", "لا توجد لقطة تجريبية قابلة للقراءة والفحص."));
        LatestContents.Text = recent?.Summary ?? "";
        LatestContents.Visibility = recent is null ? Visibility.Collapsed : Visibility.Visible;
        InspectLatest.IsEnabled = recent is not null;
        Reload.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
    }

    internal async Task FocusEntryAsync(bool recent = false)
    {
        Button target = recent && InspectLatest.IsEnabled ? InspectLatest : OpenStudio;
        if (target.XamlRoot is null || !target.IsEnabled) return;
        // After the host and navigation have laid out, the real returning
        // control should scroll into view. The title may leave the viewport.
        target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        if (target.ActualHeight <= 0) UpdateLayout();
        _ = await FocusManager.TryFocusAsync(target, FocusState.Programmatic);
    }

    private void HomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || HomeMetrics is null) return;
        HeroSeal.Visibility = e.NewSize.Width >= 650 ? Visibility.Visible : Visibility.Collapsed;
        bool compact = e.NewSize.Width < 544;
        if (_compactCards == compact) return;
        _compactCards = compact;
        Grid.SetColumn(ReadableCard, compact ? 0 : 1);
        Grid.SetColumn(AttentionCard, compact ? 0 : 2);
        Grid.SetRow(ReadableCard, compact ? 1 : 0);
        Grid.SetRow(AttentionCard, compact ? 2 : 0);
        foreach (var card in new[] { TotalCard, ReadableCard, AttentionCard })
            Grid.SetColumnSpan(card, compact ? 3 : 1);
    }

    private void OpenStudioClicked(object sender, RoutedEventArgs e) => StudioRequested?.Invoke();
    private void InspectLatestClicked(object sender, RoutedEventArgs e) => LatestRequested?.Invoke();
    private void ReloadClicked(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
}
