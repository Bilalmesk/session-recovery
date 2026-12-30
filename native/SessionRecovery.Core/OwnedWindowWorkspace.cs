using System.Security.Cryptography;
using System.Text.Json;

namespace SessionRecovery.Core;

public readonly record struct OwnedWindowRect(int X, int Y, int Width, int Height)
{
    internal bool Valid => X is >= -100_000 and <= 100_000 && Y is >= -100_000 and <= 100_000 &&
        Width is > 0 and <= 16_384 && Height is > 0 and <= 16_384;

    internal bool Fits(OwnedWindowRect area) => Valid && area.Valid && X >= area.X && Y >= area.Y &&
        (long)X + Width <= (long)area.X + area.Width && (long)Y + Height <= (long)area.Y + area.Height;
}

public readonly record struct OwnedWindowFrame(OwnedWindowRect Bounds, OwnedWindowRect WorkArea, ulong Display, uint Dpi)
{
    public bool Valid => Dpi is >= 48 and <= 768 && 96L * Bounds.Width >= 480L * Dpi &&
        96L * Bounds.Height >= 320L * Dpi && Bounds.Fits(WorkArea);

    public bool SameDisplayAs(OwnedWindowFrame other) => Display == other.Display && Dpi == other.Dpi &&
        WorkArea == other.WorkArea;

    public bool Matches(OwnedWindowFrame other) => Valid && other.Valid && SameDisplayAs(other) &&
        Math.Abs(Bounds.X - other.Bounds.X) <= 2 && Math.Abs(Bounds.Y - other.Bounds.Y) <= 2 &&
        Math.Abs(Bounds.Width - other.Bounds.Width) <= 2 && Math.Abs(Bounds.Height - other.Bounds.Height) <= 2;
}

public sealed record OwnedLayoutCapture(Guid Id, DateTimeOffset CapturedAt, OwnedWindowFrame Window, string Binding);
public enum OwnedMoveOutcome { Unknown, Requested, Verified, NotStarted }
public sealed record OwnedLayoutReceipt(Guid Id, DateTimeOffset StartedAt, OwnedMoveOutcome Outcome,
    OwnedWindowFrame? PreviousForUndo, OwnedWindowFrame Target);
public sealed record OwnedLayoutState(OwnedLayoutCapture? Saved, OwnedLayoutReceipt? LastReceipt);
public enum OwnedMoveStartStatus { Ready, Changed, DifferentDisplay, AlreadyPlaced }

public sealed record OwnedMoveStart(OwnedMoveStartStatus Status, OwnedWindowMove? Move = null);

/// <summary>
/// Profile-local metadata for this Preview's own window only. No user paths,
/// commands, imported payloads, other windows, schedulers or OS launch adapter.
/// Storage calls are synchronous so the UI can run them away from its dispatcher.
/// </summary>
public sealed class OwnedWindowWorkspace
{
    private const string Scope = "SessionRecovery.Preview.OwnWindow.v1";
    private const string IdentityFile = "identity.srse";
    private const string CaptureFile = "saved-layout.srse";
    private const int MaxFrame = 64 * 1024;
    private const int MaxReceipts = 256;
    private readonly string root;
    private readonly Func<byte[], byte[]> seal;
    private readonly Func<byte[], byte[]?> unseal;
    internal sealed record Identity(string Scope, Guid Id);
    internal sealed record Capture(string Scope, Guid Owner, Guid Id, DateTimeOffset CapturedAt, OwnedWindowFrame Window);
    internal sealed record MoveRecord(string Scope, Guid Owner, Guid Id, Guid Source, string SourceDigest,
        DateTimeOffset StartedAt, OwnedWindowFrame Previous, OwnedWindowFrame Target, OwnedMoveOutcome Outcome);

