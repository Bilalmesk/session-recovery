using SessionRecovery.Core;

internal static class DesktopPreferencesContracts
{
    internal static void Run(string parent, Action<bool, string> check)
    {
        CheckBackgroundPause(parent, check);
        CheckBackgroundCaptureLease(parent, check);
        BackgroundProtectionInstalledLab.RunIfRequested(check);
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
            [new(LocalCaptureTargetKind.Folder, "A"), new(LocalCaptureTargetKind.Application, "B")],
            [new(LocalCaptureTargetKind.Folder, "a"), new(LocalCaptureTargetKind.Folder, "C")],
            target => target.Path == "A", default);
        check(drill == new DesktopDrill(2, 1, 1, 1), "No-launch drill distinguishes changed and unavailable items");
        check(DesktopDrill.Probe([], null, _ => false, default).Added is null, "No comparison without a prior record");
        string root = Path.Combine(parent, "isolated-preferences");
        static byte[] Copy(byte[] value) => value.ToArray();
        var store = new DesktopPreferenceStore(root, Copy, Copy);
        var original = store.Read();
        check(original.Revision == 0 && !Directory.Exists(root), "Fresh preferences read creates no files");
        var id = Guid.NewGuid();
        var key = DesktopPreferences.Key(id, new string('a', 64));
        var item = new DesktopAnnotation(true, "Reports", "مشروع");
        var first = original.Edit(2, key, item);
        store.Write(first);
        var restored = store.Read();
        check(restored.Items[key] == item && restored.Theme == 2 &&
            !restored.Items.ContainsKey(DesktopPreferences.Key(id, new string('b', 64))),
            "Protected profile round trip and digest binding");
        bool stale = false;
        try { store.Write(first); }
        catch (IOException) { stale = true; }
        check(stale && store.Read().Revision == 1, "Stale settings cannot replace newer data");
        bool collision = false;
        try { restored.Edit(1, DesktopPreferences.Key(Guid.NewGuid(), new string('F', 64)), item with { Workspace = "reports" }); }
        catch (InvalidDataException) { collision = true; }
        check(collision, "No ambiguous workspace names");
        store.Write(restored.Edit(1, key, new DesktopAnnotation(false, "", "")));
        check(store.Read().Items.Count == 0 && Directory.GetFiles(root).Length == 2, "Clearing a label preserves the prior file");
        bool rejected = false;
        try { new DesktopPreferenceStore(root, Copy, _ => null).Read(); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Unreadable preferences cannot become an empty profile");
    }

