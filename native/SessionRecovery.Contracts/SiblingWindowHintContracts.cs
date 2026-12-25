using System.Text.Json;
using SessionRecovery.Core;

internal static class SiblingWindowHintContracts
{
    internal static void Run(Action<bool,string> check)
    {
        const string editor = @"C:\Fixture\Editor.exe", other = @"D:\Fixture\Editor.exe";
        const uint pid = 101;
        var source = new LocalCaptureTarget(LocalCaptureTargetKind.Application,editor) {
            Context = new AppContextData(new(50,40,800,600,false),false,0,"",0) };
        var otherSource = new LocalCaptureTarget(LocalCaptureTargetKind.Application,other) {
            Context = source.Context };
        var windows = new SiblingWindowHints();
        var prefs=DesktopPreferences.Fresh();
        windows.Track(source,1,pid,prefs,(_,_,_)=>true);
        windows.Track(otherSource,7,202,prefs,(_,_,_)=>true);
        windows.AddIfTracked(editor,44,477); // Separate process, potentially different launch arguments.
        windows.AddIfTracked(editor.ToLowerInvariant(),2,pid);
        windows.AddIfTracked(editor,3,pid);
        windows.AddIfTracked(@"C:\Fixture\Excluded.exe",8,pid);
        var seen = new List<nint>();
        bool Synthetic(nint hwnd,uint owner,string image)
        {
            seen.Add(hwnd);
            return hwnd == 2 && owner == pid && image.Equals(editor,StringComparison.OrdinalIgnoreCase) &&
                WindowRecovery.HasMarker("* synthetic-unsaved-marker");
        }
        var completed=new List<LocalCaptureTarget> {source};
        LocalCaptureTarget? thumbnailTarget=null;
        nint thumbnailWindow=0;
        uint thumbnailPid=0;
        windows.Complete(completed,[(0,1,pid)],Synthetic,
            (t,w,p)=>(thumbnailTarget,thumbnailWindow,thumbnailPid)=(t,w,p),default);
        var result=completed.Single();
        check(ReferenceEquals(result,thumbnailTarget) && thumbnailWindow==1 && thumbnailPid==pid,
            "one final target retains its thumbnail from the first reviewed window, not the dirty sibling");
        check(result.Context == (source.Context! with { Unsaved = true }) && seen.SequenceEqual(new nint[]{1,2}),
            "a dirty second window from the same process sets only the hint; short-circuit after a match");
        check(!JsonSerializer.Serialize(result).Contains("synthetic-unsaved-marker",StringComparison.Ordinal) &&
            result.Kind == source.Kind && result.Path == source.Path, "no raw caption or extra restore target");
        check(ReferenceEquals(windows.Apply(otherSource,Synthetic,default),otherSource) && seen[^1] == 7,
            "identical executable leaf in another directory does not borrow the hint");
        seen.Clear();
        var untracked = source with { Path=@"C:\Fixture\Excluded.exe" };
        check(ReferenceEquals(windows.Apply(untracked,Synthetic,default),untracked) && seen.Count == 0,
            "untracked paths do not become tracked by a later window");

        foreach (var (candidate,enable) in new[] { (source,false),
            (source with { Path=@"C:\Fixture\chrome.exe" },true),
            (source with { Path=@"C:\Fixture\Excluded.exe" },true), (source with {Kind=LocalCaptureTargetKind.Folder},true) })
        {
            var noTitles=new SiblingWindowHints();
            var settings=prefs with {Exclusions=["Excluded.exe"],Protection=prefs.Protection with { Unsaved=enable }};
            int pins=0;
            noTitles.Track(candidate,1,pid,settings,(_,_,_)=>{++pins;return true;});
            noTitles.AddIfTracked(candidate.Path,2,pid);
            check(ReferenceEquals(noTitles.Apply(candidate,Synthetic,default),candidate) && seen.Count==0 && pins==0,
                "disabled hints, browser, excluded/no-context app and folder do not probe captions");
        }

        var deniedGroup=new SiblingWindowHints();
        deniedGroup.Track(source,1,pid,prefs,(_,_,_)=>false);
        deniedGroup.AddIfTracked(editor,2,pid);
        check(ReferenceEquals(deniedGroup.Apply(source,Synthetic,default),source) && seen.Count==0,
            "failed first process pin cannot be revived by any later window with the same PID or arguments");
        var separate=new SiblingWindowHints();
        separate.Track(source,1,pid,prefs,(_,_,_)=>true);
        separate.AddIfTracked(editor,5,477);
        check(ReferenceEquals(separate.Apply(source,(hwnd,_,_)=>{seen.Add(hwnd);return hwnd==5;},default),source)
            && seen.SequenceEqual(new nint[]{1}),"same exe with a different process (and potentially different arguments) is not attributed to the opener");
        seen.Clear();
        int reads=0;
        foreach (var ownership in new[] { (4,2,editor), (1,3,editor), (1,2,other) })
        {
            // Synthetic adapter: null represents the native verified-session/SID check refusing access.
            string? verified=ownership.Item1==1 && ownership.Item2==2 ? ownership.Item3 : null;
            check(!SiblingWindowHints.ReadVerified(editor,verified,()=>true,()=>{++reads;return true;}),
                "foreign account/session or mismatched image cannot authorize a title hint");
        }
        check(!SiblingWindowHints.ReadVerified(editor,editor,()=>false,()=>{++reads;return true;}) && reads==0,
            "a vanished or replaced window is not read");
        int observations=0;
        check(!SiblingWindowHints.ReadVerified(editor,editor,()=>++observations==1,()=>{++reads;return true;})
            && reads==1 && observations==2,"discard a positive marker if window identity changes during the read");
        check(!SiblingWindowHints.ReadVerified(editor,editor,()=>true,()=>false),"empty/unmarked caption is not evidence");
        check(!SiblingWindowHints.CompleteMarker(new string('x',1022)+"*") &&
            SiblingWindowHints.CompleteMarker(new string('x',1021)+"*") &&
            !SiblingWindowHints.CompleteMarker(""),"a full/truncated native title buffer is not a verified trailing marker");
        var cancelled = new CancellationToken(canceled:true);
        bool stopped=false;
        try { windows.Apply(source,Synthetic,cancelled); }
        catch(OperationCanceledException) { stopped=true; }
        check(stopped && seen.Count==0,"cancellation precedes even the first title probe");
    }
}
