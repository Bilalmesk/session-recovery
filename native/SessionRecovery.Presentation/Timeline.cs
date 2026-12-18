using System.Globalization;
using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

public sealed class TimelineRow
{
    internal SnapshotSummary Snapshot { get; }
    private readonly string _isoDate;

    internal TimelineRow(SnapshotSummary snapshot, CultureInfo culture)
    {
        Snapshot = snapshot;
        var ar = culture.TwoLetterISOLanguageName == "ar";
        string Local(string english, string arabic) => ar ? arabic : english;
        var at = snapshot.CapturedAt?.ToUniversalTime();
        _isoDate = at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        Date = at is null ? Local("Unknown capture time", "وقت الالتقاط غير معروف")
            : at.Value.ToString("ddd, dd MMM yyyy  •  HH:mm", culture) + " UTC";
        Day = at?.ToString("ddd, dd MMM yyyy", culture) ?? Local("Unknown capture day", "يوم التقاط غير معروف");
        Time = at is null ? Local("Time unknown", "الوقت غير معروف") : at.Value.ToString("HH:mm", culture) + " UTC";
        Status = snapshot.Status switch
        {
            SnapshotStatus.Verified => Local("Readable", "قابلة للقراءة"),
            SnapshotStatus.Warning => Local("Check details", "راجع التفاصيل"),
            SnapshotStatus.Locked => Local("Locked", "مقفلة"),
            SnapshotStatus.Unsupported => Local("Unsupported", "غير مدعومة"),
            SnapshotStatus.Corrupt => Local("Damaged", "تالفة"),
            _ => Local("Unavailable", "غير متاحة")
        };
        var c = snapshot.Counts;
        Summary = snapshot.IsReadable
            ? Local($"Apps: {c.Apps}   ·   Folders: {c.Folders}   ·   Tabs: {c.Tabs}",
                    $"التطبيقات: {c.Apps}   ·   المجلدات: {c.Folders}   ·   علامات التبويب: {c.Tabs}")
            : Local("Contents unavailable", "المحتوى غير متاح");
        string details = snapshot.IsReadable
            ? Local($"Browsers: {c.Browsers}   ·   Documents: {c.Documents}",
                    $"المتصفحات: {c.Browsers}   ·   المستندات: {c.Documents}")
            : Local("The original file was not changed.", "لم يتم تغيير الملف الأصلي.");
        if (snapshot.IsReadable && snapshot.RequiresConfirmation)
            details += Local("   ·   Origin unconfirmed", "   ·   المصدر غير مؤكد");
        if (snapshot.IsReadable && snapshot.Issues.Count != 0)
            details += Local($"   ·   Warnings: {snapshot.Issues.Count}", $"   ·   التنبيهات: {snapshot.Issues.Count}");
        Detail = details;
    }

    public string Date { get; }
    public string Day { get; }
    public string Time { get; }
    internal string DayKey => _isoDate;
    public string Status { get; }
    public string Summary { get; }
    public string Detail { get; }
    public (int Apps, int Folders, int Tabs)? ReadableContents => Snapshot.IsReadable
        ? (Snapshot.Counts.Apps, Snapshot.Counts.Folders, Snapshot.Counts.Tabs) : null;
    public string AccessibleName => $"{Date}. {Status}. {Summary}";

    internal bool Matches(string term) =>
        _isoDate.Contains(term, StringComparison.Ordinal) ||
        Date.Contains(term, StringComparison.OrdinalIgnoreCase) || Snapshot.Matches(term);

    public override string ToString() => AccessibleName;
}

public enum StudioFilter { All, Readable, NeedsAttention }

public sealed record StudioTimelineEntry(TimelineRow Row, bool StartsDay);

public sealed class Timeline
{
    private readonly TimelineRow[] _rows;
    public int Count => _rows.Length;

