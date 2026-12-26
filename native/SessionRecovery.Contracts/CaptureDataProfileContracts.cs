using SessionRecovery.Core;

internal static class CaptureDataProfileContracts
{
    // No VLC process, real profile, or desktop session: project arguments for an owned empty file.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static void RunWindowsVlcProjection(string scratch, Action<bool, string> check)
    {
        var file = Path.Combine(scratch, "synthetic-vlc.mp4");
        File.WriteAllBytes(file, []);
        var media = WorkspaceFiles.Media("[RecentsMRL]\nlist=file:///C:/Video/test.mp4\ntimes=126000\n", "test.mp4 - VLC media player");
        var sample = new VlcSample(8, 12, media.File, media.Seconds, 0, 1000, 0);
        foreach (var (policy, expected, label) in new[] {
            ("qt-continue=1\n", new[] { file }, "Ask: file only"),
            ("qt-continue=2\n", new[] { "--start-time=126", file }, "Always: --start-time=126 then file") })
        {
            var seconds = VlcPlayback.Estimate(null, sample, VlcPlayback.QtAlwaysResumes(3, policy));
            var context = new AppContextData(null, false, 0, file, seconds);
            check(context.Arguments(@"C:\Fixture\vlc.exe").Single().SequenceEqual(expected), label);
        }
    }

