using System.Diagnostics;
using System.IO;
using System.Windows.Automation;

internal static partial class HostedFinishSmoke
{
    private static void PublisherApps(Process studio,Func<string,AutomationElement?> find,Action<string> click)
    {
        RequireDesktopLab();
        void Mark(string stage,int n)
        {
            var line=$"W02 {stage} {n}";
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"..","results","publisher.txt"),line+Environment.NewLine);
            Console.WriteLine(line);
        }
        var targets=new List<string>();
        foreach(string key in new[]{"SR_REAL_RUST","SR_REAL_OPEN","SR_REAL_PACKAGE"})
            if(Environment.GetEnvironmentVariable(key) is {Length:>0} path) targets.Add(path);
        Require(targets.Count>=2,"Missing targets.");
        Process[] Matching(string path)
        {
            var result=new List<Process>();
            foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
            {
                try
                {
                    if(!p.HasExited && p.SessionId==studio.SessionId && string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase))
                    { result.Add(p);continue; }
                }
                catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException) {}
                p.Dispose();
            }
            return result.ToArray();
        }
        int Window(string path)
        {
            var matches=Matching(path);
            try {return matches.FirstOrDefault(p=>!p.HasExited && p.MainWindowHandle!=0)?.Id??0;}
            finally {foreach(var p in matches) p.Dispose();}
        }
        void Close(string path)
        {
            foreach(var p in Matching(path))
                using(p) if(!p.HasExited && p.MainWindowHandle!=0) p.CloseMainWindow();
            Thread.Sleep(2500);
            foreach(var p in Matching(path))
                using(p) if(!p.HasExited) { p.Kill();p.WaitForExit(10000); }
            Until(studio,"disposable app closed",()=>Window(path)==0);
        }
        void Select(string listId,string? path,bool add=false)
        {
            SelectionItemPattern? row=null;
            Until(studio,"select publisher target",()=>{
                var list=find(listId);
                if(list==null)return false;
                foreach(AutomationElement node in list.FindAll(TreeScope.Descendants,Condition.TrueCondition))
                {
                    if(path!=null && !node.Current.Name.Contains(Path.GetFileName(path),StringComparison.OrdinalIgnoreCase)) continue;
                    for(var a=node;a!=null && !a.Equals(list);a=TreeWalker.ControlViewWalker.GetParent(a))
                        if(a.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern))
                        {row=(SelectionItemPattern)pattern;return true;}
                }
                return false;
            });
            if(add)row!.AddToSelection();else row!.Select();
        }
        var originals=new List<int>();
        foreach(var path in targets)
        {
            Require(File.Exists(path),"Missing publisher executable.");
            if(path==Environment.GetEnvironmentVariable("SR_REAL_PACKAGE"))
            {
                using var starter=Process.Start(new ProcessStartInfo("shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App"){UseShellExecute=true});
            }
            else
            {
                using var starter=Process.Start(new ProcessStartInfo(path){WorkingDirectory=Path.GetDirectoryName(path)!,UseShellExecute=false});
            }
            Until(studio,"publisher window",()=>Window(path)!=0);
            originals.Add(Window(path));
            Mark("PublisherVisible",originals.Count);
        }
        Thread.Sleep(3000);
        click("LocalCaptureStart");
        for(int i=0;i<targets.Count;i++) { Select("LocalCaptureChoices",targets[i],i!=0);Mark("PublisherSelected",i+1); }
        click("LocalCaptureSave");
        Until(studio,"saved real apps",()=>find("LocalCaptureStatus")?.Current.Name.Contains($"Capture saved · Apps: {targets.Count} · Folders: 0")==true);
        foreach(string path in targets)Close(path);
        Mark("PublisherClosed",targets.Count);
        for(int attempt=0;attempt<2;attempt++)
        {
        Select("LocalCaptureHistory",null);
        click("LocalCaptureOpenRestore");
        for(int i=0;i<targets.Count;i++)Select("LocalRestoreChoices",targets[i],i!=0);
        click("LocalRestoreNext");
        Until(studio,"publisher exact review",()=>{
            var status=find("LocalRestoreStatus")?.Current.Name??"";
            for(int i=11;i<=17;i++) if(status.Contains("[R"+i+"]")){Mark("PublisherBlocked",i);throw new IOException();}
            return find("LocalRestoreConsentCheck") is {Current.IsEnabled:true};
        });
        foreach(string path in targets)
            Require(find("LocalRestoreExactItems")!.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty,path,PropertyConditionFlags.IgnoreCase))!=null &&
                Window(path)==0,"Wrong publisher scope.");
        if(attempt==1) Require(find("LocalRestoreConsentCheck")!.Current.Name.Contains("again"),"Expected new consent.");
        var agree=(TogglePattern)find("LocalRestoreConsentCheck")!.GetCurrentPattern(TogglePattern.Pattern);
        Require(agree.Current.ToggleState==ToggleState.Off,"Consent must start off.");
        agree.Toggle();
        click("LocalRestoreOpen");
        for(int i=0;i<targets.Count;i++)
        {
            int index=i;
            Until(studio,"new publisher window",()=>Window(targets[index]) is var id && id!=0 && id!=originals[index]);
            Mark("PublisherReopened",i+1);
        }
        Until(studio,"confirmed window count",()=>find("LocalRestoreStatus")?.Current.Name.Contains($"App windows observed: {targets.Count}/{targets.Count}")==true);
        Mark(attempt==0?"PublisherVerified":"PublisherRepeated",targets.Count);
        for(int i=0;i<targets.Count;i++) originals[i]=Window(targets[i]);
        click("LocalRestoreBack");
        Until(studio,"back to history",()=>find("LocalCaptureStart") is {Current.IsEnabled:true});
        foreach(string path in targets)Close(path);
        }
        Mark("PublisherClosedAfterRepeat",targets.Count);
    }
}
