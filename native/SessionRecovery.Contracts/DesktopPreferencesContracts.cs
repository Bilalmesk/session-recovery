using SessionRecovery.Core;

internal static class DesktopPreferencesContracts
{
    internal static void Run(string parent, Action<bool, string> check)
    {
        var limits=new DesktopTuning { LaunchOrder="brave.exe, 3\r\nnotepad.exe", IdleMinutes=10,KeepDays=3 };
        check(limits.IsValid() && limits.RuleFor(new(0,ApprovedRestoreKind.Application,@"C:\Browser\Brave.exe"))==(0,3)
            && limits.RuleFor(new(1,ApprovedRestoreKind.Folder,@"C:\brave.exe"))==(int.MaxValue,0),"Launch order only matches approved applications");
        check(!(limits with {LaunchOrder="a.exe\nA.exe"}).IsValid() && !(limits with {LaunchOrder="a.exe, 16"}).IsValid()
            && !(limits with {LaunchOrder=@"C:\test.exe"}).IsValid(),"Reject repeated, out of range and path-based timing rules");
        check(new DesktopProtection {Minutes=240,Tuning=limits}.Valid && !new DesktopProtection {Minutes=240,Tuning=limits with { FreeMiB=-1 }}.Valid,"Extended protection controls");
        byte[] text=System.Text.Encoding.UTF8.GetBytes(new string('x',8000));
        var packed=LocalCaptureStore.Pack(text);
        check(packed.Length<text.Length && LocalCaptureStore.Unpack(packed).SequenceEqual(text),"Compressed record round trip");
        check(ReferenceEquals(LocalCaptureStore.Unpack(text),text),"Existing records remain readable");
        var drill = DesktopDrill.Probe(
            [new(LocalCaptureTargetKind.Folder, @"C:\A"), new(LocalCaptureTargetKind.Application, @"C:\B.exe")],
            [new(LocalCaptureTargetKind.Folder, @"C:\a"), new(LocalCaptureTargetKind.Folder, @"C:\C")],
            target => target.Path == @"C:\A", default);
        check(drill == new DesktopDrill(2, 1, 1, 1), "No-launch drill distinguishes changed and unavailable items");
        check(DesktopDrill.Probe([], null, _ => false, default).Added is null, "No comparison without a prior record");
        // An existing local path is not necessarily eligible for restore.
        var ordinary = new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Apps\Editor.exe");
        var absent = new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"D:\Unavailable");
        var probes = new List<LocalCaptureTarget>();
        var restricted = DesktopDrill.Probe(
            [ordinary, absent,
             new(LocalCaptureTargetKind.Application, @"C:\Apps\CMD.EXE"),
             new(LocalCaptureTargetKind.Application, @"C:\Apps\WindowsTerminal.exe"),
             new(LocalCaptureTargetKind.Folder, @"C:\Work,Projects"),
             new(LocalCaptureTargetKind.Folder, @"C:\Work;Projects"),
             new(LocalCaptureTargetKind.Folder, @"D:\"),
             new(LocalCaptureTargetKind.Application, "C:\\Apps\\Name\u202E.exe")],
            null, target => { probes.Add(target); return target != absent; }, default);
        check(restricted.Available == 1 && probes.SequenceEqual([ordinary, absent]) &&
            restricted.PolicyBlocked == 6 && restricted.Unverified == 1,
            "No-launch drill withholds restore-denied paths before testing existence");
        const string prefix = @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_";
        const string terminal = prefix + @"1.24.1.0_x64__8wekyb3d8bbwe\WindowsTerminal.exe";
        var packaged = new LocalCaptureTarget(LocalCaptureTargetKind.Application, terminal)
            { Context = new(null,false,0,@"C:\Projects",0) };
        probes.Clear();
        var terminalReport = DesktopDrill.Probe(
            [packaged, packaged with { Context = null },
             packaged with { Context = new(null,false,0,"",0) },
             packaged with { Path = terminal.Replace("WindowsTerminal_", "WindowsTerminalPreview_") },
             packaged with { Path = terminal.Replace(@"C:\Program Files", @"D:\Other") },
             packaged with { Path = terminal.Replace("8wekyb3d8bbwe", "anypublisher") },
             packaged with { Path = terminal.Replace("\\WindowsTerminal.exe", "\\More\\WindowsTerminal.exe") }],
            [ordinary], target => { probes.Add(target); return true; }, default, prefix);
        check(probes.SequenceEqual([packaged]) && terminalReport.Available == 1 &&
            terminalReport.PolicyBlocked == 6 && terminalReport.Unverified == 0 &&
            terminalReport.Added == 5 && terminalReport.Removed == 1,
            "Drill retains only the existing reviewed packaged Terminal exception and independent comparison");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool drillCancelled = false;
        try { DesktopDrill.Probe([ordinary], null, _ => throw new Exception("Must not probe after cancellation"), cancelled.Token); }
        catch (OperationCanceledException) { drillCancelled = true; }
        check(drillCancelled, "Cancelled drill does not touch a target");
        if (!OperatingSystem.IsWindows())
        {
            // Exercise the actual no-launch entry point with protected fixture
            // bytes. A Unix host cannot verify the saved Windows local paths.
            var fixtureStore = new LocalCaptureStore(Path.Combine(parent,"isolated-drill"), bytes => bytes.ToArray(),
                bytes => bytes.ToArray());
            var fixture = fixtureStore.Save([ordinary, new(LocalCaptureTargetKind.Folder,@"D:\"),
                new(LocalCaptureTargetKind.Application,@"C:\Apps\cmd.exe")], DateTimeOffset.UtcNow);
            var before = fixtureStore.List().Single().SourceSha256;
            var realDrill = DesktopDrill.Evaluate(fixtureStore,fixture.Id,fixture.SourceSha256,null,null,default);
            check(realDrill.Checked == 3 && realDrill.Available == 0 && realDrill.PolicyBlocked == 2 &&
                realDrill.Unverified == 1 && fixtureStore.List().Single().SourceSha256 == before,
                "No-launch Evaluate uses policy on the real saved fixture without publishing or changing it");
        }
        string root = Path.Combine(parent, "isolated-preferences");
        static byte[] Copy(byte[] value) => value.ToArray();
        var store = new DesktopPreferenceStore(root, Copy, Copy);
        var original = store.Read();
        check(original.Revision == 0 && !Directory.Exists(root), "Fresh preferences read creates no files");
        var id = Guid.NewGuid();
        var key = DesktopPreferences.Key(id, new string('a', 64));
        var item = new DesktopAnnotation(true, "Reports", "مشروع");
        var first = original.Edit(2, key, item);
        store.VerifyWriteCandidate(first);
        check(!Directory.Exists(root),"current preference candidate preflight creates no files");
        bool invalidCandidate=false;
        try { store.VerifyWriteCandidate(first with {Protection=first.Protection with {Minutes=0}}); }
        catch(InvalidDataException) { invalidCandidate=true; }
        check(invalidCandidate && !Directory.Exists(root),"invalid startup-associated protection candidate fails before side effects");
        store.Write(first);
        byte[] firstBytes=File.ReadAllBytes(Directory.GetFiles(root).Single());
        bool stalePreflight=false;
        try { store.VerifyWriteCandidate(first); } catch(StaleDesktopPreferencesException) { stalePreflight=true; }
        check(stalePreflight && Directory.GetFiles(root).Length==1 &&
            File.ReadAllBytes(Directory.GetFiles(root).Single()).SequenceEqual(firstBytes),
            "stale preference preflight is typed and preserves the exact saved revision");
        var restored = store.Read();
        check(restored.Items[key] == item && restored.Theme == 2 &&
            !restored.Items.ContainsKey(DesktopPreferences.Key(id, new string('b', 64))),
            "Protected profile round trip and digest binding");
        bool stale = false;
        try { store.Write(first); }
        catch (StaleDesktopPreferencesException) { stale = true; }
        check(stale && store.Read().Revision == 1, "Stale settings cannot replace newer data even after a prior successful preflight");
        bool collision = false;
        try { restored.Edit(1, DesktopPreferences.Key(Guid.NewGuid(), new string('F', 64)), item with { Workspace = "reports" }); }
        catch (InvalidDataException) { collision = true; }
        check(collision, "No ambiguous workspace names");
        store.Write(restored.Edit(1, key, new DesktopAnnotation(false, "", "")));
        check(store.Read().Items.Count == 0 && Directory.GetFiles(root).Length == 2, "Clearing a label preserves the prior file");
        var reopened=new DesktopPreferenceStore(root,Copy,Copy).Read();
        var current=reopened.Edit(reopened.Theme,null,null);
        store.VerifyWriteCandidate(current);
        check(reopened.Revision==2 && reopened.Theme==1 && current.Revision==3 &&
            Directory.GetFiles(root).Length==2,"reopening reads the latest protected revision and permits a current no-write preflight");
        bool unreadablePreflight=false;
        try { new DesktopPreferenceStore(root,Copy,_=>null).VerifyWriteCandidate(current); }
        catch(InvalidDataException) { unreadablePreflight=true; }
        check(unreadablePreflight && Directory.GetFiles(root).Length==2,
            "unreadable protected revision cannot become a writable empty profile");

        bool rejected = false;
        try { new DesktopPreferenceStore(root, Copy, _ => null).Read(); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Unreadable preferences cannot become an empty profile");
    }
}
