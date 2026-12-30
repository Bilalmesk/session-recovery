using System.Security.Cryptography;
using System.Text;
using SessionRecovery.Core;

internal static class OwnedWindowContracts
{
    internal static void Run(Action<bool, string> check)
    {
        using var hold = new TempRoot();
        string root = Path.Combine(hold.Path, "preview", "layout");
        string legacy = Path.Combine(hold.Path, "legacy");
        Directory.CreateDirectory(legacy);
        string legacyFile = Path.Combine(legacy, "unrelated.json");
        File.WriteAllText(legacyFile, "synthetic legacy sentinel");
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            // This test codec is never the product path. Its sole purpose is
            // portable encrypted-shape and wrong-key tests without DPAPI.
            var workspace = Make(root, key);
            check(workspace.ReadState() == new OwnedLayoutState(null, null) && !Directory.Exists(root),
                "merely opening the workspace does not create a directory or identity");
            OwnedWindowRect monitor = new(-1920, 0, 1920, 1020);
            var savedFrame = new OwnedWindowFrame(new(-1040, 82, 800, 610), monitor, 7, 96);
            var current = new OwnedWindowFrame(new(-1170, 101, 924, 650), monitor, 7, 96);
            check(savedFrame.Valid && !(savedFrame with { Dpi = 192 }).Valid &&
                !(savedFrame with { Bounds = new(-100, 0, 850, 650) }).Valid,
                "screen coordinates fit the exact work area; high-DPI minimum is in effective pixels");
            var first = workspace.SaveOwnedLayout(savedFrame);
            check(workspace.ReadState().Saved == first && first.Window == savedFrame,
                "owned capture round-trips without touching a legacy store");
            check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root, "saved-layout.srse"))).Contains("Owner"),
                "owned capture metadata is encrypted in the portable fixture codec");

            check(workspace.ClaimReviewedMove(first, current, current with { Dpi = 120 }).Status == OwnedMoveStartStatus.Changed &&
                workspace.ClaimReviewedMove(first, current with { Display = 12 }, current with { Display = 12 }).Status ==
                    OwnedMoveStartStatus.DifferentDisplay &&
                workspace.ClaimReviewedMove(first, savedFrame, savedFrame).Status == OwnedMoveStartStatus.AlreadyPlaced &&
                workspace.ReadState().LastReceipt is null,
                "changed review, different display and already placed issue no move receipt or ticket");

            var second = workspace.SaveOwnedLayout(savedFrame with { Bounds = new(-1060, 70, 850, 632) }, first);
            Reject(() => workspace.SaveOwnedLayout(current, first), check, "an unseen replacement is never overwritten");
            check(workspace.ReadState().Saved == second, "stale capture save preserves the newer protected record");
            check(first != second && workspace.ClaimReviewedMove(first, current, current).Status == OwnedMoveStartStatus.Changed &&
                workspace.ClaimReviewedMove(second with { Binding = new string('a', 64) }, current, current).Status ==
                    OwnedMoveStartStatus.Changed, "a stale or forged view cannot bind to a capture");

            using (var interrupted = workspace.ClaimReviewedMove(second, current, current).Move
                ?? throw new InvalidOperationException("Claim missing."))
            {
                var read = workspace.ReadState().LastReceipt;
                check(read is { Outcome: OwnedMoveOutcome.Unknown, PreviousForUndo: null },
                    "pre-move checkpoint/claim persisted before a ticket escapes; no Undo offered while unknown");
                bool locked = false;
                try { Make(root, key).SaveOwnedLayout(savedFrame); }
                catch (IOException) { locked = true; }
                check(locked, "a second writer cannot replace the capture while a move lease is active");
            }
            var reopened = Make(root, key);
            check(reopened.ReadState().LastReceipt?.Outcome == OwnedMoveOutcome.Unknown,
                "interrupted receipt is visible on reopen; opening cannot turn it into a retry");
            using (var notStarted = reopened.ClaimReviewedMove(second, current, current).Move
                ?? throw new InvalidOperationException("Second explicit claim missing."))
            {
                notStarted.MarkNotStarted();
                check(notStarted.Receipt is { Outcome: OwnedMoveOutcome.NotStarted, PreviousForUndo: null },
                    "positive pre-effect cancellation stays distinct from an ambiguous result");
            }

            using (var moved = reopened.ClaimReviewedMove(second, current, current).Move
                ?? throw new InvalidOperationException("Final explicit claim missing."))
            {
                moved.MarkRequested();
                check(!moved.MarkVerified(current) && moved.Receipt.Outcome == OwnedMoveOutcome.Requested &&
                    moved.Receipt.PreviousForUndo is null, "request does not imply verified geometry or Undo");
                check(moved.MarkVerified(second.Window) && moved.Receipt.PreviousForUndo == current,
                    "only observed target geometry makes the protected prior layout reviewable");
            }
            check(reopened.ReadState().LastReceipt is { Outcome: OwnedMoveOutcome.Verified, PreviousForUndo: not null } &&
                Directory.GetFiles(root, "move-*.srse").Length == 3,
                "previous attempt receipts are retained, including unknown and not-started");

            string foreign = Path.Combine(hold.Path, "other-preview");
            var another = Make(foreign, key);
            another.SaveOwnedLayout(current);
            File.Copy(Path.Combine(root, "saved-layout.srse"), Path.Combine(foreign, "saved-layout.srse"), overwrite: true);
            Reject(() => another.ReadState(), check, "even decryptable data copied from another identity is refused");
            byte[] wrong = RandomNumberGenerator.GetBytes(32);
            try { Reject(() => Make(root, wrong).ReadState(), check, "a different key cannot open the protected identity"); }
            finally { CryptographicOperations.ZeroMemory(wrong); }

            string identity = Path.Combine(root, "identity.srse");
            File.Delete(identity);
            byte[] before = File.ReadAllBytes(Path.Combine(root, "saved-layout.srse"));
            Reject(() => workspace.SaveOwnedLayout(savedFrame), check, "missing identity never silently adopts or overwrites capture data");
            check(!File.Exists(identity) && before.SequenceEqual(File.ReadAllBytes(Path.Combine(root, "saved-layout.srse"))) &&
                File.ReadAllText(legacyFile) == "synthetic legacy sentinel", "identity loss leaves preview capture and legacy files unchanged");
            if (!OperatingSystem.IsWindows())
            {
                string linked = Path.Combine(hold.Path, "linked");
                Directory.CreateSymbolicLink(linked, root);
                Reject(() => Make(linked, key).ReadState(), check, "symlink root is refused");
                Directory.Delete(linked);
            }
            if (OperatingSystem.IsWindows())
            {
                string protectedRoot = Path.Combine(hold.Path, "current-account-fixture");
                var protectedStore = OwnedWindowWorkspace.OpenProtected(protectedRoot);
                var protectedCapture = protectedStore.SaveOwnedLayout(savedFrame);
                check(OwnedWindowWorkspace.OpenProtected(protectedRoot).ReadState().Saved == protectedCapture &&
                    File.ReadAllBytes(Path.Combine(protectedRoot, "saved-layout.srse")).AsSpan().StartsWith("SRSE"u8),
                    "Windows: actual CurrentUser DPAPI preview-owned layout reopened from its separate test profile");
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static OwnedWindowWorkspace Make(string root, byte[] key) =>
        new(root, bytes =>
        {
            var sealedBytes = new byte[28 + bytes.Length];
            RandomNumberGenerator.Fill(sealedBytes.AsSpan(0, 12));
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(sealedBytes.AsSpan(0, 12), bytes, sealedBytes.AsSpan(28), sealedBytes.AsSpan(12, 16));
            return sealedBytes;
        }, encrypted =>
        {
            var clear = new byte[encrypted.Length - 28];
            using var aes = new AesGcm(key, 16);
            try
            {
                aes.Decrypt(encrypted.AsSpan(0, 12), encrypted.AsSpan(28), encrypted.AsSpan(12, 16), clear);
                return clear;
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(clear);
                return null;
            }
        });

    private static void Reject(Action operation, Action<bool, string> check, string message)
    {
        bool refused = false;
        try { operation(); }
        catch (IOException) { refused = true; }
        check(refused, message);
    }

    private sealed class TempRoot : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("sr-owned-layout-contract-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