    private static void CheckBackgroundPause(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "background-pause"), other = Path.Combine(parent, "independent-profile");
        static DesktopPreferenceStore Open(string path) => new(path, bytes => bytes.ToArray(), bytes => bytes.ToArray());
        var store = Open(root);
        var lease = new FileCheckpointWriteLease(Path.Combine(parent, "pause-captures"));
        var now = DateTimeOffset.UnixEpoch;
        DesktopProtection Request(bool pause) => BackgroundProtectionPause.Set(store, lease, pause, now);
        var initial = store.Read().Edit(2, null, null) with { Protection = new() { Enabled = true, ProtectAfterExit = true, Minutes = 60 } };
        store.Write(initial);
        check(Request(true).PauseUntil == DateTimeOffset.MaxValue && Open(root).Read().Protection.Paused(now.AddYears(1)),
            "Background pause survives restart and is visible to Studio");
        check(!Open(other).Read().Protection.Paused(now) && !Directory.Exists(other), "A separate profile is unaffected");
        Request(true);
        check(store.Read().Revision == initial.Revision + 1, "Repeating Pause does not resume or write a new revision");
        var first = store.Read();
        store.Write(first.Edit(1, null, null) with { Palette = 3, Protection = first.Protection with { PauseUntil = now.AddHours(1) } });
        check(Request(true).PauseUntil == now.AddHours(1) && !Open(root).Read().Protection.Paused(now.AddHours(1)),
            "An already active timed pause is not extended");
        using (lease.TryAcquire() ?? throw new IOException("Fixture writer unavailable"))
        {
            bool busy = false; try { Request(false); } catch (IOException) { busy = true; }
            check(busy && Open(root).Read().Protection.Paused(now), "Busy writer cannot silently resume protection");
        }
        bool denied = false;
        var deniedStore = new DesktopPreferenceStore(root, _ => throw new IOException("Synthetic storage failure"), bytes => bytes.ToArray());
        try { BackgroundProtectionPause.Set(deniedStore, lease, false, now); } catch (IOException) { denied = true; }
        check(denied && Open(root).Read().Protection.Paused(now), "A failed write cannot report a successful Resume");
        Request(false);
        var resumed = Open(root).Read();
        check(resumed.Protection.PauseUntil == null && resumed.Theme == 1 && resumed.Palette == 3 && resumed.Protection.Minutes == 60,
            "Resume persists without discarding newer unrelated preferences");
        Request(false);
        check(store.Read().Revision == resumed.Revision, "Repeating Resume does not pause or change the revision");
        using var exit = new EventWaitHandle(false, EventResetMode.ManualReset);
        var pausedWorker = resumed.Protection with { PauseUntil = DateTimeOffset.MaxValue };
        check(!BackgroundProtectionPause.StopIfOptedOut(pausedWorker, exit) && !exit.WaitOne(0),
            "A paused, opted-in worker does not request orderly shutdown");
        foreach (var disabled in new[] { pausedWorker with { Enabled = false }, pausedWorker with { ProtectAfterExit = false } })
        {
            var current = store.Read();
            // A second writer takes the same lease and publishes the opt-out while the worker is paused.
            using (lease.TryAcquire() ?? throw new IOException("Fixture writer unavailable"))
                Open(root).Write(current.Edit(current.Theme, null, null) with { Protection = disabled });
            exit.Reset();
            check(BackgroundProtectionPause.StopIfOptedOut(store.Read().Protection, exit) && exit.WaitOne(0),
                "A preference-driven opt-out signals the same orderly shutdown used by Stop");
        }
        foreach (bool idle in new[] { true, false })
        {
            var environment = resumed.Protection with { PauseIdle = idle, PauseFullscreen = !idle };
            var remote = environment;
            int reads = 0, suppressions = 0;
            var monitor = new BackgroundPolicyMonitor(() => { reads++; return remote; }, p => {
                suppressions++;
                return idle ? p.PauseIdle : p.PauseFullscreen;
            });
            exit.Reset();
            for (int second = 1; second <= 59; second++)
            {
                if (second == 31) remote = remote with { ProtectAfterExit = false };
                check(!monitor.AllowsCapture(TimeSpan.FromSeconds(second), now, ref environment, false, exit)
                    && !exit.WaitOne(0), "Idle/fullscreen suppress capture without retiring an opted-in worker early");
            }
            check(reads == 1 && suppressions == 59, "Environmental suppression cannot force per-tick preference reads");
            check(!monitor.AllowsCapture(TimeSpan.FromSeconds(60), now, ref environment, false, exit)
                && reads == 2 && exit.WaitOne(0) && suppressions == 59,
                "Opt-out retires even a continuously idle or fullscreen worker before checking capture conditions");
        }
        foreach (var disabled in new[] { resumed.Protection with { Enabled = false }, resumed.Protection with { ProtectAfterExit = false } })
        {
            var current = store.Read(); store.Write(current.Edit(current.Theme, null, null) with { Protection = disabled });
            int revision = store.Read().Revision;
            var policy = Request(true);
            check((!policy.Enabled || !policy.ProtectAfterExit) && !policy.Paused(now) && store.Read().Revision == revision,
                "A background action does not re-enable protection or change an opted-out profile");
        }
    }

    private static void CheckBackgroundCaptureLease(string parent, Action<bool, string> check)
    {
        var root = Path.Combine(parent, "background-capture-authorization");
        static byte[] Copy(byte[] bytes) => bytes.ToArray();
        var prefs = new DesktopPreferenceStore(Path.Combine(root, "prefs"), Copy, Copy);
        var writers = new FileCheckpointWriteLease(Path.Combine(root, "captures"));
        var initial = prefs.Read().Edit(0, null, null) with { Protection = new() {
            Enabled = true, ProtectAfterExit = true, HibernateGuard = true, BeforeRestore = true } };
        prefs.Write(initial);
        var observedByWorker = prefs.Read();
        using (writers.TryAcquire() ?? throw new IOException("Fixture writer unavailable"))
        {
            var peer = new DesktopPreferenceStore(Path.Combine(root, "prefs"), Copy, Copy);
            peer.Write(initial.Edit(0, null, null) with { Protection = initial.Protection with { ProtectAfterExit = false } });
            var busy = LocalCaptureStore.BeginProtection(writers, prefs, false, false, true, default);
            using (busy.Lease) check(busy.Result == CheckpointResult.LeaseBusy, "A competing preference writer is not bypassed");
        }
        check(observedByWorker.Protection.ProtectAfterExit, "Worker had observed the old opt-in policy before publication");
        void Probe(bool safety, bool hibernate, bool background, CheckpointResult expected, string label)
        {
            var permission = LocalCaptureStore.BeginProtection(writers, prefs, safety, hibernate, background, default);
            using (permission.Lease)
            {
                check(permission.Result == expected && (permission.Lease is not null) == (expected == CheckpointResult.None), label);
                if (permission.Lease is not null)
                    using (var second = writers.TryAcquire()) check(second is null, "Protection keeps the same authorization lease for capture");
            }
        }
        Probe(false, false, true, CheckpointResult.Blocked, "Committed opt-out blocks an already scheduled background capture");
        Probe(false, true, true, CheckpointResult.Blocked, "Committed opt-out also blocks background automatic hibernate capture");
        Probe(false, false, false, CheckpointResult.None, "Foreground Studio periodic capture is independent of after-exit opt-out");
        Probe(false, true, false, CheckpointResult.None, "Foreground Studio hibernate behavior is unchanged");
        Probe(true, false, false, CheckpointResult.None, "Foreground pre-restore safety checkpoint behavior is unchanged");
        var current = prefs.Read();
        prefs.Write(current.Edit(0, null, null) with { Protection = current.Protection with { ProtectAfterExit = true, PauseUntil = DateTimeOffset.MaxValue } });
        Probe(false, true, true, CheckpointResult.Blocked, "A paused background worker cannot take an automatic hibernate capture");
        Probe(false, false, true, CheckpointResult.Blocked, "A paused background worker cannot take periodic capture");
        current = prefs.Read();
        prefs.Write(current.Edit(0, null, null) with { Protection = current.Protection with { PauseUntil = null } });
        Probe(false, false, true, CheckpointResult.None, "An opted-in, unpaused background worker can take periodic capture");
        Probe(false, true, true, CheckpointResult.None, "An opted-in, unpaused background worker can take automatic hibernate capture");
    }

}
