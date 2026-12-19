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
}
