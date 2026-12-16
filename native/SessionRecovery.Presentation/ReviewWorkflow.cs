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
            var item = preview.Targets[i];
            targets[i] = Describe(item.Kind, item.SourceIndex, item.Label, item.DocumentCount, item.UnsavedWindows,
                item.FolderCount, item.ProfileCount, item.TabCount, item.Placement is not null);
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

    public string FormatSelectedDate(SelectedSnapshot selected) => selected.CapturedAt is { } at
        ? at.ToUniversalTime().ToString("ddd, dd MMM yyyy  •  HH:mm", _culture) + " UTC"
        : L("Unknown capture time", "وقت الالتقاط غير معروف");

    public ReviewInspection InspectSelected(SelectedSnapshot selected, bool browsers, bool positions,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!selected.CanReview)
            return new(PreviewStatus.SourceUnavailable,
                L("This file is not available for review.", "هذا الملف غير متاح للمراجعة."), "", "", []);
        var rows = new List<ReviewRow>();
        foreach (var item in selected.Items)
        {
            token.ThrowIfCancellationRequested();
            if (!browsers && item.Kind == TargetKind.Browser) continue;
            rows.Add(Describe(item.Kind, item.SourceIndex, item.Label, item.DocumentCount, item.UnsavedWindows,
                item.FolderCount, item.ProfileCount, item.TabCount, positions && item.HasSavedPosition));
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
        return new(PreviewStatus.Available, details, trust, options, rows.AsReadOnly());
    }

    private ReviewRow Describe(TargetKind targetKind, int index, string sourceLabel, int docs, int unsaved,
        int folders, int profiles, int tabs, bool positioned)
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
        return new(label, kind, details);
    }
}