    /// <summary>Fixed side-by-side Preview Data path. This does not create it.</summary>
    public static OwnedWindowWorkspace OpenPreviewProfile()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(local) || local.Length < 4 || local[1] != ':' ||
            new DriveInfo(Path.GetPathRoot(local)!).DriveType != DriveType.Fixed)
            throw new IOException("A local fixed preview data directory is required.");
        return OpenProtected(Path.Combine(local, "Bilalmesk", "Session Recovery Preview Data", "Own Window Layout"));
    }

    internal static OwnedWindowWorkspace OpenProtected(string root)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return new OwnedWindowWorkspace(root, clear => SnapshotEnvelopeV2.Seal(clear),
            envelope => SnapshotEnvelopeV2.Open(envelope, out var clear) == EnvelopeStatus.Opened ? clear : null);
    }

    internal OwnedWindowWorkspace(string root, Func<byte[], byte[]> seal, Func<byte[], byte[]?> unseal)
    {
        this.root = Path.GetFullPath(root);
        this.seal = seal;
        this.unseal = unseal;
    }

    public OwnedLayoutState ReadState()
    {
        CheckParents();
        if (!Directory.Exists(root)) return new(null, null);
        var owner = ReadIdentity();
        if (owner is null)
        {
            if (Exists(CaptureFile) || ReceiptNames().Length != 0)
                throw new IOException("The preview layout identity is unavailable. Nothing was reset.");
            return new(null, null);
        }

        var saved = ReadCapture(owner)?.View;
        var latest = ReadLatestReceipt(owner);
        return new(saved, latest);
    }

    public OwnedLayoutCapture SaveOwnedLayout(OwnedWindowFrame observed, OwnedLayoutCapture? expected = null)
    {
        if (!observed.Valid) throw new ArgumentException("The owned window must fit the current display work area.");
        CheckParents();
        if (expected is not null && !Directory.Exists(root))
            throw new IOException("The reviewed preview layout no longer exists.");
        using var writer = OpenWriter(create: true);
        var owner = ReadIdentity();
        if (owner is null)
        {
            if (expected is not null || Exists(CaptureFile) || ReceiptNames().Length != 0)
                throw new IOException("The preview layout identity is unavailable. Nothing was reset.");
            owner = new Identity(Scope, Guid.NewGuid());
            WriteDocument(IdentityFile, owner, replace: false);
        }

        // Never replace a locked, corrupt, differently owned or unseen record.
        if (ReadCapture(owner)?.View != expected)
            throw new IOException("The saved preview layout changed during review. Nothing was overwritten.");
        var capture = new Capture(Scope, owner.Id, Guid.NewGuid(), DateTimeOffset.UtcNow, observed);
        string binding = WriteDocument(CaptureFile, capture, replace: true);
        return ToView(capture, binding);
    }

    public OwnedMoveStart ClaimReviewedMove(OwnedLayoutCapture reviewed, OwnedWindowFrame reviewedCurrent,
        OwnedWindowFrame observed)
    {
        if (!reviewedCurrent.Matches(observed)) return new(OwnedMoveStartStatus.Changed);
        CheckParents();
        if (!Directory.Exists(root)) return new(OwnedMoveStartStatus.Changed);
        FileStream? lease = OpenWriter(create: false);
        try
        {
            var owner = ReadIdentity();
            var chosen = owner is null ? null : ReadCapture(owner);
            if (owner is null || chosen is not { } current || current.View != reviewed)
                return new(OwnedMoveStartStatus.Changed);
            if (!observed.SameDisplayAs(reviewed.Window)) return new(OwnedMoveStartStatus.DifferentDisplay);
            if (observed.Matches(reviewed.Window)) return new(OwnedMoveStartStatus.AlreadyPlaced);

            // Ensure all existing receipts still decode against the intact
            // identity. Preserve them; the tool never clears unknown outcomes.
            _ = ReadLatestReceipt(owner);
            if (ReceiptNames().Length >= MaxReceipts)
                throw new IOException("This preview layout history is full. Nothing was deleted.");
            var receipt = new MoveRecord(Scope, owner.Id, Guid.NewGuid(), reviewed.Id, reviewed.Binding,
                DateTimeOffset.UtcNow, observed, reviewed.Window, OwnedMoveOutcome.Unknown);
            string name = ReceiptName(receipt.Id);
            // One protected record publishes the Undo checkpoint and claim
            // together before the UI can obtain a ticket to move its own HWND.
            WriteDocument(name, receipt, replace: false);
            var ticket = new OwnedWindowMove(this, receipt, lease);
            lease = null;
            return new(OwnedMoveStartStatus.Ready, ticket);
        }
        finally { lease?.Dispose(); }
    }

    internal void Persist(MoveRecord previous, MoveRecord next)
    {
        var owner = ReadIdentity();
        string name = ReceiptName(previous.Id);
        var current = ReadDocument<MoveRecord>(name)?.Data;
        if (owner is null || owner.Id != previous.Owner || current != previous)
            throw new IOException("The active preview receipt changed.");
        WriteDocument(name, next, replace: true);
    }

    private static OwnedLayoutCapture ToView(Capture saved, string binding) =>
        new(saved.Id, saved.CapturedAt, saved.Window, binding);

    private Identity? ReadIdentity()
    {
        var entry = ReadDocument<Identity>(IdentityFile);
        if (entry is not { } value) return null;
        if (value.Data.Scope != Scope || value.Data.Id == Guid.Empty)
            throw new IOException("The preview layout identity is invalid.");
        return value.Data;
    }

    private (OwnedLayoutCapture View, Capture Data)? ReadCapture(Identity owner)
    {
        var entry = ReadDocument<Capture>(CaptureFile);
        if (entry is not { } value) return null;
        var data = value.Data;
        if (data.Scope != Scope || data.Owner != owner.Id || data.Id == Guid.Empty ||
            data.CapturedAt == default || !data.Window.Valid)
            throw new IOException("This saved layout is not a valid capture owned by this preview.");
        return (ToView(data, value.Digest), data);
    }

    private string[] ReceiptNames()
    {
        var names = Directory.EnumerateFiles(root, "move-*.srse").Take(MaxReceipts + 1).Select(Path.GetFileName)
            .Where(name => name is not null).Cast<string>().ToArray();
        if (names.Length > MaxReceipts) throw new IOException("The preview receipt limit was exceeded.");
        return names;
    }

    private OwnedLayoutReceipt? ReadLatestReceipt(Identity owner)
    {
        MoveRecord? latest = null;
        foreach (string name in ReceiptNames())
        {
            var record = ReadDocument<MoveRecord>(name)?.Data;
            if (record is null || record.Scope != Scope || record.Owner != owner.Id ||
                record.Id == Guid.Empty || record.Source == Guid.Empty || name != ReceiptName(record.Id) ||
                record.StartedAt == default || record.SourceDigest is not { Length: 64 } ||
                !record.SourceDigest.All(Uri.IsHexDigit) ||
                !record.Previous.Valid || !record.Target.Valid || !record.Previous.SameDisplayAs(record.Target) ||
                !Enum.IsDefined(record.Outcome))
                throw new IOException("A preview window-move receipt could not be verified.");
            if (latest is null || record.StartedAt > latest.StartedAt)
                latest = record;
        }
        return latest is null ? null : ToReceipt(latest);
    }

    internal static OwnedLayoutReceipt ToReceipt(MoveRecord doc) => new(doc.Id, doc.StartedAt, doc.Outcome,
        doc.Outcome == OwnedMoveOutcome.Verified ? doc.Previous : null, doc.Target);

    private static string ReceiptName(Guid id) => $"move-{id:N}.srse";

    private (T Data, string Digest)? ReadDocument<T>(string name) where T : class
    {
        string path = Path.Combine(root, name);
        CheckParents();
        if (!Exists(name)) return null;
        RejectLink(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is <= 0 or > MaxFrame) throw new IOException("The protected layout record has an invalid size.");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new IOException("The protected layout record changed.");
        byte[] clear = unseal(bytes) ?? throw new IOException("The protected layout record could not be opened by this Windows account.");
        try
        {
            var value = JsonSerializer.Deserialize<T>(clear, new JsonSerializerOptions { AllowDuplicateProperties = false })
                ?? throw new IOException("The protected layout record is invalid.");
            return (value, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        catch (JsonException error) { throw new IOException("The protected layout record is invalid.", error); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private string WriteDocument<T>(string name, T value, bool replace)
    {
        CheckParents();
        byte[] clear = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            byte[] bytes = seal(clear);
            if (bytes.Length is <= 0 or > MaxFrame) throw new IOException("The protected layout exceeds its limit.");
            string final = Path.Combine(root, name);
            string staged = Path.Combine(root, $".window-{Guid.NewGuid():N}.part");
            bool created = false;
            try
            {
                RejectLink(final);
                using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                CheckParents();
                RejectLink(final);
                File.Move(staged, final, overwrite: replace);
                return Convert.ToHexStringLower(SHA256.HashData(bytes));
            }
            finally { if (created && File.Exists(staged)) File.Delete(staged); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private bool Exists(string name)
    {
        string path = Path.Combine(root, name);
        RejectLink(path);
        if (Directory.Exists(path))
            throw new IOException("A preview layout record was replaced by a directory.");
        return File.Exists(path);
    }

    private FileStream OpenWriter(bool create)
    {
        CheckParents();
        if (create) Directory.CreateDirectory(root);
        CheckParents();
        string gate = Path.Combine(root, ".window-layout.lock");
        RejectLink(gate);
        return new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void CheckParents()
    {
        var direct = new Stack<string>();
        for (string? path = root; path is not null; path = Path.GetDirectoryName(path))
            direct.Push(path);
        foreach (string path in direct) RejectLink(path);
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("The preview layout location is linked or offline. Nothing was adopted.");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
    }
}

public sealed class OwnedWindowMove : IDisposable
{
    private readonly OwnedWindowWorkspace store;
    private readonly FileStream gate;
    private OwnedWindowWorkspace.MoveRecord receipt;
    private bool disposed;

    internal OwnedWindowMove(OwnedWindowWorkspace store, OwnedWindowWorkspace.MoveRecord receipt, FileStream gate)
    {
        this.store = store;
        this.receipt = receipt;
        this.gate = gate;
    }

    public OwnedWindowFrame Target => receipt.Target;
    public OwnedLayoutReceipt Receipt => OwnedWindowWorkspace.ToReceipt(receipt);

    public void MarkNotStarted()
    {
        EnsureOpen();
        if (receipt.Outcome != OwnedMoveOutcome.Unknown)
            throw new InvalidOperationException("A requested move cannot be reported as not started.");
        Advance(OwnedMoveOutcome.NotStarted);
    }

    public void MarkRequested()
    {
        EnsureOpen();
        if (receipt.Outcome != OwnedMoveOutcome.Unknown)
            throw new InvalidOperationException("This owned-window move was already requested.");
        Advance(OwnedMoveOutcome.Requested);
    }

    public bool MarkVerified(OwnedWindowFrame observed)
    {
        EnsureOpen();
        if (receipt.Outcome != OwnedMoveOutcome.Requested || !receipt.Target.Matches(observed)) return false;
        Advance(OwnedMoveOutcome.Verified);
        return true;
    }

    private void Advance(OwnedMoveOutcome outcome)
    {
        var next = receipt with { Outcome = outcome };
        store.Persist(receipt, next);
        receipt = next;
    }

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        gate.Dispose();
    }
}
