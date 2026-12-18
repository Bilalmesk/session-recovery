using SessionRecovery.Core;

internal static class CaptureDataProfileContracts
{
    internal static void Run(string scratch, Action<bool, string> check)
    {
        var preview = CaptureProfilePaths.ForLocalAppData(scratch, CaptureDataProfile.Preview);
        var test = CaptureProfilePaths.ForLocalAppData(scratch, CaptureDataProfile.DesktopTest);
        var desktopRoot = Path.Combine(scratch, "Bilalmesk", "Session Recovery Desktop Test Data");
        var previewRoot = Path.Combine(scratch, "Bilalmesk", "Session Recovery Preview Data");
        check(test.Captures == Path.Combine(desktopRoot, "Local Captures") &&
            test.RestoreRequests == Path.Combine(desktopRoot, "Restore Requests"),
            "desktop test capture, exact review and journal have one dedicated root");
        check(preview.Captures == Path.Combine(previewRoot, "Local Captures") &&
            preview.RestoreRequests == Path.Combine(previewRoot, "Restore Requests"),
            "the existing preview capture and journal paths remain unchanged");
        check(Path.GetDirectoryName(test.Captures) != Path.GetDirectoryName(preview.Captures) &&
            Path.GetDirectoryName(test.Captures) != Path.Combine(scratch, "SessionRecovery"),
            "the private desktop test cannot resolve the preview or legacy namespace");
        check(!Directory.Exists(desktopRoot) && !Directory.Exists(previewRoot),
            "choosing either profile has no directory creation or carryover step");
        foreach (var (root, profile) in new[]
        {
            ("", CaptureDataProfile.DesktopTest),
            ("relative", CaptureDataProfile.DesktopTest),
            (Path.Combine(scratch, "x", ".."), CaptureDataProfile.DesktopTest),
            (scratch, default(CaptureDataProfile)),
            (scratch, (CaptureDataProfile)9001),
        })
        {
            bool refused = false;
            try { _ = CaptureProfilePaths.ForLocalAppData(root, profile); }
            catch (ArgumentException) { refused = true; }
            check(refused, "an invalid test profile or unrooted data directory cannot fall back");
        }
        var testStore = new LocalCaptureStore(test.Captures, clear => clear.ToArray(), frame => frame.ToArray(),
            CaptureDataProfile.DesktopTest);
        var previewStore = new LocalCaptureStore(preview.Captures, clear => clear.ToArray(), frame => frame.ToArray());
        var targets = new[] { new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Fixture\Owned.exe") };
        var now = new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero);
        var previewSaved = previewStore.Save(targets, now);
        var testSaved = testStore.Save(targets, now);
        check(testStore.Read(testSaved.Id, testSaved.SourceSha256) is not null &&
            previewStore.Read(previewSaved.Id, previewSaved.SourceSha256) is not null,
            "the existing save and exact restore read keep each mode's own trusted records");
        foreach (var (source, saved, destination, foreignReader) in new[]
        {
            (preview.Captures, previewSaved, test.Captures, testStore),
            (test.Captures, testSaved, preview.Captures, previewStore),
        })
        {
            var name = $"capture-{saved.Id:N}.srse";
            File.Copy(Path.Combine(source, name), Path.Combine(destination, name));
            bool refused = false;
            try { _ = foreignReader.Read(saved.Id, saved.SourceSha256); }
            catch (IOException) { refused = true; }
            check(refused && foreignReader.List().Any(row => row.Id == saved.Id && row.Status == LocalCaptureStatus.Unavailable),
                "copied exact bytes from a different profile cannot appear as a restorable capture");
        }

        bool automaticRefused = false;
        try { _ = testStore.SaveAutomatic(targets, now, CancellationToken.None); }
        catch (NotSupportedException) { automaticRefused = true; }
        check(automaticRefused && testStore.List().Count(row => row.Status == LocalCaptureStatus.Ready) == 1,
            "ordinary desktop stores still refuse an unscoped automatic save");

        var other = new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Fixture\Other.exe");
        check(DesktopPeriodicWriter.ActiveSelection(targets, [other, targets[0], other]).SequenceEqual(targets),
            "a fresh desktop inspection can only narrow the reviewed selection");
        check(DesktopPeriodicWriter.ActiveSelection(targets, [other]).Length == 0,
            "closed items and unrelated apps are never automatically published");
        check(previewStore.SaveDesktopCheckpoint(targets, now, default) == CheckpointResult.Blocked,
            "desktop checkpoint writer refuses the preview profile");
        check(testStore.SaveDesktopCheckpoint(targets, now.AddMinutes(3), default) == CheckpointResult.Saved &&
            testStore.List().Count(row => row.Status == LocalCaptureStatus.Ready) == 2,
            "a scoped periodic record is verified and readable alongside the manual save");
        var checkpoint = testStore.List().First(row => row.CapturedAt == now.AddMinutes(3));
        var checkpointFile = $"capture-{checkpoint.Id:N}.srse";
        File.Copy(Path.Combine(test.Captures, checkpointFile), Path.Combine(preview.Captures, checkpointFile));
        check(previewStore.List().Any(row => row.Id == checkpoint.Id && row.Status == LocalCaptureStatus.Unavailable),
            "a desktop checkpoint cannot be opened in another channel");

        var privateArea = new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"D:\Private");
        var rules = DesktopPreferences.Fresh();
        var scoped = new LocalCaptureService(testStore, _ => (new[] { targets[0], privateArea, other }, false),
            _ => true, () => rules);
        var early = scoped.DiscoverAsync().GetAwaiter().GetResult();
        rules = rules.Edit(0, null, null, ["owned.EXE", @"D:\private"]);
        var filtered = scoped.DiscoverAsync().GetAwaiter().GetResult();
        check(filtered.Excluded == 2 && filtered.Items.Count == 1 && filtered.Items[0].Index == 0 &&
            filtered.Items[0].Name == "Other.exe", "app and directory exclusions take effect before review");
        check(rules.Excludes(new(LocalCaptureTargetKind.Application, @"d:\Private\sub\other.exe")) &&
            !rules.Excludes(new(LocalCaptureTargetKind.Folder, @"D:\Private2")) &&
            !rules.Excludes(new(LocalCaptureTargetKind.Application, @"C:\NotOwned.exe")),
            "directory rules follow component boundaries and names match the whole executable");
        bool stale = false;
        try { _ = scoped.SaveAsync(early, [0]).GetAwaiter().GetResult(); }
        catch (IOException) { stale = true; }
        check(stale, "an exclusion added after review prevents manual publication");
        var periodic = new DesktopPeriodicWriter(scoped, testStore, targets, _ => true, () => true, TimeProvider.System);
        check(periodic.WriteAsync(CheckpointReason.Periodic, default).AsTask().GetAwaiter().GetResult() ==
            CheckpointResult.Unchanged && testStore.List().Count(row => row.Status == LocalCaptureStatus.Ready) == 2,
            "a newly excluded item cannot be written by an existing schedule");
        var prefs = new DesktopPreferenceStore(Path.Combine(desktopRoot, "Preferences"),
            bytes => bytes.ToArray(), bytes => bytes.ToArray());
        prefs.Write(rules);
        check(prefs.Read().Edit(1, null, null).Excludes(targets[0]), "unrelated changes preserve saved exclusions");
        foreach (var invalid in new[] { "*.exe", @"\\server\share", @"D:\folder\..\else", "missing", "A.exe\nB.exe" })
        {
            bool rejected = false;
            try { _ = rules.Edit(1, null, null, [invalid]); }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, "reject ambiguous or unsafe rules");
        }

        var retention = rules with { Protection = new DesktopProtection { Archive = true, Keep = 24 } };
        var series = Enumerable.Range(0, 40).Select(n => new LocalCaptureSummary(Guid.NewGuid(),
            now.AddMinutes(-3 * n), 1, 0, new string('a',64), LocalCaptureStatus.Ready)).ToArray();
        string idKey(int n) => DesktopPreferences.Key(series[n].Id, series[n].SourceSha256!);
        retention = retention.Edit(0, idKey(25), new DesktopAnnotation(true, "", "")) with { UndoKey = idKey(26) };
        var oldIds = LocalCaptureStore.ArchivePlan(series, retention, now);
        check(oldIds.SetEquals(series.Skip(24).Where((_, i) => i != 1 && i != 2).Select(r => r.Id)) &&
            LocalCaptureStore.ArchivePlan(series, rules, now).Count == 0,
            "retention is opt-in and preserves recent, annotated and undo records");
        var paused = retention with { Protection = retention.Protection with { PauseUntil = now.AddMinutes(15) } };
        prefs.Write(paused);
        check(prefs.Read().Protection.Paused(now) && !prefs.Read().Protection.Paused(now.AddMinutes(15)),
            "protected timed pause survives reopening and expires on its boundary");

        foreach (var count in new[] { 1, 2, 3, 150 })
            check(!DesktopTestEntry.AcceptsArguments(count),
                "an explicit argument cannot silently enter the private desktop test");
        check(DesktopTestEntry.AcceptsArguments(0), "plain native invocation opens the desktop test");
    }
}
