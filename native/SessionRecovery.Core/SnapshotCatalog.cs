namespace SessionRecovery.Core;

public enum SnapshotStatus { Verified, Warning, Corrupt, Locked, Unreadable, Unsupported }

public enum SnapshotIssue
{
    MissingFile, UnreadableFile, ReparsePoint, SizeLimit, LockedAccount, InvalidCompression,
    InvalidJson, MissingCapturedAt, InvalidCapturedAt, FutureCapturedAt, MissingSchemaVersion,
    UnsupportedSchema, MissingStateHash, MissingApps, MissingExplorer, MissingBrowsers,
    AppWithoutExe, InvalidDocuments, ProfileWithoutTabs, StatsMismatch, InvalidCollection
}

public readonly record struct SnapshotCounts(int Apps, int Folders, int Browsers, int Tabs, int Documents);

/// <summary>
/// Read-only projection, not a restore plan. No process arguments or decrypted payload
/// escape the reader. Search terms stay private; do not serialize or persist this index.
/// </summary>
public sealed class SnapshotSummary
{
    private readonly string[] searchTerms;
    private readonly DateTimeOffset? comparisonInstantUtc;

    public string FileName { get; }
    public string StoredSha256 { get; }
    public DateTimeOffset? CapturedAt { get; }
    public SnapshotStatus Status { get; }
    public IReadOnlyList<SnapshotIssue> Issues { get; }
    public SnapshotCounts Counts { get; }
    public bool RequiresConfirmation { get; }
    public bool IsReadable => Status is SnapshotStatus.Verified or SnapshotStatus.Warning;

    internal SnapshotSummary(string fileName, string sha256, SnapshotStatus status,
        SnapshotIssue[] issues, DateTimeOffset? capturedAt = null, SnapshotCounts counts = default,
        bool requiresConfirmation = true, string[]? terms = null, DateTimeOffset? comparisonInstantUtc = null)
    {
        FileName = fileName;
        StoredSha256 = sha256;
        Status = status;
        CapturedAt = capturedAt;
        Counts = counts;
        Issues = Array.AsReadOnly(issues);
        RequiresConfirmation = requiresConfirmation;
        searchTerms = terms ?? [];
        this.comparisonInstantUtc = comparisonInstantUtc;
    }

    /// <summary>Exact UTC time for comparison only; never a legacy-preview or restore decision.</summary>
    public bool TryGetComparableCaptureInstant(out DateTimeOffset utc)
    {
        utc = comparisonInstantUtc.GetValueOrDefault();
        return comparisonInstantUtc.HasValue;
    }

    public bool Matches(string query)
    {
        string needle = query.Trim();
        if (needle.Length == 0 || FileName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var value in searchTerms)
            if (value.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}

public sealed class SnapshotCatalog
{
    private const int MaxInspectedComparisonRows = 512;
    private const int MaxOfferedComparisonRows = 256;
    private readonly IReadOnlyList<SnapshotSummary> comparisonCandidates = [];
    private readonly bool comparisonCandidatesTruncated;
    public IReadOnlyList<SnapshotSummary> Rows { get; }

    internal SnapshotCatalog(IEnumerable<SnapshotSummary> rows, bool prepareComparison = false,
        CancellationToken token = default)
    {
        // Imported/copied files can have a new mtime but an old desktop.
        // A malformed newest file must not conceal the last readable one.
        var ordered = rows.OrderByDescending(x => x.CapturedAt)
            .ThenBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
        Rows = Array.AsReadOnly(ordered);
        if (prepareComparison)
            (comparisonCandidates, comparisonCandidatesTruncated) = BuildComparisonCandidates(ordered, token);
    }

    /// <summary>Bounded, exact comparison choices prepared in the existing catalog background read.</summary>
    public IReadOnlyList<SnapshotSummary> GetComparisonCandidates(out bool truncated)
    {
        truncated = comparisonCandidatesTruncated;
        return comparisonCandidates;
    }

    private static (IReadOnlyList<SnapshotSummary>, bool) BuildComparisonCandidates(SnapshotSummary[] ordered,
        CancellationToken token)
    {
        var inspected = new List<SnapshotSummary>();
        foreach (var row in ordered)
        {
            token.ThrowIfCancellationRequested();
            if (!row.TryGetComparableCaptureInstant(out _)) continue;
            inspected.Add(row);
            if (inspected.Count > MaxInspectedComparisonRows) break;
        }
        bool truncated = inspected.Count > MaxInspectedComparisonRows;
        if (truncated) inspected.RemoveAt(inspected.Count - 1);
        if (inspected.Count == 0) return ([], truncated);

        // Track only inspected names, but count aliases throughout the existing
        // catalog on its background worker rather than on the presentation/UI.
        var names = new HashSet<string>(inspected.Select(row => row.FileName), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ordered)
        {
            token.ThrowIfCancellationRequested();
            if (names.Contains(row.FileName) && !seen.Add(row.FileName)) aliases.Add(row.FileName);
        }

        var digests = new HashSet<string>(StringComparer.Ordinal);
        var choices = new List<SnapshotSummary>();
        foreach (var row in inspected)
        {
            token.ThrowIfCancellationRequested();
            if (aliases.Contains(row.FileName) || !digests.Add(row.StoredSha256)) continue;
            if (choices.Count == MaxOfferedComparisonRows) { truncated = true; break; }
            choices.Add(row);
        }
        return (choices.AsReadOnly(), truncated);
    }

    /// <summary>Previous-session candidate for a prompt, never permission to restore.</summary>
    public SnapshotSummary? LatestBeforeLogon(DateTimeOffset logonTime, DateTimeOffset now, int maxAgeHours = 72)
    {
        var age = TimeSpan.FromHours(Math.Abs((double)maxAgeHours));
        return Rows.FirstOrDefault(row => row.IsReadable && row.CapturedAt is { } at
            && IsBeforeLogon(at,logonTime,now,age));
    }

    // The current protected store and legacy read-only catalog use the same
    // strict two-second previous-session fence and inclusive maximum age.
    internal static bool IsBeforeLogon(DateTimeOffset at,DateTimeOffset logonTime,
        DateTimeOffset now,TimeSpan age) =>
        logonTime - at > TimeSpan.FromSeconds(2) && now - at <= age && at <= now;
}
