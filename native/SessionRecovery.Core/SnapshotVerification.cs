namespace SessionRecovery.Core;

public enum SnapshotVerificationStatus { Verified, Warning, Corrupt }

public sealed record SnapshotVerificationItem(Guid Id, DateTimeOffset? CapturedAt,
    SnapshotVerificationStatus Status, string Reason);

/// <summary>
/// Walks every capture in a profile and says, per capture, whether it can still be restored. The
/// app can only ask this one capture at a time, through a review that needs a chosen id; the
/// question a person asks when they reach for a command line - is my data still intact - needs
/// every capture at once, and needs the answer to be the same walk every time.
/// </summary>
public sealed record SnapshotVerification(int Total, int Verified, int Warnings, int Corrupt,
    IReadOnlyList<SnapshotVerificationItem> Items)
{
    public static SnapshotVerification Evaluate(LocalCaptureStore store, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(store);
        var items = new List<SnapshotVerificationItem>();
        foreach (var row in store.List(token))
        {
            token.ThrowIfCancellationRequested();
            if (row.Status == LocalCaptureStatus.Unavailable)
            {
                items.Add(new(row.Id, row.CapturedAt, SnapshotVerificationStatus.Corrupt,
                    "unreadable: the record could not be listed"));
                continue;
            }
            LocalCaptureSnapshot? read;
            try
            {
                // Reading it back with its own digest is the check that the bytes on disk are still
                // the bytes the digest was taken from. A null answer is the store saying they are not.
                read = store.Read(row.Id, row.SourceSha256);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                items.Add(new(row.Id, row.CapturedAt, SnapshotVerificationStatus.Corrupt,
                    "unreadable: " + exception.Message));
                continue;
            }
            if (read is null)
            {
                items.Add(new(row.Id, row.CapturedAt, SnapshotVerificationStatus.Corrupt,
                    "the capture does not read back as the digest recorded for it"));
                continue;
            }
            if (read.Targets.Count == 0)
            {
                items.Add(new(row.Id, row.CapturedAt, SnapshotVerificationStatus.Warning,
                    "readable, but it holds nothing to restore"));
                continue;
            }
            if (row.Imported)
            {
                items.Add(new(row.Id, row.CapturedAt, SnapshotVerificationStatus.Warning,
                    "readable, imported from the 4.x product: restoring it asks for confirmation first"));
                continue;
            }
            items.Add(new(row.Id, row.CapturedAt, SnapshotVerificationStatus.Verified, "verified"));
        }
        return new(items.Count,
            items.Count(item => item.Status == SnapshotVerificationStatus.Verified),
            items.Count(item => item.Status == SnapshotVerificationStatus.Warning),
            items.Count(item => item.Status == SnapshotVerificationStatus.Corrupt),
            items.AsReadOnly());
    }
}
