using System.Text.Json;

namespace SessionRecovery.Core;

public enum SelectedSnapshotStatus
{
    Ready, Warnings, UnsupportedType, NotLocal, LinkedOrOffline, TooLarge, Locked, Damaged, Unsupported, Unavailable
}

/// <summary>
/// An ephemeral view of the one file explicitly selected by the user. It owns no
/// path, restore targets, installation identity, URL, arguments, or raw bytes.
/// Target labels are optional display text, not instructions.
/// </summary>
public sealed record SelectedSnapshot(SelectedSnapshotStatus Status, DateTimeOffset? CapturedAt,
    int WarningCount, int MonitorCount, IReadOnlyList<SelectedSnapshotItem> Items)
{
    public bool CanReview => Status is SelectedSnapshotStatus.Ready or SelectedSnapshotStatus.Warnings;
}

public sealed record SelectedSnapshotItem(TargetKind Kind, int SourceIndex, string Label, int DocumentCount,
    int UnsavedWindows, int FolderCount, int ProfileCount, int TabCount, bool HasSavedPosition);

public sealed partial class SnapshotReader
{
    /// <summary>
    /// Previews one chosen file, never a directory or profile. Approval to read
    /// one file is not approval to retain, adopt, copy, launch or restore it.
    /// </summary>
    public static Task<SelectedSnapshot> ReadSelectedFileAsync(string path, CancellationToken token = default)
    {
        // Distinct, bounded workspace entry point; not the background capture reader.
        const int maxBytes = 16 * 1024 * 1024;
        return new SnapshotReader(UnprotectForCurrentUser, maxBytes).ReadSelectedFileAsync(path,
            DateTimeOffset.Now, token);
    }

    internal Task<SelectedSnapshot> ReadSelectedFileAsync(string path, DateTimeOffset now, CancellationToken token)
    {
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            SelectedSnapshot Reject(SelectedSnapshotStatus status) => new(status, null, 0, 0, []);
            var shape = PathShape(path);
            if (shape is { } rejection) return Reject(rejection);
            try
            {
                string full = Path.GetFullPath(path);
                var root = Path.GetPathRoot(full)!;
                if (OperatingSystem.IsWindows() &&
                    new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                    return Reject(SelectedSnapshotStatus.NotLocal);
                // Do not read from known junctions, symlinks or offline placeholders.
                // This is not a sandbox for an untrusted, concurrently modified filesystem.
                for (string? candidate = full; candidate is not null && candidate != root;
                     candidate = Path.GetDirectoryName(candidate))
                {
                    token.ThrowIfCancellationRequested();
                    var attrs = File.GetAttributes(candidate);
                    if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        return Reject(SelectedSnapshotStatus.LinkedOrOffline);
                }
                if (File.GetAttributes(full).HasFlag(FileAttributes.Directory))
                    return Reject(SelectedSnapshotStatus.UnsupportedType);

                RestorePreview? projection = null;
                bool itemLimit = false;
                // A matching provenance stamp on an opened file does not grant trust.
                var summary = Read(full, null, now, token, (_, json) =>
                {
                    int slots = 0;
                    foreach (string field in new[] { "apps", "explorer", "browsers", "devWorkspaces", "remote" })
                    {
                        var value = SnapshotProjection.Get(json, field);
                        slots += value.ValueKind == JsonValueKind.Array ? value.GetArrayLength()
                            : value.ValueKind is JsonValueKind.String or JsonValueKind.Object ? 1 : 0;
                    }
                    itemLimit = slots > 10_000;
                    if (!itemLimit)
                        projection = RestorePreview.Project(json, new PreviewOptions(), true, token);
                }, indexContent: false);
                token.ThrowIfCancellationRequested();
                if (projection is null)
                {
                    if (itemLimit || summary.Issues.Contains(SnapshotIssue.SizeLimit))
                        return Reject(SelectedSnapshotStatus.TooLarge);
                    if (summary.Issues.Contains(SnapshotIssue.ReparsePoint))
                        return Reject(SelectedSnapshotStatus.LinkedOrOffline);
                    if (summary.Issues.Contains(SnapshotIssue.MissingFile))
                        return Reject(SelectedSnapshotStatus.Unavailable);
                    return Reject(summary.Status switch
                    {
                        SnapshotStatus.Locked => SelectedSnapshotStatus.Locked,
                        SnapshotStatus.Corrupt => SelectedSnapshotStatus.Damaged,
                        SnapshotStatus.Unsupported => SelectedSnapshotStatus.Unsupported,
                        _ => SelectedSnapshotStatus.Unavailable
                    });
                }

                var items = new SelectedSnapshotItem[projection.Targets.Count];
                for (int i = 0; i < items.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var target = projection.Targets[i];
                    var label = SafeLabel.IsDisplayText(target.Label) ? target.Label : "";
                    items[i] = new(target.Kind, target.SourceIndex, label, target.DocumentCount,
                        target.UnsavedWindows, target.FolderCount, target.ProfileCount, target.TabCount,
                        target.Placement is not null);
                }

                return new SelectedSnapshot(summary.Status == SnapshotStatus.Warning
                    ? SelectedSnapshotStatus.Warnings : SelectedSnapshotStatus.Ready, summary.CapturedAt,
                    summary.Issues.Count, projection.MonitorCount, Array.AsReadOnly(items));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                return Reject(SelectedSnapshotStatus.Unavailable);
            }
        }, token);
    }

    private static SelectedSnapshotStatus? PathShape(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return SelectedSnapshotStatus.NotLocal;
        if (OperatingSystem.IsWindows() &&
            (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
             path[2] != '\\' || path.AsSpan(2).Contains(':')))
            return SelectedSnapshotStatus.NotLocal; // UNC, device namespaces and alternate data streams.
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
            return SelectedSnapshotStatus.UnsupportedType;
        return null;
    }
}

public static class SafeLabel
{
    public static bool IsDisplayText(string value) =>
        value.Length is > 0 and <= 80 && !string.IsNullOrWhiteSpace(value) &&
        !value.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format) &&
        value.IndexOfAny(['\\', '/', ':', '@']) < 0;
}
