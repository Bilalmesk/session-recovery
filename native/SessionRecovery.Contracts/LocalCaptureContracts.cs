using System.Security.Cryptography;
using System.Text;
using SessionRecovery.Core;

internal static class LocalCaptureContracts
{
    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        var app = new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Photos\Painting.exe");
        var second = new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Notes\Painting.exe");
        var dir = new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"C:\Fixtures\مسودة");
        var redacted = new LocalCaptureTarget(LocalCaptureTargetKind.Application, "C:\\Fictional\\Invisible\u202e.exe");
        foreach (string invalid in new[] { @"C:relative.exe", @"C:\x\..\a.exe", @"C:\x\ .\a.exe", @"C:\x\AUX.txt",
            @"C:\x\NUL .txt", @"C:\x\LPT¹", @"\\server\share\x", @"\\?\C:\x", @"C:\x:stream.exe", @"C:\x\\a.exe" })
            check(!LocalCapturePath.IsLocalSyntax(invalid, LocalCaptureTargetKind.Folder), "capture rejects unsupported path syntax");
        check(LocalCapturePath.IsLocalSyntax(dir.Path, dir.Kind) && LocalCapturePath.IsLocalSyntax(@"F:\", dir.Kind) &&
            !LocalCapturePath.IsLocalSyntax(@"C:\x\not-app.txt", app.Kind), "capture paths preserve ordinary Unicode and scope");

        check(WindowsLocalCapture.TryExplorerFolder("file:///C:/Sample%20Folder", out string decoded) &&
            decoded == @"C:\Sample Folder" &&
            WindowsLocalCapture.TryExplorerFolder("file:///D:/", out string root) && root == @"D:\",
            "ordinary Explorer local file URL maps to a local folder without resolution");
        foreach (string bad in new[] { "https://example.invalid", "file://any-server/share/hidden", "file:///C:/a/%2e%2e/b",
            "file:///C:/a%5Cb", "file:///C:/a%2Fb", "file:///C:/x#fragment", "file:///C:/x?secret=1", "shell:Library" })
            check(!WindowsLocalCapture.TryExplorerFolder(bad, out _), "capture refuses Explorer non-local or ambiguous location");

        byte[] key = "sample-input-only-not-production"u8.ToArray();
        // Test-only encryption seam. The shipped store uses Windows CurrentUser
        // DPAPI, and on non-Windows our public factory refuses to open.
        byte[] Seal(byte[] clear)
        {
            using var box = new AesGcm(key, 16);
            var result = new byte[28 + clear.Length];
            RandomNumberGenerator.Fill(result.AsSpan(0, 12));
            box.Encrypt(result.AsSpan(0, 12), clear, result.AsSpan(28), result.AsSpan(12, 16));
            return result;
        }
        byte[]? Open(byte[] frame)
        {
            if (frame.Length < 28) return null;
            using var box = new AesGcm(key, 16);
            var data = new byte[frame.Length - 28];
            try { box.Decrypt(frame.AsSpan(0, 12), frame.AsSpan(28), frame.AsSpan(12, 16), data); return data; }
            catch (CryptographicException) { return null; }
        }
        string home = Path.Combine(scratch, "local-capture-fixture");
        var store = new LocalCaptureStore(home, Seal, Open);
        bool missing = false;
        var service = new LocalCaptureService(store, _ => ([app, second, dir, redacted, app], true),
            target => !(missing && target == second));
        var fromOtherService = new LocalCaptureService(store, _ => ([app], false), _ => true);
        check(store.List().Count == 0 && !Directory.Exists(home), "opening the capture catalog does not create storage");
        var draft = await service.DiscoverAsync();
        check(draft.Items.Count == 4 && draft.Limited && draft.Items[0].Name == draft.Items[1].Name &&
            draft.Items[2].Name == "مسودة" && draft.Items[3].Name == "4" &&
            !draft.Items[0].ToString().Contains("Photos") && !Directory.Exists(home),
            "discovery preserves distinct paths and counts but displays only safe file/folder names");
        await Refuses<ArgumentException>(() => service.SaveAsync(draft, []), check, "empty selection");
        await Refuses<ArgumentException>(() => service.SaveAsync(draft, [100]), check, "unknown selection");
        await Refuses<ArgumentException>(() => service.SaveAsync(draft, [1, 1]), check, "duplicate selection");
        await Refuses<ArgumentException>(() => fromOtherService.SaveAsync(draft, [0]), check, "cross-service draft");
        missing = true;
        await Refuses<IOException>(() => service.SaveAsync(draft, [1, 2]), check, "a stale path fails before writing");
        missing = false;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Refuses<OperationCanceledException>(() => service.DiscoverAsync(cancelled.Token), check, "cancelled inspection");
        await Refuses<OperationCanceledException>(() => service.SaveAsync(draft, [1], cancelled.Token), check, "cancelled capture");
        check(!Directory.Exists(home), "invalid, stale and cancelled requests leave no files");

        string cancelledHome = Path.Combine(scratch, "local-capture-post-protect");
        using var midCapture = new CancellationTokenSource();
        var cancelledStore = new LocalCaptureStore(cancelledHome, bytes =>
        {
            var protectedBytes = Seal(bytes);
            midCapture.Cancel();
            return protectedBytes;
        }, Open);
        await Refuses<OperationCanceledException>(() =>
            Task.FromResult(cancelledStore.Save([app], DateTimeOffset.UnixEpoch, midCapture.Token)),
            check, "cancelling after encryption still prevents publication");
        check(!Directory.Exists(cancelledHome), "post-encryption cancellation leaves no history or staging file");

        var saved = await service.SaveAsync(draft, [2, 1]);
        string file = Directory.GetFiles(home, "capture-*.srse").Single();
        byte[] frame = File.ReadAllBytes(file);
        check(saved.Targets.SequenceEqual([second, dir]) && saved.CapturedAt.Offset == TimeSpan.Zero &&
            saved.SourceSha256 == Convert.ToHexStringLower(SHA256.HashData(frame)) &&
            !Encoding.UTF8.GetString(frame).Contains(second.Path) &&
            !Directory.EnumerateFiles(home, "*.part").Any(), "verified selection publishes in one protected record");
        var opened = store.Read(saved.Id, saved.SourceSha256);
        check(opened?.Targets.SequenceEqual([second, dir]) == true && store.List().Single().Apps == 1 &&
            store.List().Single().Folders == 1 && store.List().Single().Status == LocalCaptureStatus.Ready,
            "published capture reopens by exact digest and safe counts");
        var newer = await service.SaveAsync(draft, [0]);
        check(newer.Id != saved.Id && File.ReadAllBytes(file).SequenceEqual(frame) && store.List().Count == 2,
            "additional saves never overwrite an existing capture");
        File.WriteAllText(Path.Combine(home, "capture-short.srse"), "ignored");
        check(store.List().Count == 2, "unexpected filenames never become capture records");
        check(store.Read(Guid.NewGuid()) is null, "unknown identifiers do not search outside the catalog");

        var otherFile = Path.Combine(home, $"capture-{newer.Id:N}.srse");
        byte[] newerBytes = File.ReadAllBytes(otherFile);
        newerBytes[^1] ^= 1;
        File.WriteAllBytes(otherFile, newerBytes);
        await Refuses<IOException>(() => Task.FromResult(store.Read(newer.Id, newer.SourceSha256)),
            check, "source digest mismatch invalidates a review");
        check(store.List().Count == 2 && store.List().Any(x => x.Status == LocalCaptureStatus.Unavailable) &&
            store.List().Any(x => x.Status == LocalCaptureStatus.Ready) && File.ReadAllBytes(file).SequenceEqual(frame),
            "damaged capture is reported without discarding another capture");

        string committedError = Path.Combine(scratch, "local-capture-seal-error");
        var failed = new LocalCaptureStore(committedError, _ => throw new CryptographicException(), Open);
        await Refuses<CryptographicException>(() => Task.FromResult(failed.Save([app], saved.CapturedAt)),
            check, "encryption failure stops save");
        check(!Directory.Exists(committedError), "no plaintext fallback or metadata on encryption failure");

        if (!OperatingSystem.IsWindows())
        {
            string linked = Path.Combine(scratch, "local-capture-link");
            Directory.CreateSymbolicLink(linked, home);
            var linkStore = new LocalCaptureStore(linked, Seal, Open);
            await Refuses<IOException>(() => Task.FromResult(linkStore.Read(saved.Id)), check, "linked profile refused");
            await Refuses<PlatformNotSupportedException>(() => Task.FromResult(LocalCaptureStore.OpenPreviewProfile()),
                check, "public capture store requires Windows");
        }
        else
        {
            // Disposable synthetic metadata only: no desktop enumeration,
            // real apps or Explorer folders in this test.
            string real = Path.Combine(scratch, "local-capture-dpapi");
            var protectedStore = LocalCaptureStore.OpenProtected(real);
            var protectedSave = protectedStore.Save([app, dir], saved.CapturedAt);
            string encrypted = Directory.GetFiles(real, "capture-*.srse").Single();
            check(SnapshotEnvelopeV2.Inspect(File.ReadAllBytes(encrypted), out _) == EnvelopeStatus.ProtectedPayload &&
                protectedStore.Read(protectedSave.Id, protectedSave.SourceSha256)?.Targets.SequenceEqual([app, dir]) == true,
                "Windows current-user DPAPI presents and reopens exactly one local capture");
        }
    }

    private static async Task Refuses<T>(Func<Task> work, Action<bool, string> check, string name) where T : Exception
    {
        try { await work(); }
        catch (T) { check(true, name); return; }
        check(false, name);
    }
}
