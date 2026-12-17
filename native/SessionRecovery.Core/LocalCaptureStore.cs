using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

public enum LocalCaptureTargetKind { Application, Folder }
public sealed record LocalCaptureTarget(LocalCaptureTargetKind Kind, string Path)
{
    // Record diagnostics must not inadvertently print user paths.
    public override string ToString() => Kind.ToString();
}
public sealed record LocalCaptureSnapshot(Guid Id, DateTimeOffset CapturedAt,
    IReadOnlyList<LocalCaptureTarget> Targets, string SourceSha256);
public enum LocalCaptureStatus { Ready, Unavailable }
public sealed record LocalCaptureSummary(Guid Id, DateTimeOffset? CapturedAt, int Apps, int Folders,
    string? SourceSha256, LocalCaptureStatus Status);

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
public sealed class LocalCaptureStore
{
    private const string Scope = "SessionRecovery.Preview.LocalCapture.v1";
    internal const int MaxTargets = 128;
    private const int MaxCaptures = 256;
    private const int MaxStored = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };
    private readonly string root;
    private readonly Func<byte[], byte[]> seal;
    private readonly Func<byte[], byte[]?> open;
    private sealed record Record(string Scope, Guid Id, DateTimeOffset CapturedAt, LocalCaptureTarget[] Targets);

    /// <summary>Read and save only under the fixed current-user preview data location.</summary>
    public static LocalCaptureStore OpenPreviewProfile()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!LocalCapturePath.IsLocalSyntax(local, LocalCaptureTargetKind.Folder) ||
            new DriveInfo(local[..3]).DriveType != DriveType.Fixed)
            throw new IOException("The preview needs a fixed local data directory.");
        return OpenProtected(Path.Combine(local, "Bilalmesk", "Session Recovery Preview Data", "Local Captures"));
    }

    internal static LocalCaptureStore OpenProtected(string root) => new(root,
        clear => SnapshotEnvelopeV2.Seal(clear),
        frame => SnapshotEnvelopeV2.Open(frame, out var clear) == EnvelopeStatus.Opened ? clear : null);

    internal LocalCaptureStore(string root, Func<byte[], byte[]> seal, Func<byte[], byte[]?> open) =>
        (this.root, this.seal, this.open) = (Path.GetFullPath(root), seal, open);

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
                    read.Targets.Count(t => t.Kind == LocalCaptureTargetKind.Folder), read.SourceSha256, LocalCaptureStatus.Ready));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { rows.Add(new(id, null, 0, 0, null, LocalCaptureStatus.Unavailable)); }
        }
        return Array.AsReadOnly(rows.OrderByDescending(row => row.CapturedAt).ThenBy(row => row.Id).ToArray());
    }

    /// <summary>Read only one immutable capture, optionally bound to a previously displayed digest.</summary>
    public LocalCaptureSnapshot? Read(Guid id, string? expectedSourceSha256 = null)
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
            var record = JsonSerializer.Deserialize<Record>(clear, Json);
            if (record is null || record.Scope != Scope || record.Id != id || record.CapturedAt == default ||
                record.CapturedAt.Offset != TimeSpan.Zero || !TargetsValid(record.Targets))
                throw new IOException("This record is not a valid local capture for this preview.");
            return new(id, record.CapturedAt, Array.AsReadOnly(record.Targets), digest);
        }
        catch (JsonException) { throw new IOException("This protected capture has an unsupported format."); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    internal LocalCaptureSnapshot Save(IReadOnlyList<LocalCaptureTarget> targets, DateTimeOffset now,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (targets.Count is <= 0 or > MaxTargets) throw new ArgumentException("Select items from this capture.");
        var items = targets.ToArray();
        if (!TargetsValid(items) || now == default) throw new ArgumentException("Invalid local capture.");
        var record = new Record(Scope, Guid.NewGuid(), now.ToUniversalTime(), items);
        byte[] clear = JsonSerializer.SerializeToUtf8Bytes(record, Json);
        byte[] frame;
        try { frame = seal(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        if (frame.Length is <= 0 or > MaxStored) throw new IOException("The protected capture exceeds its size limit.");

        token.ThrowIfCancellationRequested();
        LocalCapturePath.CheckOrdinaryPath(root, allowMissing: true);
        Directory.CreateDirectory(root);
        LocalCapturePath.CheckOrdinaryPath(root, allowMissing: false);
        string gate = Path.Combine(root, ".capture.lock");
        LocalCapturePath.CheckOrdinaryPath(gate, allowMissing: true);
        using var lease = new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Names().Length >= MaxCaptures) throw new IOException("The preview's saved capture limit was reached.");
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
            return new(record.Id, record.CapturedAt, Array.AsReadOnly(items), Convert.ToHexStringLower(SHA256.HashData(frame)));
        }
        finally
        {
            if (ownStage)
                try { File.Delete(staged); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { /* A stranded part is still encrypted and never listed or opened. */ }
        }
    }

    private string[] Names()
    {
        var names = Directory.EnumerateFiles(root, "capture-*.srse")
            .Take(MaxCaptures + 1).Select(Path.GetFileName).OfType<string>().ToArray();
        if (names.Length > MaxCaptures) throw new IOException("The preview's saved capture limit was exceeded.");
        return names;
    }

    private static bool TargetsValid(LocalCaptureTarget[]? values)
    {
        if (values is not { Length: > 0 and <= MaxTargets }) return false;
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return values.All(t => t is not null && Enum.IsDefined(t.Kind) &&
            LocalCapturePath.IsLocalSyntax(t.Path, t.Kind) && unique.Add(t.Path));
    }
}
