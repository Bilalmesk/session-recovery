using System.Security.Cryptography;
using System.Text.Json;
using static SessionRecovery.Core.BrowserTabCaptureFormat;

namespace SessionRecovery.Core;

internal enum BrowserCapturePublicationStatus { Published, InvalidInput, Unavailable, NotPublished, Collision, Unconfirmed }

internal readonly record struct BrowserCapturePublicationResult(BrowserCapturePublicationStatus Status,
    BrowserCapturePublicationReceipt? Receipt = null);

/// <summary>One process-local publication identity, not a durable index entry, import, or authorization.</summary>
internal sealed class BrowserCapturePublicationReceipt(BrowserTabSource source)
{
    internal BrowserTabSource Source { get; } = source;
}

/// <summary>Single-attempt, dormant publisher for canonical rows supplied explicitly to an owned store.</summary>
internal sealed class BrowserCapturePublisher : IDisposable
{
    private sealed record CaptureRecord(string Scope, Guid CaptureId, Guid SourceScopeId, DateTimeOffset CapturedAt,
        ProtectedBrowserTab?[] Tabs);

    private readonly object gate = new();
    private readonly string root;
    private readonly Func<byte[], byte[]> seal;
    private readonly Func<ReadOnlyMemory<byte>, byte[]?>? fixtureOpen;
    private readonly Func<Guid> captureId;
    private readonly Guid scope = Guid.NewGuid();
    private BrowserCapturePublicationReceipt? issued;
    private bool attempted, closed;

    private BrowserCapturePublisher(string ownedRoot, Func<byte[], byte[]> seal,
        Func<ReadOnlyMemory<byte>, byte[]?>? fixtureOpen, Func<Guid> captureId) =>
        (root, this.seal, this.fixtureOpen, this.captureId) =
        (Path.GetFullPath(ownedRoot), seal, fixtureOpen, captureId);

