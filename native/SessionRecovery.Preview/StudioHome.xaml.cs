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
    private bool _compactActions;

    internal event Action? StudioRequested;
    internal event Action? FileRequested;
    internal event Action? OwnLayoutRequested;
    internal event Action? LatestRequested;
    internal event Action? RetryRequested;
    internal TextBlock ReadinessMarker => LatestDate;

    public StudioHome() : this(CultureInfo.GetCultureInfo("en-US")) { }

    internal StudioHome(CultureInfo culture)
    {
        _culture = culture;
        InitializeComponent();
        HomeTitle.Text = Text("Recovery overview", "نظرة عامة على الاستعادة");
        HomeIntroduction.Text = Text("Session Recovery · on this PC", "استعادة الجلسة · على هذا الكمبيوتر");
        SampleBadge.Text = Text("Read-only preview", "معاينة للقراءة فقط");
        HeroHeading.Text = Text("Get back to the work that matters.", "عُد إلى العمل الذي يهمك.");
        HeroDetails.Text = Text("Open one of your saved snapshots, or explore the sample timeline. Nothing will be restored yet.",
            "افتح إحدى لقطاتك المحفوظة أو استكشف المخطط الزمني التجريبي. لن يُستعاد أي شيء الآن.");
        HomeOpenFile.Content = Text("Open snapshot file…", "فتح ملف لقطة…");
        OpenStudio.Content = Text("Explore sample timeline", "استكشاف المخطط التجريبي");
        LatestTitle.Text = Text("Latest readable sample", "أحدث لقطة تجريبية قابلة للقراءة");
        InspectLatest.Content = Text("Inspect latest sample", "فحص أحدث لقطة تجريبية");
        Reload.Content = Text("Reload samples", "إعادة تحميل الأمثلة");
        HomeDisclaimer.Text = Text("Opening a snapshot does not change the file, add it to your history, or start recovery.",
            "فتح لقطة لا يغيّر ملفها ولا يضيفها إلى سجلك ولا يبدأ الاستعادة.");
        OwnLayoutTitle.Text = Text("This preview window", "نافذة المعاينة هذه");
        OwnLayoutButton.Content = Text("Window layout…", "تخطيط النافذة…");
        OwnLayoutStatus.Text = Text("Save or review its position and size. Other apps are not affected.",
            "احفظ موضعها وحجمها أو راجعهما. لا تتأثر التطبيقات الأخرى.");
        Present(null);
    }

    private string Text(string english, string arabic) => _culture.TwoLetterISOLanguageName == "ar" ? arabic : english;

    internal void Present(Timeline? timeline, bool failed = false)
    {
        string count = timeline?.Count.ToString(_culture) ?? "—";
        // Every count on every surface goes through the same agreement helper: Arabic wants the
        // dual for two and the 3-to-10 plural, and a hand-built line gets that wrong.
        string samples = timeline is null ? "—" : NativeLanguage.Count(_culture, timeline.Count,
            "sample", "samples", "مثال", "مثالان", "أمثلة");
        TotalValue.Text = timeline is null ? "" :
            Text($"{samples}  ·  {timeline.ReadableCount} readable  ·  {timeline.AttentionCount} need attention",
                $"{samples}  ·  {timeline.ReadableCount} قابلة للقراءة  ·  {timeline.AttentionCount} تحتاج إلى مراجعة");
        AutomationProperties.SetName(TotalValue, Text($"Sample captures: {count}", $"لقطات تجريبية: {count}"));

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

    internal async Task FocusEntryAsync(bool recent = false, bool file = false)
    {
        Button target = file && HomeOpenFile.IsEnabled ? HomeOpenFile : recent && InspectLatest.IsEnabled ? InspectLatest : OpenStudio;
        if (target.XamlRoot is null || !target.IsEnabled) return;
        // After the host and navigation have laid out, the real returning
        // control should scroll into view. The title may leave the viewport.
        target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        if (target.ActualHeight <= 0) UpdateLayout();
        _ = await FocusManager.TryFocusAsync(target, FocusState.Programmatic);
    }

    private void HomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || HomeActions is null) return;
        HeroSeal.Visibility = e.NewSize.Width >= 650 ? Visibility.Visible : Visibility.Collapsed;
        bool compact = e.NewSize.Width < 540;
        if (_compactActions == compact) return;
        _compactActions = compact;
        Grid.SetColumn(OpenStudio, compact ? 0 : 1);
        Grid.SetRow(OpenStudio, compact ? 1 : 0);
    }

    internal void SetFileCommand(bool allowed, bool enabled)
    {
        HomeOpenFile.Visibility = allowed ? Visibility.Visible : Visibility.Collapsed;
        HomeOpenFile.IsEnabled = enabled;
    }

    internal void SetFileMessage(string text)
    {
        HomeFileMessage.Text = text;
        HomeFileMessage.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetOwnedLayoutAvailable(bool available) =>
        OwnLayoutArea.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

    internal void SetOwnedLayoutStatus(string text, bool busy)
    {
        OwnLayoutButton.IsEnabled = !busy;
        OwnLayoutStatus.Text = text;
        OwnLayoutProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void FocusOwnedLayout()
    {
        if (OwnLayoutButton.IsEnabled && OwnLayoutArea.Visibility == Visibility.Visible)
        {
            OwnLayoutButton.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            OwnLayoutButton.Focus(FocusState.Programmatic);
        }
    }

    private void OwnLayoutClicked(object sender, RoutedEventArgs e) => OwnLayoutRequested?.Invoke();
    private void OpenStudioClicked(object sender, RoutedEventArgs e) => StudioRequested?.Invoke();
    private void OpenFileClicked(object sender, RoutedEventArgs e) => FileRequested?.Invoke();
    private void InspectLatestClicked(object sender, RoutedEventArgs e) => LatestRequested?.Invoke();
    private void ReloadClicked(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
}