    private readonly IReadOnlyList<StudioTimelineEntry> _studioRows;
    public int ReadableCount { get; }
    public int AttentionCount => Count - ReadableCount;
    public TimelineRow? MostRecentReadable { get; }

    private Timeline(TimelineRow[] rows)
    {
        _rows = rows;
        _studioRows = Group(rows, default);
        ReadableCount = rows.Count(row => row.Snapshot.Status == SnapshotStatus.Verified);
        MostRecentReadable = rows.FirstOrDefault(row => row.Snapshot.IsReadable);
    }

    // The preview never consults the previous app's data directory or process switches.
    public static async Task<Timeline> LoadSamplesAsync(CultureInfo culture, bool stress,
        CancellationToken cancellationToken = default, int stressSize = 2000)
    {
        if (stressSize is not (2000 or 10000)) throw new ArgumentOutOfRangeException(nameof(stressSize));
        string directory = Path.Combine(AppContext.BaseDirectory, "Samples");
        var catalog = await new SnapshotReader().LoadAsync(directory,
            now: ReviewWorkflow.SampleTime,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // These are distinct presentation identities over bundled synthetic data.
        // The stress switch exercises virtualization, not disk scanning.
        int count = stress && catalog.Rows.Count > 0 ? stressSize : catalog.Rows.Count;
        var rows = new TimelineRow[count];
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int source = stress ? (int)((long)i * catalog.Rows.Count / count) : i;
            rows[i] = new TimelineRow(catalog.Rows[source], culture);
        }
        return new Timeline(rows);
    }

    public Task<IReadOnlyList<TimelineRow>> FilterAsync(string search, CancellationToken cancellationToken)
    {
        var term = search.Trim();
        cancellationToken.ThrowIfCancellationRequested();
        if (term.Length == 0)
            return Task.FromResult<IReadOnlyList<TimelineRow>>(Array.AsReadOnly(_rows));

        return Task.Run<IReadOnlyList<TimelineRow>>(() =>
        {
            List<TimelineRow> results = [];
            foreach (var row in _rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.Matches(term))
                    results.Add(row);
            }
            return results.AsReadOnly();
        }, cancellationToken);
    }

    // The view receives a flat, bounded list. Visual day headings avoid nested
    // ItemsControls or a parent ScrollViewer that would defeat virtualization.
    public Task<IReadOnlyList<StudioTimelineEntry>> StudioFilterAsync(string search, StudioFilter filter,
        CancellationToken token)
    {
        var query = search.Trim();
        token.ThrowIfCancellationRequested();
        if (query.Length == 0 && filter == StudioFilter.All)
            return Task.FromResult(_studioRows);

        return Task.Run<IReadOnlyList<StudioTimelineEntry>>(() =>
        {
            var matches = new List<TimelineRow>();
            // Large fixture histories repeat the same summaries. Avoid redoing
            // the potentially expensive string index on an identical summary.
            var lastMatch = false;
            SnapshotSummary? last = null;
            foreach (TimelineRow row in _rows)
            {
                token.ThrowIfCancellationRequested();
                bool readable = row.Snapshot.Status == SnapshotStatus.Verified;
                if ((filter == StudioFilter.Readable && !readable) ||
                    (filter == StudioFilter.NeedsAttention && readable)) continue;
                if (!ReferenceEquals(last, row.Snapshot))
                {
                    last = row.Snapshot;
                    lastMatch = query.Length == 0 || row.Matches(query);
                }
                if (lastMatch) matches.Add(row);
            }
            return Group(matches, token);
        }, token);
    }

    private static IReadOnlyList<StudioTimelineEntry> Group(IReadOnlyList<TimelineRow> rows, CancellationToken token)
    {
        var entries = new StudioTimelineEntry[rows.Count];
        string? day = null;
        for (int i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            entries[i] = new StudioTimelineEntry(row, day != row.DayKey);
            day = row.DayKey;
        }
        return Array.AsReadOnly(entries);
    }
}
