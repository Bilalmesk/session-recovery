using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SessionRecovery.Core;

/// <summary>
/// Reads a caller-selected snapshot directory only. Never discovers, creates,
/// adopts, updates or deletes a Session Recovery home or its installation ID.
/// </summary>
public sealed partial class SnapshotReader
{
    private readonly Func<ReadOnlyMemory<byte>, byte[]> unprotect;
    private readonly int maxBytes;

    // Bound both individual file reads and expansion. Oversized entries are
    // reported in the catalog, not silently dropped, modified or quarantined.
    public SnapshotReader() : this(UnprotectForCurrentUser, 64 * 1024 * 1024) { }

    internal SnapshotReader(Func<ReadOnlyMemory<byte>, byte[]> unprotect, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        this.maxBytes = maxBytes;
        this.unprotect = unprotect;
    }

    public Task<SnapshotCatalog> LoadAsync(string snapshotDirectory, Guid? installationId = null,
        DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotDirectory);
        var root = Path.GetFullPath(snapshotDirectory);
        var reference = now ?? DateTimeOffset.Now;

        // Enumeration, open, hashing, DPAPI and parsing must never run on the UI
        // dispatcher. Keep one file in flight and publish only a complete catalog.
        return Task.Run(() =>
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The snapshot directory must not be a link.");

            var rows = new List<SnapshotSummary>();
            var options = new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
            };
            foreach (var path in Directory.EnumerateFiles(root, "session-*.json*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows.Add(Read(path, installationId, reference, cancellationToken));
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new SnapshotCatalog(rows, installationId is { } id && id != Guid.Empty, cancellationToken);
        }, cancellationToken);
    }

    internal SnapshotSummary Read(string path, Guid? installationId, DateTimeOffset now, CancellationToken token,
        Action<SnapshotSummary, JsonElement>? project = null, bool indexContent = true)
    {
        var name = Path.GetFileName(path);
        var sha = "";
        SnapshotSummary Reject(SnapshotStatus status, SnapshotIssue issue) => new(name, sha, status, [issue]);

        byte[]? stored = null;
        byte[]? decrypted = null;
        MemoryStream? inflated = null;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return Reject(SnapshotStatus.Unreadable, SnapshotIssue.ReparsePoint);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.Read | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan))
            {
                var length = file.Length;
                if (length > maxBytes)
                    return Reject(SnapshotStatus.Unsupported, SnapshotIssue.SizeLimit);
                stored = new byte[(int)length];
                file.ReadExactly(stored);
                if (file.ReadByte() != -1)
                    return Reject(SnapshotStatus.Unreadable, SnapshotIssue.UnreadableFile);
            }
            token.ThrowIfCancellationRequested();
            // The fingerprint and decoded projection refer to the same file read.
            sha = Convert.ToHexStringLower(SHA256.HashData(stored));
            byte[] payload = stored;
            if (stored.AsSpan().StartsWith("SRDP1"u8))
            {
                if (stored.Length == 5)
                    return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidJson);
                try
                {
                    payload = decrypted = unprotect(stored.AsMemory(5));
                }
                catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
                {
                    return Reject(SnapshotStatus.Locked, SnapshotIssue.LockedAccount);
                }
            }
            token.ThrowIfCancellationRequested();
            ReadOnlyMemory<byte> json = payload;
            if (payload.Length >= 2 && payload[0] == 0x1F && payload[1] == 0x8B)
            {
                using var input = new MemoryStream(payload, writable: false);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                inflated = new MemoryStream();
                Span<byte> block = stackalloc byte[16 * 1024];
                try
                {
                    int n;
                    while ((n = gzip.Read(block)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        if (inflated.Length + n > maxBytes)
                            return Reject(SnapshotStatus.Unsupported, SnapshotIssue.SizeLimit);
                        inflated.Write(block[..n]);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(block);
                }
                // v1 writes a single member. Some runtimes accept a truncated trailer.
                if (payload.Length < 18 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(^4)) != inflated.Length)
                    return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidCompression);
                json = inflated.GetBuffer().AsMemory(0, (int)inflated.Length);
            }

            if (json.Span.StartsWith(System.Text.Encoding.UTF8.Preamble))
                json = json[3..];
            if (!System.Text.Unicode.Utf8.IsValid(json.Span))
                return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidJson);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var summary = SnapshotProjection.Build(name, sha, document.RootElement, installationId, now, token, indexContent);
            if (summary.IsReadable) project?.Invoke(summary, document.RootElement);
            return summary;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidJson);
        }
        catch (InvalidDataException)
        {
            return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidCompression);
        }
        catch (FileNotFoundException)
        {
            return Reject(SnapshotStatus.Corrupt, SnapshotIssue.MissingFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Reject(SnapshotStatus.Unreadable, SnapshotIssue.UnreadableFile);
        }
        finally
        {
            if (inflated != null)
            {
                CryptographicOperations.ZeroMemory(inflated.GetBuffer());
                inflated.Dispose();
            }
            if (decrypted != null) CryptographicOperations.ZeroMemory(decrypted);
            if (stored != null) CryptographicOperations.ZeroMemory(stored);
        }
    }

    private static byte[] UnprotectForCurrentUser(ReadOnlyMemory<byte> bytes)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        return ProtectedData.Unprotect(bytes.Span, DataProtectionScope.CurrentUser, "SessionRecovery.Snapshot.v1"u8);
    }
}