    internal static void Run(string scratch, Action<bool, string> check)
    {
        UndoCheckpointContracts.Run(scratch,check);
        var preview = CaptureProfilePaths.ForLocalAppData(scratch, CaptureDataProfile.Preview);
        var test = CaptureProfilePaths.ForLocalAppData(scratch, CaptureDataProfile.DesktopTest);
        var desktopRoot = Path.Combine(scratch, "Bilalmesk", "Session Recovery Studio 5.3 Data");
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

        foreach(var (image,relative) in new (string,string)[] {
            ("chrome.exe",@"Google\Chrome\User Data"),("msedge.exe",@"Microsoft\Edge\User Data"),
            ("brave.exe",@"BraveSoftware\Brave-Browser\User Data"),("vivaldi.exe",@"Vivaldi\User Data"),
            (@"C:\Opera\opera.exe",@"Opera Software\Opera Stable"),(@"C:\Opera GX\opera.exe",@"Opera Software\Opera GX Stable"),
            (@"C:\Chromium\chrome.exe",@"Chromium\User Data"),("firefox.exe",@"Mozilla\Firefox\Profiles") })
        {
            bool firefox=image=="firefox.exe";
            var profile=Path.Combine(scratch,"browser-test",relative,firefox?"fixture.default-release":"Default");
            var folder=Path.Combine(profile,firefox?"sessionstore-backups":"Sessions");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder,firefox?"recovery.jsonlz4":"Session_13510440000000000"),
                firefox?FirefoxSessionContracts.BrowserFixture():ChromiumSessionContracts.BrowserFixture());
            var files=BrowserProfiles.Sessions(image,Path.Combine(scratch,"browser-test"));
            var captured=BrowserProfiles.Collect(image,[],true,files,BrowserProfiles.ReadBounded);
            check(captured=="0\thttps://reader.test/item" && new AppContextData(null,false,1,captured,0).Valid(image),
                "browser profile discovery and redacted capture for "+relative);
        }

        var original = new DesktopEnvironment(new string('A',64),2,3840,1080,144,"fr-FR");
        check(original.Differences(original).Length==0 &&
            original.Differences(original with { Displays=1, Dpi=96, Language="de-DE", Machine=new string('B',64) }).Length==4,
            "cross-PC comparison distinguishes machine, displays, scale and language");
        check(RestoreSelection.Matches(@"C:\Apps\chrome.exe","*fox.exe;Chr?me.*","") &&
            RestoreSelection.Matches(@"C:\Work\April",@"C:\Work\*","") &&
            !RestoreSelection.Matches(@"C:\Work\Private","*","pri*;*.exe"),
            "wildcard path and browser selection honors exclusions");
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

        check(WindowRecovery.HasMarker("*changed") && WindowRecovery.HasMarker("● edited") &&
            WindowRecovery.HasMarker("buffer [+]") && !WindowRecovery.HasMarker("example - editor"),
            "unsaved indicators are recognized independently of document contents");
        var missingDisplay = new WindowBox(3000,-1500,1500,940,true).Fit(0,0,1280,680);
        check(missingDisplay == new WindowBox(0,0,1280,680,true),
            "disconnected monitors fit the selected work area and retain maximize state");
        check(!new WindowBox(int.MinValue,4,123,450,false).Valid, "hostile coordinates rejected");
        var originalMaximized = new WindowBox(3000,-1500,1500,940,true);
        check(WindowRecovery.VerifiedLayoutStatus(originalMaximized,missingDisplay,missingDisplay)==10,
            "a maximized rectangle fitted to a changed display is fitted, not exact");
        var normal = new WindowBox(35,48,600,400,false);
        check(WindowRecovery.VerifiedLayoutStatus(normal,normal,normal)==1 &&
            WindowRecovery.VerifiedLayoutStatus(normal,normal,normal with {Maximized=true})==0 &&
            WindowRecovery.VerifiedLayoutStatus(normal,normal,normal with {X=36})==0 &&
            WindowRecovery.VerifiedLayoutStatus(originalMaximized,missingDisplay,null)==0,
            "only observed exact rectangle and maximize state prove layout");
        check(PlacementObservation.Layout([1,10],2)==10 && PlacementObservation.Layout([10,9],2)==9 &&
            PlacementObservation.Layout([1,0],2)==6 && PlacementObservation.Layout([],1)==6 &&
            PlacementObservation.Layout([0],0)==0,
            "a fitted result cannot mask a failed, absent or unobserved layout");
        check(PlacementObservation.Desktop([DesktopPlacementStatus.Verified,DesktopPlacementStatus.Unverified],2)==DesktopPlacementStatus.Unverified &&
            PlacementObservation.Desktop([DesktopPlacementStatus.Verified,DesktopPlacementStatus.Unavailable],2)==DesktopPlacementStatus.Unavailable &&
            PlacementObservation.Desktop([DesktopPlacementStatus.Verified],2)==DesktopPlacementStatus.Unverified &&
            PlacementObservation.Desktop([DesktopPlacementStatus.Verified],1)==DesktopPlacementStatus.Verified &&
            PlacementObservation.Desktop([],0)==DesktopPlacementStatus.NotRequested,
            "desktop evidence is separate and missing or unavailable cannot become verified");
        var tabs = new AppContextData(null,false,2,"0\thttps://example.org/page\n1\thttps://example.org/two",0);
        check(tabs.Valid(@"C:\Browser\chrome.exe") && !tabs.Valid(@"C:\Other\reader.exe") &&
            !(tabs with { Resources = "0\tfile:///C:/bad" }).Valid(@"C:\Browser\chrome.exe") &&
            !(tabs with { Resources = "0\thttps://example.org/page?secret" }).Valid(@"C:\Browser\chrome.exe") &&
            BrowserProfiles.Excluded("https://a.example.org/page",["example.org"]) &&
            !BrowserProfiles.Excluded("https://notaexample.org/page",["example.org"]),
            "reviewed web entries use bounded browser and site rules without query strings");
        check(!tabs.ToString().Contains("example.org") && tabs.Review.Contains("Window 2"),
            "only exact review exposes grouped URLs");
        check(BrowserProfiles.ValidRule("https://example.org/page") &&
            BrowserProfiles.Excluded("https://example.org/page",["https://example.org/page"]) &&
            !BrowserProfiles.Excluded("https://example.org/other",["https://example.org/page"]) &&
            !BrowserProfiles.ValidRule("https://example.org/page?secret"),
            "exact site exclusions reject queries and preserve unrelated paths");
        var detailed = new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Browser\chrome.exe") { Context = tabs };
        var snapshot = testStore.Save([detailed],now);
        check(testStore.Read(snapshot.Id,snapshot.SourceSha256)?.Targets.Single() == detailed,
            "protected app context round trips with the exact source");
        check(WorkspaceFiles.XmlEntries("<NotepadPlus><File filename=\"fixture.txt\" /></NotepadPlus>"u8.ToArray(),true).Single() == "fixture.txt",
            "Notepad++ state projects references without opening documents");
        // Seven ordinary, unique Windows paths leave less than one leaf of argument space.
        var deep = @"C:\" + string.Join('\\', Enumerable.Repeat(new string('d', 240), 4));
        var prefix = Enumerable.Range(0, 7).Select(i => deep + @"\file" + i + ".txt").ToArray();
        int remaining = 7000 - prefix.Sum(path => path.Length + 3);
        string LeafOfCost(int cost) => @"C:\" + new string('x', cost - 10) + ".txt";
        var exact = LeafOfCost(remaining);
        var over = LeafOfCost(remaining + 1);
        var longer = LeafOfCost(remaining + 8);
        string shortTail = @"C:\tail.txt";
        check(prefix.Concat([exact, over, longer, shortTail]).All(path=>WorkspaceFiles.Format("notepad++.exe",path)),
            "budget fixtures are valid, ordinary editor document paths");
        check(WorkspaceFiles.PackLocalResources(prefix.Append(exact)).Split('\n').SequenceEqual(prefix.Append(exact)),
            "a document that exactly fits the quoted argument budget is retained");
        check(WorkspaceFiles.PackLocalResources(prefix.Append(over)).Split('\n').SequenceEqual(prefix),
            "a document one character over the complete quoted budget is omitted");
        var packed = WorkspaceFiles.PackLocalResources(prefix.Concat([longer, shortTail]));
        check(packed.Split('\n').SequenceEqual(prefix.Append(shortTail)),
            "an oversized middle document does not hide later shorter documents");
        var editor = new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Fixture\notepad++.exe")
            { Context = new AppContextData(null,false,0,packed,0) };
        var savedEditor = testStore.Save([editor], now);
        check(testStore.Read(savedEditor.Id,savedEditor.SourceSha256)?.Targets.Single() == editor,
            "packed editor document context survives the existing capture/read validation");
        bool dtdRefused = false;
        try { _ = WorkspaceFiles.XmlEntries("<!DOCTYPE a [<!ELEMENT a ANY>]><a/>"u8.ToArray(),true); }
        catch (System.Xml.XmlException) { dtdRefused = true; }
        check(dtdRefused,"reject external or inline XML definitions");
        using var state = System.Text.Json.JsonDocument.Parse("{\"tabLayout\":[{\"startingDirectory\":\"safe\",\"commandline\":\"ignored\"}]}");
        check(WorkspaceFiles.StateEntries(state.RootElement,"windowsterminal.exe").SequenceEqual(["safe"]) &&
            !WorkspaceFiles.Format("windowsterminal.exe",@"C:\folder;command"),"terminal recovery reads no command lines");
        var media = WorkspaceFiles.Media("[RecentsMRL]\nlist=file:///C:/Video/test.mp4\ntimes=126000\n","test.mp4 - VLC media player");
        check(media == (@"C:\Video\test.mp4",126) &&
            WorkspaceFiles.Media("[RecentsMRL]\nlist=file:///C:/Video/test.mp4\ntimes=126000\n","other.mp4 - VLC media player").File.Length == 0,
            "VLC uses the matching local file and saved time, never an unrelated recent item");

        // Qt 5 QSettings::IniFormat serializes a QStringList by quoting items
        // with literal commas. Its escape and the URI's percent encoding differ.
        foreach (var entry in new[] { "\"file:///C:/Video/Act, Finale.mkv\"",
            "\"file:///C:/Video/Act,%20Finale.mkv\"", "file:///C:/Video/Act%2C%20Finale.mkv" })
        {
            string list = "[RecentsMRL]\nlist=file:///C:/Video/Other.mkv, " + entry +
                ", file:///C:/Video/After.mkv\n";
            string timed = list + "times=-1, 126000, 97000\n";
            check(WorkspaceFiles.Media(list, "Act, Finale.mkv - VLC media player") == (@"C:\Video\Act, Finale.mkv",0)
                && WorkspaceFiles.Media(timed, "Act, Finale.mkv - VLC media player") == (@"C:\Video\Act, Finale.mkv",126)
                && WorkspaceFiles.Media(timed, "After.mkv - VLC media player") == (@"C:\Video\After.mkv",97),
                "quoted and encoded commas preserve the media name and subsequent time index");
        }
        foreach (string bad in new[] { "\"file:///C:/Video/Act, Finale.mkv", "\"file:///C:/Video/Act, Finale.mkv\"junk" })
        {
            string list = "[RecentsMRL]\nlist=file:///C:/Video/Other.mkv, " + bad + "\ntimes=97000, 126000\n";
            check(WorkspaceFiles.Media(list, "Other.mkv - VLC media player") == ("",0),
                "malformed Qt lists never assign an uncertain item or time");
        }

        const string escapedMedia = "[RecentsMRL]\nlist=file:///C:/Video/First\\, part.mkv, file:///C:/Video/After.mkv\ntimes=111000, 222000, 333000\n";
        check(WorkspaceFiles.Media(escapedMedia, "After.mkv - VLC media player") == (@"C:\Video\After.mkv",222)
            && WorkspaceFiles.Media(escapedMedia, "First part.mkv - VLC media player") == ("",0),
            "unquoted Qt escape consumes a delimiter without shifting the next valid media time");
        const string malformedMedia = "[RecentsMRL]\nlist=file:///C:/Video/Before.mkv, file:///C:/Video/Broken\\\ntimes=126000, 97000\n";
        check(WorkspaceFiles.Media(malformedMedia, "Before.mkv - VLC media player") == ("",0),
            "an unfinished Qt escape must not assign times from a possibly continued media list");
        const string quotedTimes = "[RecentsMRL]\nlist=file:///C:/Video/A.mkv, file:///C:/Video/B.mkv, file:///C:/Video/C.mkv\ntimes=\"1, 126000\", 97000\n";
        check(WorkspaceFiles.Media(quotedTimes, "A.mkv - VLC media player") == (@"C:\Video\A.mkv",0)
            && WorkspaceFiles.Media(quotedTimes, "B.mkv - VLC media player") == (@"C:\Video\B.mkv",97)
            && WorkspaceFiles.Media(quotedTimes, "C.mkv - VLC media player") == (@"C:\Video\C.mkv",0),
            "a quoted invalid timestamp occupies one slot instead of shifting subsequent times");
        const string malformedTimes = "[RecentsMRL]\nlist=file:///C:/Video/A.mkv, file:///C:/Video/B.mkv\ntimes=126000, \"97000\n";
        check(WorkspaceFiles.Media(malformedTimes, "A.mkv - VLC media player") == (@"C:\Video\A.mkv",0),
            "malformed time-list structure withholds position but retains the unambiguous media");
        const string leafPreferred = "[RecentsMRL]\nlist=file:///C:/Other/Clip.mp4.mkv, file:///C:/Video/Clip.mp4\ntimes=111000, 222000\n";
        check(WorkspaceFiles.Media(leafPreferred, "Clip.mp4 - VLC media player") == (@"C:\Video\Clip.mp4",222),
            "exact leaf beats a different file's extensionless title");
        const string duplicateLeaves = "[RecentsMRL]\nlist=file:///C:/Other/Clip.mp4, file:///C:/Video/Clip.mp4\ntimes=111000, 222000\n";
        check(WorkspaceFiles.Media(duplicateLeaves, "Clip.mp4 - VLC media player") == ("",0),
            "two equally matching distinct paths are ambiguous even if they share a leaf");
        const string duplicateStems = "[RecentsMRL]\nlist=file:///C:/Other/Clip.mp4, file:///C:/Video/Clip.mkv\ntimes=111000, 222000\n";
        check(WorkspaceFiles.Media(duplicateStems, "Clip - VLC media player") == ("",0),
            "two equally matching distinct paths are ambiguous when only the stem is known");
        const string duplicatePaths = "[RecentsMRL]\nlist=file:///C:/Video/Clip.mp4, file:///C:/Video/Cl%69p.mp4\ntimes=111000, 222000\n";
        check(WorkspaceFiles.Media(duplicatePaths, "Clip.mp4 - VLC media player") == (@"C:\Video\Clip.mp4",0),
            "a uniquely identified path stays recoverable but conflicting duplicate times do not seed it");

        // A recent media time is not a live position. Only a supported on-disk
        // Always setting allows seeding an estimate, not proof of a live position.
        var sample = new VlcSample(8,12,media.File,media.Seconds,0,1000,0);
        foreach (var (major, config, expected) in new[]
        {
            (3, "[qt]\r\nqt-continue=2\r\n", 126),
            (3, "qt-continue=2", 0),
            (3, "qt-continue=2\r", 0),
            (3, "qt-continue=2\nqt-continue=2", 0),
            (3, "qt-continue=2\n[other]", 126),
            (3, "qt-continue=1\n", 0),
            (3, "qt-continue=0\n", 0),
            (3, "#qt-continue=2\n", 0),
            (3, "qt-continue-playback=2\n", 0),
            (3, "qt-continue=2\nqt-continue=1\n", 0),
            (3, "\uFEFFqt-continue=0\nqt-continue=2\n", 126),
            (3, "qt-continue=2\nqt-continue=oops\n", 0),
            (3, " qt-continue=2\n", 0),
            (4, "qt-continue=2\n", 0),
            (0, "qt-continue=2\n", 0),
        })
        {
            int seconds = VlcPlayback.Estimate(null, sample, VlcPlayback.QtAlwaysResumes(major, config));
            check(seconds == expected && media.File == @"C:\Video\test.mp4",
                "VLC Qt mode preserves file capture but seeds only an estimate under the known Always setting");
        }
        if (OperatingSystem.IsWindows())
            RunWindowsVlcProjection(scratch, check);

        var anchor=new VlcSample(8,12,"clip",126,500,2000,126);
        var playing=anchor with {Tick=182000,CpuMs=1250};
        check(VlcPlayback.Estimate(anchor,playing,true)==306 &&
            VlcPlayback.Estimate(anchor,playing with {CpuMs=504},true)==126 &&
            VlcPlayback.Estimate(anchor,playing with {Saved=70},true)==70 &&
            VlcPlayback.Estimate(anchor,playing with {Start=99},true)==126 &&
            VlcPlayback.Estimate(null,playing,false)==0 &&
            VlcPlayback.Estimate(anchor,playing with {Tick=8000000},true)==126,
            "VLC advances from an observed anchor, holds on pause and rejects stale timing or process reuse");
        check(WorkspaceFiles.Media("[RecentsMRL]\n1\\size=1\n1\\1=file:///C:/Video/test.mp4\n","test.mp4 - VLC media player").File==@"C:\Video\test.mp4",
            "VLC numbered recent items supported");
        var changed=snapshot with {Targets=[detailed with {Context=tabs with {Resources="0\thttps://example.org/two"}}]};
        var comparison=DesktopComparison.Compare(snapshot,changed);
        check(comparison.Added.Length==0 && comparison.Removed.SequenceEqual(["Tab · https://example.org/page"]),
            "compare tabs by address while ignoring changes to group numbering");
        // A capture already keys local target paths without case. Compare them
        // using that recorded identity policy, not a guess about live files.
        // URL paths remain case-sensitive and are distinct from Windows paths.
        var code = new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Tools\Code.exe")
        {
            Context = new AppContextData(null,false,0,@"C:\Projects\Alpha.code-workspace",0)
        };
        var comparisonFolder = new LocalCaptureTarget(LocalCaptureTargetKind.Folder,@"C:\Projects\Work");
        var oldNames = snapshot with {Targets=[detailed,code,comparisonFolder]};
        var newNames = oldNames with {Targets=[
            detailed with {Path=@"c:\browser\CHROME.EXE",Context=tabs with {Resources="9\thttps://example.org/page\n0\thttps://example.org/two"}},
            code with {Path=@"c:\tools\CODE.EXE",Context=code.Context! with {Resources=@"c:\projects\ALPHA.code-workspace"}},
            comparisonFolder with {Path=@"c:\projects\WORK"}
        ]};
        var recased=DesktopComparison.Compare(oldNames,newNames);
        check(recased.Added.Length==0 && recased.Removed.Length==0,
            "captured local app, file and folder recasing plus tab regrouping are not additions/removals");
        var changedUrl=newNames with {Targets=[
            newNames.Targets[0] with {Context=tabs with {Resources="9\thttps://example.org/Page\n0\thttps://example.org/two"}},
            newNames.Targets[1],newNames.Targets[2]
        ]};
        var pages=DesktopComparison.Compare(oldNames,changedUrl);
        check(pages.Added.SequenceEqual(["Tab · https://example.org/Page"]) &&
              pages.Removed.SequenceEqual(["Tab · https://example.org/page"]),
            "Windows path identity comparison never folds the case of URL paths");
        var realChange = newNames with {Targets=[
            newNames.Targets[0],newNames.Targets[1] with {Path=@"D:\New\Code.exe",Context=code.Context! with {Resources=@"D:\New\Beta.code-workspace"}},
            newNames.Targets[2] with {Path=@"D:\New\Work"}
        ]};
        var changedNames = DesktopComparison.Compare(oldNames,realChange);
        check(changedNames.Added.ToHashSet(StringComparer.Ordinal).SetEquals([
            @"App · D:\New\Code.exe",@"File · D:\New\Beta.code-workspace",@"Folder · D:\New\Work"]) &&
            changedNames.Removed.ToHashSet(StringComparer.Ordinal).SetEquals([
            @"App · C:\Tools\Code.exe",@"File · C:\Projects\Alpha.code-workspace",@"Folder · C:\Projects\Work"]) &&
            changedNames.Added.Length==3 && changedNames.Removed.Length==3,
            "real different app/file/folder paths remain distinct and original display spelling is kept");
        var exchange = new LocalCaptureStore.Exchange(1,
            [new LocalCaptureStore.ExchangeEntry(now,[detailed],new DesktopAnnotation(true,"Saved project","Project note"),original)],
            ["private.exe"],["private.test"]);
        var password = Guid.NewGuid().ToString("N");
        var encrypted = LocalCaptureStore.Encode(exchange,password);
        var decoded = LocalCaptureStore.Decode(encrypted,password);
        check(decoded.Count == 1 && decoded.Transfer.Entries.Single().EnvironmentInfo==original && decoded.Transfer.Entries.Single().Targets.Single() == detailed &&
            decoded.Transfer.Entries.Single().Note?.Pinned == true && decoded.Rules == 2 &&
            !System.Text.Encoding.UTF8.GetString(encrypted).Contains("Project note"),
            "password-protected kit round trip restores context, notes, pins and exclusions");
        bool wrong = false;
        try { _ = LocalCaptureStore.Decode(encrypted,password+"x"); }
        catch (System.Security.Cryptography.CryptographicException) { wrong = true; }
        check(wrong,"wrong recovery password is rejected");
        encrypted[^1] ^= 1;
        bool damaged = false;
        try { _ = LocalCaptureStore.Decode(encrypted,password); }
        catch (System.Security.Cryptography.CryptographicException) { damaged = true; }
        check(damaged,"modified ciphertext cannot pass import review");
        var plain = LocalCaptureStore.Encode(exchange,null);
        check(LocalCaptureStore.Decode(plain,null).Transfer.Entries.Single().Note?.Workspace == "Saved project",
            "explicit JSON transfer preserves workspace name");
        var injected = exchange with { Entries = [new LocalCaptureStore.ExchangeEntry(now,
            [new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Local\..\outside.exe")],null)] };
        bool invalidImport = false;
        try { _ = LocalCaptureStore.Decode(LocalCaptureStore.Encode(injected,null),null); }
        catch (InvalidDataException) { invalidImport = true; }
        check(invalidImport,"reject malformed import before writing any files");

        foreach (var count in new[] { 1, 2, 3, 150 })
            check(!DesktopTestEntry.AcceptsArguments(count),
                "an explicit argument cannot silently enter the private desktop test");
        check(DesktopTestEntry.AcceptsArguments(0), "plain native invocation opens the desktop test");
    }
}
