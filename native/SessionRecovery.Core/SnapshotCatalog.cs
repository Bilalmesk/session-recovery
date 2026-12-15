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
        bool requiresConfirmation = true, string[]? terms = null)
    {
        FileName = fileName;
        StoredSha256 = sha256;
        Status = status;
        CapturedAt = capturedAt;
        Counts = counts;
        Issues = Array.AsReadOnly(issues);
        RequiresConfirmation = requiresConfirmation;
        searchTerms = terms ?? [];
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
    public IReadOnlyList<SnapshotSummary> Rows { get; }

    internal SnapshotCatalog(IEnumerable<SnapshotSummary> rows)
    {
        // Imported/copied files can have a new mtime but an old desktop.
        // A malformed newest file must not conceal the last readable one.
        Rows = Array.AsReadOnly(rows.OrderByDescending(x => x.CapturedAt)
            .ThenBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>Previous-session candidate for a prompt, never permission to restore.</summary>
    public SnapshotSummary? LatestBeforeLogon(DateTimeOffset logonTime, DateTimeOffset now, int maxAgeHours = 72)
    {
        var age = TimeSpan.FromHours(Math.Abs((double)maxAgeHours));
        return Rows.FirstOrDefault(row => row.IsReadable && row.CapturedAt is { } at
            && logonTime - at > TimeSpan.FromSeconds(2) && now - at <= age && at <= now);
    }
}
