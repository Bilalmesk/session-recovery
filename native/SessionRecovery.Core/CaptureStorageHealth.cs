namespace SessionRecovery.Core;

public enum StorageFindingKind { UnreadableCapture, StrandedPart, UnknownFile }

/// <summary>One local finding. The name is a file name, never a full path and never a captured target.</summary>
public sealed record StorageFinding(StorageFindingKind Kind, string Name, long Bytes);

public sealed record StorageHealthReport(int Captures, int Unreadable, int StrandedParts, int UnknownFiles,
    long Bytes, long Reclaimable, IReadOnlyList<StorageFinding> Findings)
{
    public bool NeedsRepair => Unreadable + StrandedParts > 0;
    /// <summary>Counts only; nothing here names a user folder.</summary>
    public string Summary => Captures == 0
        ? "No saved captures in this profile yet."
        : $"{Captures} capture(s), {Bytes} bytes: {Unreadable} unreadable, {StrandedParts} interrupted write(s), {Reclaimable} bytes reclaimable.";
}

public sealed record StorageRepairResult(int Quarantined, int Removed, long BytesReclaimed, IReadOnlyList<string> Failures)
{
    public bool ChangedAnything => Quarantined + Removed > 0;
    public string Summary => Failures.Count == 0
        ? $"{Quarantined} unreadable capture(s) moved to quarantine, {Removed} interrupted write(s) removed, {BytesReclaimed} bytes reclaimed."
        : $"{Quarantined} quarantined, {Removed} removed, {Failures.Count} item(s) could not be changed and were left alone.";
}

/// <summary>
/// Local, read-only storage audit and an explicit repair. Nothing is deleted without being unreadable:
/// an unreadable capture is moved into a quarantine folder so it can still be inspected, and only
/// interrupted staging files are removed.
/// </summary>
public static class CaptureStorageHealth
{
    internal const string QuarantineFolder = "quarantine";
    private const string CapturePrefix = "capture-";
    private const string CaptureSuffix = ".srse";

    public static StorageHealthReport Audit(string root, Func<Guid, bool> readable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(readable);
        if (!Directory.Exists(root)) return new(0, 0, 0, 0, 0, 0, []);
        LocalCapturePath.CheckOrdinaryPath(root, allowMissing: true);

        var findings = new List<StorageFinding>();
        int captures = 0, unreadable = 0, parts = 0, unknown = 0;
        long bytes = 0, reclaimable = 0;
        foreach (var path in Directory.EnumerateFiles(root).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(8192))
        {
            var name = Path.GetFileName(path);
            long size;
            try { size = new FileInfo(path).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            bytes += size;

            if (TryCaptureId(name, out var id))
            {
                captures++;
                bool ok;
                try { ok = readable(id); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or System.Security.Cryptography.CryptographicException) { ok = false; }
                if (ok) continue;
                unreadable++;
                reclaimable += size;
                findings.Add(new(StorageFindingKind.UnreadableCapture, name, size));
            }
            else if (name.StartsWith('.' ) && name.StartsWith(".capture-", StringComparison.Ordinal) && name.EndsWith(".part", StringComparison.Ordinal))
            {
                parts++;
                reclaimable += size;
                findings.Add(new(StorageFindingKind.StrandedPart, name, size));
            }
            else if (!name.StartsWith(".capture.lock", StringComparison.Ordinal))
            {
                unknown++;
                findings.Add(new(StorageFindingKind.UnknownFile, name, size));
            }
        }
        return new(captures, unreadable, parts, unknown, bytes, reclaimable, Array.AsReadOnly(findings.ToArray()));
    }

    /// <summary>
    /// Moves unreadable captures into <c>quarantine</c> and removes interrupted staging files.
    /// Unknown files are reported by the audit and never touched here.
    /// </summary>
    public static StorageRepairResult Repair(string root, Func<Guid, bool> readable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(readable);
        var audit = Audit(root, readable);
        if (!audit.NeedsRepair) return new(0, 0, 0, []);

        int quarantined = 0, removed = 0;
        long reclaimed = 0;
        var failures = new List<string>();
        string? quarantine = null;
        foreach (var finding in audit.Findings)
        {
            var path = Path.Combine(root, finding.Name);
            try
            {
                if (finding.Kind == StorageFindingKind.StrandedPart)
                {
                    File.Delete(path);
                    removed++;
                    reclaimed += finding.Bytes;
                }
                else if (finding.Kind == StorageFindingKind.UnreadableCapture)
                {
                    quarantine ??= Path.Combine(root, QuarantineFolder);
                    Directory.CreateDirectory(quarantine);
                    var target = Path.Combine(quarantine, finding.Name);
                    if (File.Exists(target))
                        target = Path.Combine(quarantine, $"{Path.GetFileNameWithoutExtension(finding.Name)}-{DateTime.UtcNow:yyyyMMddHHmmssfff}{CaptureSuffix}");
                    File.Move(path, target, overwrite: false);
                    quarantined++;
                    reclaimed += finding.Bytes;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { failures.Add(finding.Name); }
        }
        return new(quarantined, removed, reclaimed, Array.AsReadOnly(failures.ToArray()));
    }

    internal static bool TryCaptureId(string name, out Guid id)
    {
        id = Guid.Empty;
        return name.Length == 45 && name.StartsWith(CapturePrefix, StringComparison.Ordinal) &&
            name.EndsWith(CaptureSuffix, StringComparison.Ordinal) &&
            Guid.TryParseExact(name.AsSpan(8, 32), "N", out id) && id != Guid.Empty;
    }
}
