using System.Globalization;
using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

public sealed class TimelineRow
{
    private readonly SnapshotSummary _snapshot;
    private readonly string _isoDate;

    internal TimelineRow(SnapshotSummary snapshot, CultureInfo culture)
    {
        _snapshot = snapshot;
        var ar = culture.TwoLetterISOLanguageName == "ar";
        string Local(string english, string arabic) => ar ? arabic : english;
        var at = snapshot.CapturedAt?.ToUniversalTime();
        _isoDate = at?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        Date = at is null ? Local("Unknown capture time", "وقت الالتقاط غير معروف")
            : at.Value.ToString("ddd, dd MMM yyyy  •  HH:mm", culture) + " UTC";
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
    public string Status { get; }
    public string Summary { get; }
    public string Detail { get; }
    public string AccessibleName => $"{Date}. {Status}. {Summary}";

    internal bool Matches(string term) =>
        _isoDate.Contains(term, StringComparison.Ordinal) ||
        Date.Contains(term, StringComparison.OrdinalIgnoreCase) || _snapshot.Matches(term);

    public override string ToString() => AccessibleName;
}

public sealed class Timeline
{
    private readonly TimelineRow[] _rows;
    public int Count => _rows.Length;

    private Timeline(TimelineRow[] rows) => _rows = rows;

    // The preview never consults the previous app's data directory or process switches.
    public static async Task<Timeline> LoadSamplesAsync(CultureInfo culture, bool stress,
        CancellationToken cancellationToken = default)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "Samples");
        var catalog = await new SnapshotReader().LoadAsync(directory,
            now: new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Stress only the virtualized view. This does not simulate 2,000 file reads.
        int count = stress && catalog.Rows.Count > 0 ? 2000 : catalog.Rows.Count;
        var rows = new TimelineRow[count];
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows[i] = new TimelineRow(catalog.Rows[i % catalog.Rows.Count], culture);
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
}
