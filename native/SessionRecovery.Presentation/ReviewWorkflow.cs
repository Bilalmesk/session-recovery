using System.Globalization;
using System.Text;
using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

public enum SamplePause { None, Active, Expired, Invalid }
// The checkbox stores no executable, path or arguments. Its index is valid
// only in this one preview and never becomes a global application rule.
public sealed class AppReviewChoice
{
    internal int Index { get; init; } = -1;
    public string Caption { get; init; } = "";
    public string AccessibleName { get; init; } = "";
    public bool Visible => Index >= 0;
    public string AutomationId => Visible ? $"SkipReviewApp{Index}" : "";
    public bool? Skip { get; set; } = false;
}

public sealed record ReviewRow(string Label, string Kind, string Details)
{
    public AppReviewChoice Choice { get; init; } = new();
    public string AccessibleName => $"{Kind}: {Label}. {Details}";
    public override string ToString() => AccessibleName;
}

public sealed record ReviewInspection(PreviewStatus Status, string Message, string Trust,
    string Options, IReadOnlyList<ReviewRow> Items)
{
    public bool Available => Status == PreviewStatus.Available;
}

// Value-only selection captured when the user advances. Back rehydrates
// choices without carrying a mutable row or a label into another snapshot.
public sealed class AppReviewScope
{
    private readonly HashSet<int> _skipped;
    public static AppReviewScope NewPreview { get; } = new(true, []);
    internal bool Choosing { get; }
    private AppReviewScope(bool choosing, HashSet<int> skipped) => (Choosing, _skipped) = (choosing, skipped);
    internal bool Skipped(int index) => _skipped.Contains(index);
    public AppReviewScope BackToPreview() => new(true, _skipped);
    public static AppReviewScope Review(IEnumerable<ReviewRow> rows) =>
        new(false, rows.Where(r => r.Choice.Visible && r.Choice.Skip == true)
            .Select(r => r.Choice.Index).ToHashSet());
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
        CancellationToken token, AppReviewScope? scope = null)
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

        var targets = new List<ReviewRow>(preview.Targets.Count);
        int skipped = 0;
        foreach (var item in preview.Targets)
        {
            token.ThrowIfCancellationRequested();
            if (OmitApp(scope, item.Kind, item.SourceIndex)) { skipped++; continue; }
            targets.Add(Describe(item.Kind, item.SourceIndex, item.Label, item.DocumentCount, item.UnsavedWindows,
                item.FolderCount, item.ProfileCount, item.TabCount, item.Placement is not null, scope));
        }

        var trust = preview.RequiresConfirmation
            ? L("Origin or integrity is unconfirmed. These items are for review only.",
                "مصدر اللقطة أو سلامتها غير مؤكَّدين. هذه العناصر للمراجعة فقط.")
            : L("Source matches the selected snapshot. No restore action is available here.",
                "يتطابق المصدر مع اللقطة المحددة. الاستعادة غير متاحة هنا.");
        var summary = L(
            $"Browser items: {(browsers ? "included" : "excluded")} · Saved window positions: {(positions ? "included" : "excluded")} · Captured displays: {preview.MonitorCount}",
            $"عناصر المتصفح: {(browsers ? "مشمولة" : "مستبعدة")} · مواضع النوافذ: {(positions ? "مشمولة" : "مستبعدة")} · الشاشات الملتقطة: {preview.MonitorCount}");

        return new(preview.Status, targets.Count == 0
            ? L("Nothing matches these review options.", "لا توجد عناصر تطابق خيارات المراجعة.")
            : L($"{targets.Count} items", $"{targets.Count} من العناصر"), trust, summary + SkippedSummary(skipped), targets.AsReadOnly());
    }

    public string FormatSelectedDate(SelectedSnapshot selected) => selected.CapturedAt is { } at
        ? at.ToUniversalTime().ToString("ddd, dd MMM yyyy  •  HH:mm", _culture) + " UTC"
        : L("Unknown capture time", "وقت الالتقاط غير معروف");

    public ReviewInspection InspectSelected(SelectedSnapshot selected, bool browsers, bool positions,
        CancellationToken token, AppReviewScope? scope = null)
    {
        token.ThrowIfCancellationRequested();
        if (!selected.CanReview)
            return new(PreviewStatus.SourceUnavailable,
                L("This file is not available for review.", "هذا الملف غير متاح للمراجعة."), "", "", []);
        var rows = new List<ReviewRow>();
        int skipped = 0;
        foreach (var item in selected.Items)
        {
            token.ThrowIfCancellationRequested();
            if (!browsers && item.Kind == TargetKind.Browser) continue;
            if (OmitApp(scope, item.Kind, item.SourceIndex)) { skipped++; continue; }
            rows.Add(Describe(item.Kind, item.SourceIndex, item.Label, item.DocumentCount, item.UnsavedWindows,
                item.FolderCount, item.ProfileCount, item.TabCount, positions && item.HasSavedPosition, scope));
        }
        var details = rows.Count == 0 ? L("No items match these choices.", "لا توجد عناصر تطابق هذه الخيارات.")
            : L($"{rows.Count} items", $"{rows.Count} من العناصر");
        if (selected.WarningCount > 0)
            details += L($" · {selected.WarningCount} verification warnings",
                $" · {selected.WarningCount} تنبيهات تحقق");
        var trust = L("Opened for this review only. Source unconfirmed; not added to history.",
            "فُتح لهذه المراجعة فقط. المصدر غير مؤكد ولم تُضف اللقطة إلى السجل.");
        var options = L(
            $"Browser items: {(browsers ? "included" : "excluded")} · Saved window positions: {(positions ? "included" : "excluded")} · Captured displays: {selected.MonitorCount}",
            $"عناصر المتصفح: {(browsers ? "مشمولة" : "مستبعدة")} · مواضع النوافذ: {(positions ? "مشمولة" : "مستبعدة")} · الشاشات الملتقطة: {selected.MonitorCount}");
        return new(PreviewStatus.Available, details, trust, options + SkippedSummary(skipped), rows.AsReadOnly());
    }

    private static bool OmitApp(AppReviewScope? scope, TargetKind kind, int index) =>
        kind == TargetKind.App && scope is { Choosing: false } && scope.Skipped(index);

    private string SkippedSummary(int count) => count == 0 ? "" :
        L($" · Apps skipped: {count}", $" · التطبيقات المتخطاة: {count}");

    private ReviewRow Describe(TargetKind targetKind, int index, string sourceLabel, int docs, int unsaved,
        int folders, int profiles, int tabs, bool positioned, AppReviewScope? scope)
    {
        string kind = targetKind switch
        {
            TargetKind.App => L("App", "تطبيق"),
            TargetKind.Folder => L("Folder", "مجلد"),
            TargetKind.Browser => L("Browser", "متصفح"),
            TargetKind.Workspace => L("Workspace", "مساحة عمل"),
            TargetKind.Remote => L("Remote session", "جلسة بعيدة"),
            _ => L("Item", "عنصر")
        };
        var label = SafeLabel.IsDisplayText(sourceLabel) ? sourceLabel : $"{kind} {index + 1}";
        string details = targetKind switch
        {
            TargetKind.App => L($"Documents: {docs} · Unsaved-work hints: {unsaved}",
                $"المستندات: {docs} · مؤشرات العمل غير المحفوظ: {unsaved}") +
                (positioned ? L(" · Saved window position", " · موضع نافذة محفوظ") : ""),
            TargetKind.Browser => L($"Profiles: {profiles} · Tabs: {tabs}",
                $"ملفات التعريف: {profiles} · علامات التبويب: {tabs}"),
            TargetKind.Workspace => L($"Folders: {folders} · Tabs: {tabs}",
                $"المجلدات: {folders} · علامات التبويب: {tabs}"),
            _ => ""
        };
        if (targetKind != TargetKind.App || scope is not { Choosing: true })
            return new(label, kind, details);
        var caption = L("Skip this time", "تخطَّ هذه المرة");
        return new(label, kind, details)
        {
            Choice = new AppReviewChoice
            {
                Index = index, Skip = scope.Skipped(index), Caption = caption,
                AccessibleName = $"{caption}: {label} ({index + 1})"
            }
        };
    }
}