    // No host invokes this. The owner must provision the separate directory
    // first; the writer never creates/adopts a profile or searches for captures.
    internal static BrowserCapturePublisher OpenExistingPreviewProfile()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!LocalCapturePath.IsLocalSyntax(local, LocalCaptureTargetKind.Folder) ||
            new DriveInfo(local[..3]).DriveType != DriveType.Fixed)
            throw new IOException("The preview needs a fixed local browser capture directory.");
        string owned = Path.Combine(local, "Bilalmesk", "Session Recovery Preview Data", "Browser Captures");
        RequireOrdinaryDirectory(owned);
        return new(owned, bytes => SnapshotEnvelopeV2.Seal(bytes), null, Guid.NewGuid);
    }

    internal static BrowserCapturePublisher ForContracts(string freshScratch, Func<byte[], byte[]> sealOwnedFixture,
        Func<ReadOnlyMemory<byte>, byte[]?> openOwnedFixture, Func<Guid>? captureId = null) =>
        new(freshScratch, sealOwnedFixture, openOwnedFixture, captureId ?? Guid.NewGuid);

    internal BrowserCapturePublicationResult Publish(ReadOnlySpan<byte> supplied,
        DateTimeOffset capturedAtUtc, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (capturedAtUtc == default || capturedAtUtc.Offset != TimeSpan.Zero || supplied.Length is <= 0 or > MaxBytes)
            return new(BrowserCapturePublicationStatus.InvalidInput);
        ProtectedBrowserTab?[]? tabs;
        byte[] admittedBytes = supplied.ToArray();
        try { tabs = JsonSerializer.Deserialize<ProtectedBrowserTab?[]>(admittedBytes, Json); }
        catch (JsonException) { return new(BrowserCapturePublicationStatus.InvalidInput); }
        finally { CryptographicOperations.ZeroMemory(admittedBytes); }
        if (tabs is null || ProjectRetained(tabs, token) is not { } reviewed)
            return new(BrowserCapturePublicationStatus.InvalidInput);

        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (closed || attempted) return new(BrowserCapturePublicationStatus.Unavailable);
            attempted = true;
        }

        bool mayHavePublished = false;
        try
        {
            Guid id = captureId();
            if (id == Guid.Empty) return new(BrowserCapturePublicationStatus.Unavailable);
            var record = new CaptureRecord(ProtectedPurpose, id, scope, capturedAtUtc, tabs);
            byte[] clear = JsonSerializer.SerializeToUtf8Bytes(record, Json);
            byte[] frame;
            try
            {
                if (clear.Length > MaxBytes) return new(BrowserCapturePublicationStatus.InvalidInput);
                frame = seal(clear);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
            token.ThrowIfCancellationRequested();

            if (frame is not { Length: > 0 and <= MaxBytes } ||
                SnapshotEnvelopeV2.Inspect(frame, out _) != EnvelopeStatus.ProtectedPayload)
                return new(BrowserCapturePublicationStatus.NotPublished);
            var source = new BrowserTabSource(id, scope, capturedAtUtc,
                Convert.ToHexStringLower(SHA256.HashData(frame)));
            string stage = Path.Combine(root, $".browser-stage-{Guid.NewGuid():N}.part");
            string destination = Path.Combine(root, Name(id));
            RequireOrdinaryDirectory(root);
            token.ThrowIfCancellationRequested();
            LocalCapturePath.CheckOrdinaryPath(stage, allowMissing: true);
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(frame);
                file.Flush(flushToDisk: true);
            }

            lock (gate)
            {
                if (closed) return new(BrowserCapturePublicationStatus.Unavailable);
                token.ThrowIfCancellationRequested();
                LocalCapturePath.CheckOrdinaryPath(stage, allowMissing: false);
                LocalCapturePath.CheckOrdinaryPath(destination, allowMissing: true);
                mayHavePublished = true;
                var status = BrowserCaptureNoReplace.Move(stage, destination);
                if (status != BrowserCaptureNoReplace.Result.Published)
                    return new(status switch
                    {
                        BrowserCaptureNoReplace.Result.Collision => BrowserCapturePublicationStatus.Collision,
                        BrowserCaptureNoReplace.Result.Unsupported => BrowserCapturePublicationStatus.NotPublished,
                        _ => BrowserCapturePublicationStatus.Unconfirmed
                    });
            }

            // Commit cannot be undone by cancellation. A never-adopted encrypted
            // file may remain after a failed readback; never delete or retry it.
            var persisted = ReadExactFrame(source.CaptureId, CancellationToken.None);
            var verified = Reader((wanted, _) => wanted == source ? persisted : null).Preview(source);
            if (verified.Preview?.Choices is not { } actual || actual.Count != reviewed.Length ||
                !actual.Zip(reviewed).All(pair => SameChoice(pair.First, pair.Second)))
                return new(BrowserCapturePublicationStatus.Unconfirmed);
            lock (gate)
            {
                if (closed) return new(BrowserCapturePublicationStatus.Unconfirmed);
                issued = new BrowserCapturePublicationReceipt(source);
                return new(BrowserCapturePublicationStatus.Published, issued);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !mayHavePublished) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or
            PlatformNotSupportedException or InvalidOperationException or OperationCanceledException)
        {
            return new(mayHavePublished ? BrowserCapturePublicationStatus.Unconfirmed :
                BrowserCapturePublicationStatus.NotPublished);
        }
    }

    internal BrowserTabReviewReader? OpenReview(BrowserCapturePublicationReceipt? receipt)
    {
        if (receipt is null || !Owns(receipt)) return null;
        return Reader((wanted, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (wanted != receipt.Source || !Owns(receipt)) return null;
            var stored = ReadExactFrame(wanted.CaptureId, token);
            return Owns(receipt) ? stored : null;
        }, wanted => wanted == receipt.Source && Owns(receipt));
    }

    private BrowserTabReviewReader Reader(Func<BrowserTabSource, CancellationToken, ReadOnlyMemory<byte>?> read,
        Func<BrowserTabSource, bool>? ownsAtHandoff = null) => fixtureOpen is null
        ? new BrowserTabReviewReader(read, ownsAtHandoff)
        : BrowserTabReviewReader.ForContracts(read, fixtureOpen, ownsAtHandoff);

    private bool Owns(BrowserCapturePublicationReceipt receipt)
    {
        lock (gate) return !closed && ReferenceEquals(issued, receipt);
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            issued = null;
        }
    }

    private static string Name(Guid id) => $"browser-capture-{id:N}.srse";

    private static void RequireOrdinaryDirectory(string path)
    {
        LocalCapturePath.CheckOrdinaryPath(path, allowMissing: false);
        if (!Directory.Exists(path)) throw new IOException("A provisioned ordinary browser capture directory is required.");
    }

    private ReadOnlyMemory<byte>? ReadExactFrame(Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(root, Name(id));
        try
        {
            LocalCapturePath.CheckOrdinaryPath(path, allowMissing: false);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = file.Length;
            if (length is <= 0 or > MaxBytes) return null;
            byte[] bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) return null;
            token.ThrowIfCancellationRequested();
            return bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
