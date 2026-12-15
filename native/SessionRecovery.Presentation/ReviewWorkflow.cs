using System.Globalization;
using System.Text;
using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

public enum SamplePause { None, Active, Expired, Invalid }
public sealed record ReviewRow(string Label, string Kind, string Details)
{
    public string AccessibleName => $"{Kind}: {Label}. {Details}";
    public override string ToString() => AccessibleName;
}

public sealed record ReviewInspection(PreviewStatus Status, string Message, string Trust,
    string Options, IReadOnlyList<ReviewRow> Items)
{
    public bool Available => Status == PreviewStatus.Available;
}

public sealed class ReviewWorkflow
{
    internal static readonly DateTimeOffset SampleTime = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
    private readonly string _source;
    private readonly CultureInfo _culture;

    public ReviewWorkflow(CultureInfo culture)
        : this(Path.Combine(AppContext.BaseDirectory, "Samples"), culture) { }

    internal ReviewWorkflow(string source, CultureInfo culture)
    {
        _source = source;
        _culture = culture;
    }

    private string L(string en, string ar) => _culture.TwoLetterISOLanguageName == "ar" ? ar : en;

    public string PauseMessage(SamplePause sample)
    {
        ReadOnlyMemory<byte>? fixture = sample switch
        {
            SamplePause.Active => Encoding.UTF8.GetBytes("""{"paused":true,"resumeAt":"2026-12-15T01:00:00Z"}"""),
            SamplePause.Expired => Encoding.UTF8.GetBytes("""{"paused":true,"resumeAt":"2026-12-14T23:00:00Z"}"""),
            SamplePause.Invalid => Encoding.UTF8.GetBytes("""{"paused":"unknown"}"""),
            _ => (ReadOnlyMemory<byte>?)null
        };
        var marker = CapturePause.Parse(fixture, SampleTime);
        return marker.State switch
        {
            PauseState.Active => L("Sample capture is paused. Saved snapshots can still be reviewed.",
                "التقاط اللقطات التجريبية متوقف مؤقتًا. لا يزال بإمكانك مراجعة اللقطات المحفوظة."),
            PauseState.Expired => L("The sample pause has expired.", "انتهى التوقف المؤقت التجريبي."),
            PauseState.Invalid => L("Could not verify the sample capture pause.", "تعذر التحقق من توقف الالتقاط التجريبي."),
            _ => ""
        };
    }

    public async Task<ReviewInspection> InspectAsync(TimelineRow row, bool browsers, bool positions,
        CancellationToken token)
    {
        var options = new PreviewOptions { RestoreBrowsers = browsers, RestoreWindowPositions = positions };
        // Project only the content whose source hash still matches the selected row.
        // Never bind the raw source, app arguments, links or paths to the review UI.
        var preview = await new SnapshotReader().ReadPreviewAsync(_source, row.Snapshot,
            options, now: SampleTime, cancellationToken: token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (preview.Status != PreviewStatus.Available)
            return new(preview.Status, preview.Status == PreviewStatus.SourceChanged
                ? L("The snapshot changed. Return to the timeline and reopen the preview app to reload it.",
                    "تغيّرت اللقطة. عُد إلى المخطط الزمني وأعد فتح المعاينة لتحميلها.")
                : L("This snapshot’s contents are not available for review.",
                    "محتوى هذه اللقطة غير متاح للمراجعة."), "", "", []);

        var targets = new ReviewRow[preview.Targets.Count];
        for (int i = 0; i < targets.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            targets[i] = Describe(preview.Targets[i]);
        }

        var trust = preview.RequiresConfirmation
            ? L("Origin or integrity is unconfirmed. These items are for review only.",
                "مصدر اللقطة أو سلامتها غير مؤكَّدين. هذه العناصر للمراجعة فقط.")
            : L("Source matches the selected snapshot. No restore action is available here.",
                "يتطابق المصدر مع اللقطة المحددة. الاستعادة غير متاحة هنا.");
        var summary = L(
            $"Browser items: {(browsers ? "included" : "excluded")} · Saved window positions: {(positions ? "included" : "excluded")} · Captured displays: {preview.MonitorCount}",
            $"عناصر المتصفح: {(browsers ? "مشمولة" : "مستبعدة")} · مواضع النوافذ: {(positions ? "مشمولة" : "مستبعدة")} · الشاشات الملتقطة: {preview.MonitorCount}");

        return new(preview.Status, targets.Length == 0
            ? L("Nothing matches these review options.", "لا توجد عناصر تطابق خيارات المراجعة.")
            : L($"{targets.Length} items", $"{targets.Length} من العناصر"), trust, summary, Array.AsReadOnly(targets));
    }

    private ReviewRow Describe(PreviewTarget item)
    {
        string kind = item.Kind switch
        {
            TargetKind.App => L("App", "تطبيق"),
            TargetKind.Folder => L("Folder", "مجلد"),
            TargetKind.Browser => L("Browser", "متصفح"),
            TargetKind.Workspace => L("Workspace", "مساحة عمل"),
            TargetKind.Remote => L("Remote session", "جلسة بعيدة"),
            _ => L("Item", "عنصر")
        };
        var label = item.Label is { Length: > 0 and <= 80 } text &&
            !text.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format) &&
            text.IndexOfAny(['\\', '/', ':', '@']) < 0 ? text : $"{kind} {item.SourceIndex + 1}";
        string details = item.Kind switch
        {
            TargetKind.App => L($"Documents: {item.DocumentCount} · Unsaved-work hints: {item.UnsavedWindows}",
                $"المستندات: {item.DocumentCount} · مؤشرات العمل غير المحفوظ: {item.UnsavedWindows}") +
                (item.Placement is null ? "" : L(" · Saved window position", " · موضع نافذة محفوظ")),
            TargetKind.Browser => L($"Profiles: {item.ProfileCount} · Tabs: {item.TabCount}",
                $"ملفات التعريف: {item.ProfileCount} · علامات التبويب: {item.TabCount}"),
            TargetKind.Workspace => L($"Folders: {item.FolderCount} · Tabs: {item.TabCount}",
                $"المجلدات: {item.FolderCount} · علامات التبويب: {item.TabCount}"),
            _ => ""
        };
        return new(label, kind, details);
    }
}
