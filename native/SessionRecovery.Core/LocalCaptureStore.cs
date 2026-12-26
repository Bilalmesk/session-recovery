using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

public enum LocalCaptureTargetKind { Application, Folder }
public sealed record LocalCaptureTarget(LocalCaptureTargetKind Kind, string Path)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AppContextData? Context { get; init; }
    // Record diagnostics must not inadvertently print user paths.
    public override string ToString() => Kind.ToString();
}
public sealed record LocalCaptureSnapshot(Guid Id, DateTimeOffset CapturedAt,
    IReadOnlyList<LocalCaptureTarget> Targets, string SourceSha256, bool Imported = false, DesktopEnvironment? EnvironmentInfo = null);
public enum LocalCaptureStatus { Ready, Unavailable }
public sealed record LocalCaptureSummary(Guid Id, DateTimeOffset? CapturedAt, int Apps, int Folders,
    string? SourceSha256, LocalCaptureStatus Status, bool Imported = false)
{
    public int Tabs { get; init; }
    public int Browsers { get; init; }
}

internal static class LocalCapturePath
{
    private static readonly char[] Forbidden = ['<', '>', '"', '|', '*', '?', '/'];
    // Lexical Win32 validation first, before doing any I/O. No ADS, UNC,
    // device namespaces, rooted relative paths, or dot/space-normalized names.
    internal static bool IsLocalSyntax(string? path, LocalCaptureTargetKind kind)
    {
        if (path is null || path.Length is < 3 or > 1024 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path.IndexOfAny(Forbidden) >= 0 ||
            path.AsSpan(2).Contains(':') || path.Any(char.IsControl)) return false;
        if (path.Length == 3) return kind == LocalCaptureTargetKind.Folder;
        foreach (string part in path[3..].Split('\\'))
        {
            if (part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ')) return false;
            string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3])) return false;
        }
        return kind == LocalCaptureTargetKind.Folder ||
            kind == LocalCaptureTargetKind.Application && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool VerifyLocalTarget(LocalCaptureTarget target)
    {
        if (!OperatingSystem.IsWindows() || !IsLocalSyntax(target.Path, target.Kind)) return false;
        try
        {
            if (new DriveInfo(target.Path[..3]).DriveType != DriveType.Fixed) return false;
            var attr = File.GetAttributes(target.Path);
            if (attr.HasFlag(FileAttributes.Directory) != (target.Kind == LocalCaptureTargetKind.Folder)) return false;
            if(target.Kind==LocalCaptureTargetKind.Application && RegisteredDesktopApp.Matches(target.Path))
                return string.Equals(RegisteredDesktopApp.Installed(),target.Path,StringComparison.OrdinalIgnoreCase);
            CheckOrdinaryPath(target.Path, allowMissing: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static void CheckOrdinaryPath(string path, bool allowMissing)
    {
        var parents = new Stack<string>();
        for (string? next = path; next is not null; next = System.IO.Path.GetDirectoryName(next))
            parents.Push(next);
        foreach (string next in parents)
        {
            try
            {
                var attr = File.GetAttributes(next);
                if ((attr & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0 ||
                    (!string.Equals(next, path, StringComparison.Ordinal) && !attr.HasFlag(FileAttributes.Directory)))
                    throw new IOException("The preview capture path is not an ordinary local location.");
            }
            catch (Exception ex) when (allowMissing && ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }
}

/// <summary>
/// Add-only protected storage for this preview's captures. Never scans, writes
/// or imports into PowerShell's data home, and never executes a capture.
/// </summary>
public sealed partial class LocalCaptureStore
{
    private const string PreviewManualScope = "SessionRecovery.Preview.LocalCapture.v1";
    private const string DesktopTestManualScope = "SessionRecovery.DesktopTest.LocalCapture.v1";
    private const string DesktopPeriodicScope = "SessionRecovery.DesktopTest.LocalCapture.Periodic.v1";
    private const string PreviewAutomaticScope = "SessionRecovery.Preview.LocalCapture.Automatic.v1";
    private static readonly TimeSpan MaximumEvidenceAge = TimeSpan.FromHours(24);
    internal const int MaxTargets = 128;
    private const int DesktopLimit = 1024;
    private int MaxCaptures=>IsDesktopTest?DesktopLimit:256;
    private const int ManualCaptureReserve = 16;
    private const int MaxStored = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };
    private readonly string root;
    private readonly string manualScope;
    private readonly string? automaticScope;
    private readonly Func<byte[], byte[]> seal;
    private readonly Func<byte[], byte[]?> open;
    private sealed record Record(string Scope, Guid Id, DateTimeOffset CapturedAt, LocalCaptureTarget[] Targets,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Imported = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DesktopEnvironment? EnvironmentInfo = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[][]? Previews=null);
    private enum WriterIntent { Manual, Automatic, DesktopPeriodic }

    internal readonly record struct AutomaticCaptureProof(Guid CaptureId, string SourceSha256);
    internal enum AutomaticEvidenceStatus { Unavailable, DifferentTargets, ExactTargets }

    /// <summary>Read and save only under the fixed current-user preview data location.</summary>
    public static LocalCaptureStore OpenPreviewProfile() => OpenProfile(CaptureDataProfile.Preview);

    /// <summary>Open the selected built-in capture namespace. No profile is migrated or adopted.</summary>
    public static LocalCaptureStore OpenProfile(CaptureDataProfile profile) =>
        OpenProtected(CaptureProfilePaths.ForCurrentWindowsUser(profile).Captures, profile);

    internal static LocalCaptureStore OpenProtected(string root, CaptureDataProfile profile = CaptureDataProfile.Preview) => new(root,
        clear => SnapshotEnvelopeV2.Seal(clear),
        frame => SnapshotEnvelopeV2.Open(frame, out var clear) == EnvelopeStatus.Opened ? clear : null,
        profile);

    internal LocalCaptureStore(string root, Func<byte[], byte[]> seal, Func<byte[], byte[]?> open,
        CaptureDataProfile profile = CaptureDataProfile.Preview)
    {
        (manualScope, automaticScope) = profile switch
        {
            CaptureDataProfile.Preview => (PreviewManualScope, PreviewAutomaticScope),
            CaptureDataProfile.DesktopTest => (DesktopTestManualScope, (string?)null),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
        (this.root, this.seal, this.open) = (Path.GetFullPath(root), seal, open);
    }

    /// <summary>
    /// An outer writer gate for this verified local preview store. Creating the adapter does not acquire it.
    /// </summary>
    public ICheckpointWriteLease CreateCheckpointWriteLease() => new FileCheckpointWriteLease(root);

    private static string Name(Guid id) => $"capture-{id:N}.srse";

    /// <summary>Lists bounded, path-free summaries; damaged records are not hidden or erased.</summary>
    public IReadOnlyList<LocalCaptureSummary> List(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        LocalCapturePath.CheckOrdinaryPath(root, allowMissing: true);
        if (!Directory.Exists(root)) return [];
        var rows = new List<LocalCaptureSummary>();
        foreach (string name in Names())
        {
            token.ThrowIfCancellationRequested();
            if (name.Length != 45 || !Guid.TryParseExact(name.AsSpan(8, 32), "N", out Guid id) || id == Guid.Empty || name != Name(id))
                continue; // never follow an unexpected file name or try to adopt it
            try
            {
                var read = Read(id);
                if (read is null) continue;
                rows.Add(new(id, read.CapturedAt, read.Targets.Count(t => t.Kind == LocalCaptureTargetKind.Application),
                    read.Targets.Count(t => t.Kind == LocalCaptureTargetKind.Folder), read.SourceSha256, LocalCaptureStatus.Ready, read.Imported)
                {
                    Tabs=read.Targets.Sum(t=>t.Context is {Browser:>0} browser?browser.Lines.Length:0),
                    Browsers=read.Targets.Count(t=>t.Context is {Browser:>0})
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { rows.Add(new(id, null, 0, 0, null, LocalCaptureStatus.Unavailable)); }
        }
        return Array.AsReadOnly(rows.OrderByDescending(row => row.CapturedAt).ThenBy(row => row.Id).ToArray());
    }

    /// <summary>Read only one immutable capture, optionally bound to a previously displayed digest.</summary>
    public LocalCaptureSnapshot? Read(Guid id, string? expectedSourceSha256 = null) =>
        ReadRecord(id, expectedSourceSha256)?.Snapshot;

    public byte[][] ReadWindowPreviews(Guid id,string digest)
    {
        byte[][] images=[];
        if(IsDesktopTest) _=ReadRecord(id,digest,items=>images=items);
        return images;
    }

    private (WriterIntent Intent, LocalCaptureSnapshot Snapshot, int FrameLength)? ReadRecord(Guid id, string? expectedSourceSha256,Action<byte[][]>? preview=null)
    {
        if (id == Guid.Empty) throw new ArgumentException("An exact saved capture is required.");
        string path = Path.Combine(root, Name(id));
        LocalCapturePath.CheckOrdinaryPath(path, allowMissing: true);
        byte[] frame;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxStored) throw new IOException("Invalid protected capture size.");
            frame = new byte[(int)stream.Length];
            stream.ReadExactly(frame);
            if (stream.ReadByte() != -1) throw new IOException("The protected capture changed while it was read.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        string digest = Convert.ToHexStringLower(SHA256.HashData(frame));
        if (expectedSourceSha256 is not null && !string.Equals(expectedSourceSha256, digest, StringComparison.Ordinal))
            throw new IOException("The saved capture changed. Review it again.");
        byte[] clear = open(frame) ?? throw new IOException("This Windows account could not open the protected capture.");
        try
        {
            var bytes=IsDesktopTest?Unpack(clear):clear;
            Record? record;
            try { record=JsonSerializer.Deserialize<Record>(bytes,Json); }
            finally { if(!ReferenceEquals(bytes,clear)) CryptographicOperations.ZeroMemory(bytes); }
            if (record is null || (record.Scope != manualScope && !(manualScope == DesktopTestManualScope && record.Scope == DesktopPeriodicScope) && (automaticScope is null || record.Scope != automaticScope)) ||
                record.Id != id ||
                record.CapturedAt == default || record.CapturedAt.Offset != TimeSpan.Zero || record.EnvironmentInfo?.Valid()==false || !TargetsValid(record.Targets))
                throw new IOException("This record is not a valid local capture for this data profile.");
            if(record.Previews is { } images)
            {
                if(!IsDesktopTest || record.Imported || images.Length>3 || images.Any(item=>item?.Length!=WindowThumbnail.Bytes)) throw new IOException();
                preview?.Invoke(images);
            }
            return (record.Scope == DesktopPeriodicScope ? WriterIntent.DesktopPeriodic :
                record.Scope == automaticScope ? WriterIntent.Automatic : WriterIntent.Manual,
                new(id, record.CapturedAt, Array.AsReadOnly(record.Targets), digest, record.Imported, record.EnvironmentInfo), frame.Length);
        }
        catch (JsonException) { throw new IOException("This protected capture has an unsupported format."); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    /// <summary>
    /// Verify one caller-nominated, protected automatic record, not a history
    /// search. ExactTargets reports stored selection equality only; it is not
    /// a grant, proof of the latest publication, or permission to skip a save.
    /// </summary>
    internal AutomaticEvidenceStatus VerifyExactAutomaticEvidence(AutomaticCaptureProof proof,
        IReadOnlyList<LocalCaptureTarget>? reviewedTargets, DateTimeOffset now, TimeSpan maximumAge)
    {
        if (automaticScope is null || proof.CaptureId == Guid.Empty || proof.SourceSha256 is not { Length: 64 } ||
            !proof.SourceSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
            now == default || maximumAge <= TimeSpan.Zero || maximumAge > MaximumEvidenceAge ||
            reviewedTargets is not { Count: > 0 and <= MaxTargets })
            return AutomaticEvidenceStatus.Unavailable;

        var reviewed = reviewedTargets.Take(MaxTargets + 1).ToArray();
        if (reviewed.Length != reviewedTargets.Count || !TargetsValid(reviewed))
            return AutomaticEvidenceStatus.Unavailable;

        try
        {
            if (ReadRecord(proof.CaptureId, proof.SourceSha256) is not { Intent: WriterIntent.Automatic, Snapshot: var prior } ||
                prior.CapturedAt > now || now - prior.CapturedAt > maximumAge)
                return AutomaticEvidenceStatus.Unavailable;
            // Do not normalize spelling or make a claim about the live paths;
            // only the order of the same exact kind/path records is irrelevant.
            return new HashSet<LocalCaptureTarget>(reviewed).SetEquals(prior.Targets)
                ? AutomaticEvidenceStatus.ExactTargets : AutomaticEvidenceStatus.DifferentTargets;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { return AutomaticEvidenceStatus.Unavailable; }
    }

    internal abstract record AutomaticSaveResult
    {
        private AutomaticSaveResult() { }
        internal sealed record Published(LocalCaptureSnapshot Snapshot) : AutomaticSaveResult;
        internal sealed record CapacityReached : AutomaticSaveResult;
    }

    internal LocalCaptureSnapshot Save(IReadOnlyList<LocalCaptureTarget> targets, DateTimeOffset now,
        CancellationToken token = default, bool omitDesktopIds = false) =>
        SaveCore(targets, now, WriterIntent.Manual, token, omitDesktopIds: omitDesktopIds) ??
        throw new IOException("The preview's saved capture limit was reached.");

    // Only the capacity decision returns CapacityReached. In particular a busy
    // or inaccessible lock has not proved capacity and must remain a failure
    // distinct from capacity. The service/coordinator owns the separate outer lease.
    internal AutomaticSaveResult SaveAutomatic(IReadOnlyList<LocalCaptureTarget> targets, DateTimeOffset now,
        CancellationToken token = default) =>
        SaveCore(targets, now, WriterIntent.Automatic, token) is { } published
            ? new AutomaticSaveResult.Published(published)
            : new AutomaticSaveResult.CapacityReached();

    internal bool IsDesktopTest => manualScope == DesktopTestManualScope;

    internal CheckpointResult SaveDesktopCheckpoint(IReadOnlyList<LocalCaptureTarget> visible, DateTimeOffset now,
        CancellationToken token)
    {
        if (!IsDesktopTest) return CheckpointResult.Blocked;
        var record = SaveCore(visible, now, WriterIntent.DesktopPeriodic, token);
        if (record is null) return CheckpointResult.CapacityReached;
        return Read(record.Id, record.SourceSha256) is not null ? CheckpointResult.Saved : CheckpointResult.Unknown;
    }

    private LocalCaptureSnapshot? SaveCore(IReadOnlyList<LocalCaptureTarget> targets, DateTimeOffset now,
        WriterIntent intent, CancellationToken token, bool imported = false, DesktopEnvironment? original = null,
        bool omitDesktopIds = false)
    {
        token.ThrowIfCancellationRequested();
        if (targets.Count is <= 0 or > MaxTargets) throw new ArgumentException("Select items from this capture.");
        var items = targets.ToArray();
        if (!TargetsValid(items) || now == default) throw new ArgumentException("Invalid local capture.");
        var scope = intent == WriterIntent.Manual ? manualScope :
            intent == WriterIntent.DesktopPeriodic && IsDesktopTest ? DesktopPeriodicScope : automaticScope ??
            throw new NotSupportedException("Automatic capture is not available in this data profile.");
        var previews = IsDesktopTest && intent == WriterIntent.Manual && !imported ? WindowThumbnail.Selected(items) : null;
        // Never modify the reviewed draft or an earlier snapshot. Thumbnail sources are keyed
        // to its original target objects; only the copy about to be persisted loses a revoked ID.
        if (omitDesktopIds)
            for (int i = 0; i < items.Length; i++)
                if (items[i].Context is { Position: { Desktop: not null } box } context)
                    items[i] = items[i] with { Context = context with { Position = box with { Desktop = null } } };
        var record = new Record(scope, Guid.NewGuid(), now.ToUniversalTime(), items, imported,
            imported ? original : IsDesktopTest ? DesktopEnvironment.Current() : null, previews);
        byte[] clear = JsonSerializer.SerializeToUtf8Bytes(record, Json);
        byte[] frame;
        try { frame = SealRecord(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        if (frame.Length is <= 0 or > MaxStored) throw new IOException("The protected capture exceeds its size limit.");

        token.ThrowIfCancellationRequested();
        LocalCapturePath.CheckOrdinaryPath(root, allowMissing: true);
        Directory.CreateDirectory(root);
        LocalCapturePath.CheckOrdinaryPath(root, allowMissing: false);
        string gate = Path.Combine(root, ".capture.lock");
        LocalCapturePath.CheckOrdinaryPath(gate, allowMissing: true);
        using var lease = new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        token.ThrowIfCancellationRequested();
        // Count under the same writer lock as publication. No record is
        // reclaimed and even unavailable/foreign capture-shaped files count.
        int automaticLimit = MaxCaptures - ManualCaptureReserve;
        bool full = intent != WriterIntent.Manual
            ? CaptureFiles().Take(automaticLimit).Count() == automaticLimit
            : Names().Length >= MaxCaptures;
        if (full) return null;
        string staged = Path.Combine(root, $".capture-{record.Id:N}.part");
        string final = Path.Combine(root, Name(record.Id));
        bool ownStage = false;
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownStage = true;
                stream.Write(frame);
                stream.Flush(flushToDisk: true);
            }

            token.ThrowIfCancellationRequested();
            LocalCapturePath.CheckOrdinaryPath(staged, allowMissing: false);
            // Same-directory, non-overwriting publication. After this point a
            // successful save is reported even if cancellation arrived late.
            File.Move(staged, final, overwrite: false);
            ownStage = false;
            if(IsDesktopTest && !imported && OperatingSystem.IsWindows())
                BackupProtected(record.Id,frame);
            return new(record.Id, record.CapturedAt, Array.AsReadOnly(items), Convert.ToHexStringLower(SHA256.HashData(frame)), imported,record.EnvironmentInfo);
        }
        finally
        {
            if (ownStage)
                try { File.Delete(staged); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { /* A stranded part is still encrypted and never listed or opened. */ }
        }
    }

    private IEnumerable<string> CaptureFiles() => Directory.EnumerateFiles(root, "capture-*.srse");

    private string[] Names()
    {
        var names = CaptureFiles()
            .Take(MaxCaptures + 1).Select(Path.GetFileName).OfType<string>().ToArray();
        if (names.Length > MaxCaptures) throw new IOException("The preview's saved capture limit was exceeded.");
        return names;
    }

    private static bool TargetsValid(LocalCaptureTarget[]? values)
    {
        if (values is not { Length: > 0 and <= MaxTargets }) return false;
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return values.All(t => t is not null && Enum.IsDefined(t.Kind) &&
            LocalCapturePath.IsLocalSyntax(t.Path, t.Kind) && unique.Add(t.Path) &&
            (t.Context is null || (t.Kind == LocalCaptureTargetKind.Application && t.Context.Valid(t.Path))));
    }
}
