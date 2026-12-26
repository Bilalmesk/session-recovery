using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Automation;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    private static void MixedDrillParity(Process app,Func<string,AutomationElement?> find,Action<string> click)
    {
        RequireDesktopLab();
        Require(Environment.GetEnvironmentVariable("SR_LAB_DRILL")=="1","Wrong scenario.");
        string[] names=["SRDesktopFixture.exe","SRDrillBlocked;Fixture.exe","SRUndoFixture.exe"];
        string available=MakeDisposableTarget(names[0]);
        var folder=Path.GetDirectoryName(available)!;
        var paths=names.Select(name=>Path.Combine(folder,name)).ToArray();
        string data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk","Session Recovery Studio 5.3 Data");
        string records=Path.Combine(data,"Local Captures");
        string[] publications=[Path.Combine(data,"Restore Requests"),Path.Combine(records,"Outcomes")];
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        Require(store.List().Count==0,"Expected empty disposable history.");
        const FileAttributes unsafeAttributes=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device;
        Require(Path.GetFileName(folder).StartsWith("SRDisposableApp",StringComparison.Ordinal) &&
            string.Equals(Path.GetDirectoryName(folder),Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase) && (File.GetAttributes(folder)&unsafeAttributes)==0,"Wrong disposable fixture folder.");
        static string Digest(string path)
        {
            using var stream=File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        var exact=Digest(Path.Combine(AppContext.BaseDirectory,"SessionRecovery.Preview.Smoke.exe"));
        foreach(var path in paths)
            Require(File.Exists(path) && (File.GetAttributes(path)&(unsafeAttributes|FileAttributes.Directory))==0 && Digest(path)==exact,
                "Fixture payload differs from the guarded smoke executable.");
        string unavailable=paths[2], offline=unavailable+".offline";
        Require(!File.Exists(offline),"Unexpected fixture marker.");
        var processes=new List<Process>();
        bool moved=false;
        void NoLaunch()
        {
            foreach(var name in names)
            {
                var running=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
                try{Require(running.Length==0,"Unexpected fixture launch.");}
                finally{foreach(var process in running)process.Dispose();}
            }
        }
        void NoPublication()
        {
            foreach(var dir in publications)
                Require(!Directory.Exists(dir) || !Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories).Any(),
                    "Drill or unapproved review created launch evidence.");
        }
        bool Owns(Process fixture,string path)
        {
            fixture.Refresh();
            return !fixture.HasExited && fixture.SessionId==app.SessionId &&
                string.Equals(fixture.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase) &&
                fixture.MainWindowHandle!=0 && fixture.MainWindowTitle=="Disposable lab window" &&
                GetWindowThreadProcessId(fixture.MainWindowHandle,out uint pid)!=0 && pid==(uint)fixture.Id;
        }
        void Select(string id,string label,bool add=false)
        {
            SelectionItemPattern? selected=null;
            Until(app,"select exact drill fixture",()=>{
                if(find(id) is not {Current.IsEnabled:true} list || list.Current.ProcessId!=app.Id)return false;
                foreach(AutomationElement node in list.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,label,PropertyConditionFlags.IgnoreCase)))
                    for(var row=node;row!=null && !row.Equals(list);row=TreeWalker.ControlViewWalker.GetParent(row))
                    {
                        if(row.Current.ProcessId!=app.Id)continue;
                        if(row.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern))
                        {selected=(SelectionItemPattern)pattern;return true;}
                    }
                return false;
            });
            if(add)selected!.AddToSelection();else selected!.Select();
        }
        try
        {
            NoPublication();
            NoLaunch();
            Console.WriteLine($"W02 DrillHarnessPid {Environment.ProcessId}");
            for(int i=0;i<paths.Length;i++)
            {
                string path=paths[i];
                var fixture=Process.Start(new ProcessStartInfo(path){UseShellExecute=false}) ?? throw new InvalidOperationException();
                processes.Add(fixture);
                Until(app,"owned fixture window",()=>Owns(fixture,path));
                Console.WriteLine($"W02 DrillFixturePid {fixture.Id}");
            }
            click("LocalCaptureStart");
            for(int i=0;i<names.Length;i++)Select("LocalCaptureChoices",names[i],i!=0);
            click("LocalCaptureSave");
            Until(app,"saved three exact applications",()=>find("LocalCaptureStatus")?.Current.Name
                .Contains("Capture saved · Apps: 3 · Folders: 0")==true);
            var row=store.List().Single();
            Require(row is {Apps:3,Folders:0,SourceSha256:not null},"Expected owned capture.");
            var capture=store.Read(row.Id,row.SourceSha256) ?? throw new InvalidOperationException();
            Require(capture.Targets.Count==3 && capture.Targets.All(t=>t.Kind==LocalCaptureTargetKind.Application) &&
                capture.Targets.Select(t=>t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(paths),"Wrong fixture capture.");
            string record=Path.Combine(records,$"capture-{row.Id:N}.srse");
            string before=Digest(record);
            for(int i=0;i<processes.Count;i++)
                Require(Owns(processes[i],paths[i]) && processes[i].CloseMainWindow() && processes[i].WaitForExit(15000),
                    "Fixture cleanup failed.");
            NoLaunch();
            Require(Digest(unavailable)==exact && !File.Exists(offline),"Unavailable fixture changed.");
            File.Move(unavailable,offline,false); moved=true;
            Require(File.Exists(available) && File.Exists(paths[1]) && !File.Exists(unavailable),"Wrong fixture availability.");
            // One fresh capture means exactly one ready row; select it from the real history.
            SelectionItemPattern? history=null;
            Until(app,"the only captured history row",()=>{
                if(find("LocalCaptureHistory") is not {Current.IsEnabled:true} list || list.Current.ProcessId!=app.Id)return false;
                var rows=list.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>()
                    .Where(item=>item.Current.ProcessId==app.Id && item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _)).ToArray();
                if(rows.Length!=1)return false;
                history=(SelectionItemPattern)rows[0].GetCurrentPattern(SelectionItemPattern.Pattern);return true;
            });
            history!.Select();
            click("DesktopDrill");
            Until(app,"mixed local verification",()=>find("LocalCaptureStatus")?.Current.Name==
                "Local checks passed: 1/3. Restore review still required. No launches. " +
                "Blocked by restore path rules: 1. Not verified locally: 1. Excluded by current capture settings: 0.");
            NoLaunch();
            NoPublication();
            Require(store.List().Count==1 && Digest(record)==before,"Drill modified the protected capture.");
            Console.WriteLine("W02 DrillCounts 1");
            click("DesktopInsights");
            var root=AutomationElement.FromHandle(app.MainWindowHandle);
            bool ReportLine(string line)=>root.FindFirst(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),
                    new PropertyCondition(AutomationElement.NameProperty,line)))!=null;
            Until(app,"diagnostic mixed counts",()=>ReportLine(
                "Newest readable capture · local checks passed 1/3 · restore review still required") && ReportLine(
                "Blocked by restore path rules: 1 · not verified locally: 1 · capture exclusions: 0 · no launches"));
            Require(find("DesktopObservedReceipt")==null,"Unexpected restore outcome in diagnostics.");
            click("CloseButton");
            Until(app,"diagnostics closed",()=>find("DesktopProtection") is {Current.IsEnabled:true});
            NoLaunch();
            NoPublication();
            Require(store.List().Count==1 && Digest(record)==before,"Diagnostics modified the protected capture.");
            Console.WriteLine("W02 DrillDiagnostics 1");

            // Separately review the safe path only, without consenting or invoking Restore.
            click("LocalCaptureOpenRestore");
            Select("LocalRestoreChoices",available);
            click("LocalRestoreNext");
            Until(app,"safe review gate",()=>find("LocalRestoreExactItems")?.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty,available,PropertyConditionFlags.IgnoreCase))!=null &&
                find("LocalRestoreConsentCheck") is {Current.IsEnabled:true} consent &&
                ((TogglePattern)consent.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState==ToggleState.Off);
            Require(find("LocalRestoreOpen") is {Current.IsEnabled:false,Current.Name:"Restore selected items"},
                "Restore requires fresh affirmative consent.");
            click("LocalRestoreBack");
            Until(app,"review cancelled",()=>find("LocalRestoreStatus")?.Current.Name.Contains("Review cancelled")==true);
            click("LocalRestoreBack");
            Until(app,"dashboard reopened",()=>find("DesktopProtection") is {Current.IsEnabled:true});
            NoLaunch();
            NoPublication();
            Require(store.List().Count==1 && Digest(record)==before,"Cancelled review changed capture.");
            Console.WriteLine("W02 DrillConsent 1");
            Console.WriteLine("W02 DrillUntouched 1");
        }
        finally
        {
            if(moved)File.Move(offline,unavailable,false);
            for(int i=0;i<processes.Count;i++)
            {
                using var fixture=processes[i];
                if(!fixture.HasExited)
                    Require(Owns(fixture,paths[i]) && fixture.CloseMainWindow() && fixture.WaitForExit(15000),
                        "Could not close owned fixture.");
            }
        }
    }
}
