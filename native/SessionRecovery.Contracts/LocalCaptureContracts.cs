using System.Security.Cryptography;
using System.Text;
using SessionRecovery.Core;

internal static class LocalCaptureContracts
{
    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        // Synthetic window captions only. These are hints, never evidence that document contents were saved.
        foreach (var (caption, expected) in new (string, bool)[]
        {
            ("notes.txt●", true), ("مسودة•", true), ("● ملف.txt", true), ("•\u00a0ملف.txt", true),
            ("report.doc*", true), ("*scratch*", true), ("[+] main.c - VIM", true),
            ("main.c [+] - VIM", true), ("ملف[+]", true),
            ("**", false), ("● •", false), ("report **", false), ("5 * 3 - Calculator", false),
            ("notes[+]archive.txt", false), ("[+]prefix.txt", false), ("main.c [+]suffix", false),
            ("تقرير نهائي", false), ("", false)
        })
            check(WindowRecovery.HasMarker(caption) == expected,
                $"unsaved-work hint matches the expected synthetic title convention: {caption}");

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
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Refuses<OperationCanceledException>(() => service.DiscoverAsync(cancelled.Token), check, "cancelled inspection");
        await Refuses<OperationCanceledException>(() => service.SaveAsync(draft, [1], cancelled.Token), check, "cancelled capture");
        check(!Directory.Exists(home), "invalid and already cancelled requests leave no files");
        bool hasWriterLease = OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
        if (hasWriterLease)
        {
            // Change only the desktop preference after a user reviewed a synthetic window.
            var desktopHome = Path.Combine(scratch, "desktop-consent-fixture");
            var desktopStore = new LocalCaptureStore(desktopHome, Seal, Open);
            var settings = DesktopPreferences.Fresh();
            settings = settings with { Protection = settings.Protection with { Layout = true, VirtualDesktops = true } };
            var box = new WindowBox(40, 50, 640, 480, true) { Desktop = Guid.Parse("1e072774-eb53-4a1a-8f57-6de3281aabef") };
            var placed = app with { Context = new AppContextData(box, true, 0, "", 0) };
            bool saving = false;
            int ownedChecks = 0;
            DesktopPreferences CurrentSettings()
            {
                if (saving)
                {
                    using var competing = desktopStore.CreateCheckpointWriteLease().TryAcquire();
                    if (competing is null) ownedChecks++;
                }
                return settings;
            }
            var desktopService = new LocalCaptureService(desktopStore, _ => ([placed], false), _ => true, CurrentSettings);
            var desktopDraft = await desktopService.DiscoverAsync();
            saving = true;
            var optedIn = await desktopService.SaveAsync(desktopDraft, [0]);
            check(desktopStore.Read(optedIn.Id, optedIn.SourceSha256)?.Targets.Single() == placed,
                "the opted-in virtual desktop, original geometry and unsaved hint round-trip");
            settings = settings with { Protection = settings.Protection with { VirtualDesktops = false } };
            var optedOut = await desktopService.SaveAsync(desktopDraft, [0]);
            var geometryOnly = placed with { Context = placed.Context! with { Position = box with { Desktop = null } } };
            check(optedOut.Targets.Single() == geometryOnly &&
                desktopStore.Read(optedOut.Id, optedOut.SourceSha256)?.Targets.Single() == geometryOnly,
                "manual save after virtual-desktop opt-out clears just the desktop ID in the actual record and receipt");
            check(desktopDraft.Targets.Single() == placed &&
                desktopStore.Read(optedIn.Id, optedIn.SourceSha256)?.Targets.Single() == placed,
                "virtual-desktop opt-out neither rewrites old snapshots nor mutates the reviewed draft");
            settings = settings with { Protection = settings.Protection with { Layout = false } };
            await Refuses<IOException>(() => desktopService.SaveAsync(desktopDraft, [0]), check,
                "disabling all layout capture still refuses stale reviewed geometry");
            check(desktopStore.List().Count == 2 && ownedChecks == 3,
                "each save sampled consent once under the writer lease; the refused layout left no new capture");

            missing = true;
            await Refuses<IOException>(() => service.SaveAsync(draft, [1, 2]), check, "a stale path fails before publication");
            missing = false;
            check(Directory.Exists(home) &&
                Directory.GetFileSystemEntries(home).Select(Path.GetFileName).SequenceEqual([".checkpoint-writer.lock"]) &&
                new FileInfo(Path.Combine(home, ".checkpoint-writer.lock")).Length == 0,
                "stale revalidation under ownership leaves only the empty marker");
        }
        else
        {
            await Refuses<PlatformNotSupportedException>(() => service.SaveAsync(draft, [2, 1]),
                check, "unsupported manual ownership fails closed");
            check(!Directory.Exists(home), "unsupported ownership did not touch storage");
        }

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

        var saved = hasWriterLease ? await service.SaveAsync(draft, [2, 1]) :
            store.Save([second, dir], DateTimeOffset.UtcNow);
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
        var newer = hasWriterLease ? await service.SaveAsync(draft, [0]) :
            store.Save([app], DateTimeOffset.UtcNow);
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
        await CheckAutomaticHeadroom(scratch, app, Seal, Open, check);
        CheckExactAutomaticEvidence(scratch, app, dir, Seal, Open, check);
    }

    private static void CheckExactAutomaticEvidence(string scratch, LocalCaptureTarget app, LocalCaptureTarget folder,
        Func<byte[], byte[]> seal, Func<byte[], byte[]?> open, Action<bool, string> check)
    {
        string home = Path.Combine(scratch, "exact-checkpoint-evidence");
        var store = new LocalCaptureStore(home, seal, open);
        var captured = DateTimeOffset.UnixEpoch.AddYears(50);
        var verifyAt = captured.AddMinutes(5);
        var maximumAge = TimeSpan.FromMinutes(15);
        LocalCaptureTarget[] reviewed = [app, folder];
        var manual = store.Save(reviewed, captured);
        var automatic = ((LocalCaptureStore.AutomaticSaveResult.Published)store.SaveAutomatic(reviewed, captured)).Snapshot;
        // A malformed historical neighbor cannot affect an exact-by-ID proof.
        File.WriteAllBytes(Path.Combine(home, $"capture-{Guid.NewGuid():N}.srse"), [1, 2, 3]);
        string automaticFile = Path.Combine(home, $"capture-{automatic.Id:N}.srse");
        byte[] authenticFrame = File.ReadAllBytes(automaticFile);
        File.SetLastWriteTimeUtc(automaticFile, DateTime.UtcNow.AddDays(-500));

        var evidencePath = Path.Combine(scratch, "caller-held-evidence.txt");
        File.WriteAllLines(evidencePath, [automatic.Id.ToString("N"), automatic.SourceSha256]);
        string[] durableHandle = File.ReadAllLines(evidencePath);
        var proof = new LocalCaptureStore.AutomaticCaptureProof(Guid.ParseExact(durableHandle[0], "N"), durableHandle[1]);
        int opens = 0;
        var reopened = new LocalCaptureStore(home, seal, bytes => { opens++; return open(bytes); });

        check(reopened.VerifyExactAutomaticEvidence(proof, [folder, app], verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.ExactTargets && opens == 1,
            "durable automatic proof opens only the nominated protected capture; authenticated time and exact set matter");
        check(reopened.Read(automatic.Id, automatic.SourceSha256)?.Targets.SequenceEqual(reviewed) == true &&
            reopened.Read(manual.Id, manual.SourceSha256)?.Targets.SequenceEqual(reviewed) == true,
            "normal capture reads still open manual and newly tagged automatic records");
        using (var manualFrame = System.Text.Json.JsonDocument.Parse(open(
            File.ReadAllBytes(Path.Combine(home, $"capture-{manual.Id:N}.srse"))) ?? throw new InvalidOperationException()))
        {
            check(manualFrame.RootElement.GetProperty("Scope").GetString() == "SessionRecovery.Preview.LocalCapture.v1" &&
                manualFrame.RootElement.EnumerateObject().Count() == 4,
                "manual payload retains the old scope and unchanged record shape");
        }

        string copiedHome = Path.Combine(scratch, "exact-checkpoint-evidence-copy");
        Directory.CreateDirectory(copiedHome);
        File.Copy(automaticFile, Path.Combine(copiedHome, Path.GetFileName(automaticFile)));
        check(new LocalCaptureStore(copiedHome, seal, open).VerifyExactAutomaticEvidence(proof, reviewed, verifyAt,
            maximumAge) == LocalCaptureStore.AutomaticEvidenceStatus.ExactTargets,
            "an explicitly nominated same-user copy proves stored equality only, not a local write or grant");

        check(reopened.VerifyExactAutomaticEvidence(new(manual.Id, manual.SourceSha256), reviewed, verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable,
            "v1 manual or old untagged records cannot prove automatic origin even with exactly matching targets");
        check(reopened.VerifyExactAutomaticEvidence(proof, [app], verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.DifferentTargets &&
            reopened.VerifyExactAutomaticEvidence(proof, [app with { Kind = LocalCaptureTargetKind.Folder }, folder],
                verifyAt, maximumAge) == LocalCaptureStore.AutomaticEvidenceStatus.DifferentTargets &&
            reopened.VerifyExactAutomaticEvidence(proof, [app with { Path = app.Path.ToLowerInvariant() }, folder],
                verifyAt, maximumAge) == LocalCaptureStore.AutomaticEvidenceStatus.DifferentTargets,
            "an authenticated record distinguishes a partial selection, other kind, or differently spelled path");
        check(reopened.VerifyExactAutomaticEvidence(proof, reviewed, captured.AddMinutes(15), maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.ExactTargets &&
            reopened.VerifyExactAutomaticEvidence(proof, reviewed, captured.AddMinutes(16), maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable &&
            reopened.VerifyExactAutomaticEvidence(proof, reviewed, captured.AddSeconds(-1), maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable,
            "proof expires by protected capture time and refuses future evidence after clock rollback");
        int beforeInvalid = opens;
        check(reopened.VerifyExactAutomaticEvidence(proof, reviewed, verifyAt, TimeSpan.Zero) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable &&
            reopened.VerifyExactAutomaticEvidence(proof, reviewed, verifyAt, TimeSpan.FromDays(2)) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable &&
            reopened.VerifyExactAutomaticEvidence(proof, [app, app], verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable &&
            reopened.VerifyExactAutomaticEvidence(default, reviewed, verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable &&
            reopened.VerifyExactAutomaticEvidence(proof, null, verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable && opens == beforeInvalid,
            "invalid maximum age, duplicate or missing evidence fail closed before reading payloads");
        string wrongDigest = (proof.SourceSha256[0] == '0' ? "1" : "0") + proof.SourceSha256[1..];
        check(reopened.VerifyExactAutomaticEvidence(proof with { SourceSha256 = wrongDigest }, reviewed,
            verifyAt, maximumAge) == LocalCaptureStore.AutomaticEvidenceStatus.Unavailable,
            "a changed nominated digest does not prove that evidence");

        byte[] damaged = (byte[])authenticFrame.Clone();
        damaged[^1] ^= 0x7f;
        File.WriteAllBytes(automaticFile, damaged);
        var damageProof = proof with { SourceSha256 = Convert.ToHexStringLower(SHA256.HashData(damaged)) };
        check(reopened.VerifyExactAutomaticEvidence(damageProof, reviewed, verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable && File.ReadAllBytes(automaticFile).SequenceEqual(damaged),
            "even a recomputed digest cannot replace protection and the proof reader does not repair data");

        string replacementPath = Path.Combine(home, $"capture-{manual.Id:N}.srse");
        byte[] replacement = File.ReadAllBytes(replacementPath);
        File.WriteAllBytes(automaticFile, replacement);
        var swapped = proof with { SourceSha256 = Convert.ToHexStringLower(SHA256.HashData(replacement)) };
        check(reopened.VerifyExactAutomaticEvidence(swapped, reviewed, verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable,
            "an authenticated different record at the nominated filename cannot satisfy the record ID");
        File.Delete(automaticFile);
        check(reopened.VerifyExactAutomaticEvidence(proof, reviewed, verifyAt, maximumAge) ==
            LocalCaptureStore.AutomaticEvidenceStatus.Unavailable && !File.Exists(automaticFile) &&
            File.ReadAllBytes(replacementPath).SequenceEqual(replacement),
            "absent proof never selects a different historical capture or writes a replacement");

        if (OperatingSystem.IsWindows())
        {
            // The hosted Windows contract may exercise real DPAPI on synthetic
            // target strings in an owned scratch folder, never a desktop scan.
            string dpapiHome = Path.Combine(scratch, "exact-checkpoint-dpapi-evidence");
            var dpapiStore = LocalCaptureStore.OpenProtected(dpapiHome);
            var native = ((LocalCaptureStore.AutomaticSaveResult.Published)dpapiStore.SaveAutomatic(reviewed, captured)).Snapshot;
            check(LocalCaptureStore.OpenProtected(dpapiHome).VerifyExactAutomaticEvidence(
                new(native.Id, native.SourceSha256), reviewed, verifyAt, maximumAge) ==
                LocalCaptureStore.AutomaticEvidenceStatus.ExactTargets,
                "Windows CurrentUser DPAPI reopens the exact automatic tagged synthetic proof");
        }
    }

    private static async Task CheckAutomaticHeadroom(string scratch, LocalCaptureTarget app,
        Func<byte[], byte[]> seal, Func<byte[], byte[]?> open, Action<bool, string> check)
    {
        string directory = Path.Combine(scratch, "automatic-headroom");
        var first = new LocalCaptureStore(directory, seal, open);
        var second = new LocalCaptureStore(directory, seal, open);
        var now = DateTimeOffset.UnixEpoch;
        var manual = first.Save([app], now);
        string pinned = Path.Combine(directory, "pins.json");
        string unlistedPart = Path.Combine(directory, ".capture-interrupted.part");
        string legacy = Path.Combine(scratch, "local-capture-legacy-session.json");
        File.WriteAllBytes(pinned, "synthetic pinned metadata"u8.ToArray());
        File.WriteAllBytes(unlistedPart, "prior encrypted staging fixture"u8.ToArray());
        File.WriteAllBytes(legacy, "synthetic separate legacy data"u8.ToArray());
        // Keep unreadable and capture-shaped foreign data. Neither is reclaimed
        // or discounted to create room for automation.
        for (int i = 1; i <= 237; i++)
            File.WriteAllBytes(Path.Combine(directory, $"capture-{i.ToString("x32")}.srse"), [0, 1, 2]);
        string foreign = Path.Combine(directory, "capture-foreign-format.srse");
        File.WriteAllBytes(foreign, "synthetic foreign capture"u8.ToArray());

        int Count() => Directory.GetFiles(directory, "capture-*.srse").Length;
        static string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        var originalBytes = Directory.GetFiles(directory).Append(legacy)
            .ToDictionary(path => path, path => (Digest(path), File.GetLastWriteTimeUtc(path)));
        check(Count() == 239, "automatic fixture includes 239 captures before the reservation boundary");

        var automatic = first.SaveAutomatic([app], now);
        check(automatic is LocalCaptureStore.AutomaticSaveResult.Published { Snapshot: var published } && Count() == 240 &&
            first.Read(published.Id, published.SourceSha256)?.Targets.SequenceEqual([app]) == true,
            "the final permitted automatic save publishes a verifiable snapshot at 240");
        check(second.SaveAutomatic([app], now) is LocalCaptureStore.AutomaticSaveResult.CapacityReached && Count() == 240,
            "automatic save at 240 must reserve all sixteen remaining slots for manual saves");

        using (var held = new FileStream(Path.Combine(directory, ".capture.lock"), FileMode.Open,
            FileAccess.ReadWrite, FileShare.None))
            await Refuses<IOException>(() => Task.FromResult(second.SaveAutomatic([app], now)), check,
                "another independent file handle is busy, not the capacity outcome");
        check(Count() == 240 && Directory.GetFiles(directory, "*.part").Single() == unlistedPart,
            "capacity and contention write no new capture or stage");

        for (int i = 0; i < 15; i++) second.Save([app], now);
        check(Count() == 255 && first.SaveAutomatic([app], now) is LocalCaptureStore.AutomaticSaveResult.CapacityReached && Count() == 255,
            "automation cannot take the last manual slot");
        var finalManual = second.Save([app], now);
        check(Count() == 256 && second.Read(finalManual.Id, finalManual.SourceSha256) is not null,
            "manual capture can consume the last slot");
        await Refuses<IOException>(() => Task.FromResult(first.Save([app], now)), check,
            "manual capture is still capped at 256 with the existing error type");
        check(first.SaveAutomatic([app], now) is LocalCaptureStore.AutomaticSaveResult.CapacityReached && Count() == 256,
            "automatic at the hard limit is truthful and writes nothing");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Refuses<OperationCanceledException>(() => Task.FromResult(first.SaveAutomatic([app], now, cancelled.Token)),
                check, "cancelled automatic work is not reported as capacity");
        }
        string extra = Path.Combine(directory, "capture-externally-added.srse");
        File.WriteAllBytes(extra, "synthetic over-cap entry"u8.ToArray());
        check(first.SaveAutomatic([app], now) is LocalCaptureStore.AutomaticSaveResult.CapacityReached &&
            Count() == 257 && File.ReadAllBytes(extra).AsSpan().SequenceEqual("synthetic over-cap entry"u8),
            "an already-overfull catalog still reports automatic capacity without changing files");
        await Refuses<IOException>(() => Task.FromResult(second.Save([app], now)), check,
            "manual save still refuses an already-overfull catalog");
        check(originalBytes.All(pair => File.Exists(pair.Key) &&
            (Digest(pair.Key), File.GetLastWriteTimeUtc(pair.Key)) == pair.Value) &&
            first.Read(manual.Id, manual.SourceSha256)?.Targets.SequenceEqual([app]) == true,
            "manual, pinned, damaged, foreign, legacy and interrupted data remain byte-identical");
    }

    private static async Task Refuses<T>(Func<Task> work, Action<bool, string> check, string name) where T : Exception
    {
        try { await work(); }
        catch (T) { check(true, name); return; }
        check(false, name);
    }
}
