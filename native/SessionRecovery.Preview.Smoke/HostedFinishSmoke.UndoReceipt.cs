using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Automation;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    // The actual reviewed launch delay creates the race window. No production
    // hook, artificial wait in the app, second restore, or external target.
    private static void UndoReceiptBinding(Process app,AutomationElement root,
        Func<string,AutomationElement?> find,Action<string> click)
    {
        RequireDesktopLab();
        Require(Environment.GetEnvironmentVariable("SR_LAB_UNDO_RECEIPT")=="1","Wrong undo scenario.");
        const string sourceName="SRDesktopFixture.exe", safetyName="SRUndoFixture.exe";
        string sourcePath=MakeDisposableTarget(sourceName);
        string folder=Path.GetDirectoryName(sourcePath)!;
        string safetyPath=Path.Combine(folder,safetyName);
        string data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk","Session Recovery Studio 5.3 Data");
        string records=Path.Combine(data,"Local Captures"), journal=Path.Combine(data,"Restore Requests"),
            outcomes=Path.Combine(records,"Outcomes");
        const FileAttributes unsafeAttributes=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device;
        Require(Path.GetFileName(folder).StartsWith("SRDisposableApp",StringComparison.Ordinal) &&
            string.Equals(Path.GetDirectoryName(folder),Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase) && (File.GetAttributes(folder)&unsafeAttributes)==0,"Wrong disposable fixture folder.");
        static string Digest(string path)
        {
            using var stream=File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        string exact=Digest(Path.Combine(AppContext.BaseDirectory,"SessionRecovery.Preview.Smoke.exe"));
        foreach(var path in new[]{sourcePath,safetyPath})
            Require(File.Exists(path) && (File.GetAttributes(path)&(unsafeAttributes|FileAttributes.Directory))==0 &&
                Digest(path)==exact,"Wrong fixture payload.");
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        var settings=DesktopPreferenceStore.ForCurrentUser();
        Require(store.List().Count==0 && settings.Read().Revision==0,"Expected fresh protected store.");
        string[] EvidenceFiles(string dir)=>Directory.Exists(dir)?Directory.GetFileSystemEntries(dir):[];
        void NoFixture(string name)
        {
            var found=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
            try { Require(found.Length==0,"Unexpected fixture launch."); }
            finally { foreach(var process in found)process.Dispose(); }
        }
        void NoDispatch()
        {
            NoFixture(sourceName);
            Require(EvidenceFiles(journal).All(p=>Path.GetFileName(p)==".restore-writer.lock" && File.Exists(p)) &&
                EvidenceFiles(outcomes).Length==0,"Restore already dispatched or published.");
        }
        bool Owns(Process fixture,string path)
        {
            fixture.Refresh();
            return !fixture.HasExited && fixture.SessionId==app.SessionId &&
                string.Equals(fixture.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase) &&
                fixture.MainWindowHandle!=0 && fixture.MainWindowTitle=="Disposable lab window" &&
                GetWindowThreadProcessId(fixture.MainWindowHandle,out uint pid)!=0 && pid==(uint)fixture.Id;
        }
        void CloseOwned(Process? fixture,string path)
        {
            if(fixture is null || fixture.HasExited)return;
            Require(Owns(fixture,path) && fixture.CloseMainWindow() && fixture.WaitForExit(15000),"Could not close exact owned fixture.");
        }
        void SelectExact(string id,string label)
        {
            SelectionItemPattern? selected=null;
            Until(app,"select exact owned row",()=>{
                if(find(id) is not {Current.IsEnabled:true} list || list.Current.ProcessId!=app.Id)return false;
                var rows=new List<AutomationElement>();
                foreach(AutomationElement node in list.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,label,PropertyConditionFlags.IgnoreCase)))
                    for(var row=node;row!=null && !row.Equals(list);row=TreeWalker.ControlViewWalker.GetParent(row))
                    {
                        if(row.Current.ProcessId!=app.Id)continue;
                        if(row.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern) && pattern is SelectionItemPattern)
                        {if(!rows.Any(r=>r.Equals(row)))rows.Add(row);break;}
                    }
                if(rows.Count!=1)return false;
                selected=(SelectionItemPattern)rows[0].GetCurrentPattern(SelectionItemPattern.Pattern);return true;
            });
            selected!.Select();
        }
        bool HasPath(string id,string path)=>find(id) is { } list && list.Current.ProcessId==app.Id &&
            list.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),
                new PropertyCondition(AutomationElement.NameProperty,path,PropertyConditionFlags.IgnoreCase)))!=null;
        bool OneChoice(string id)=>find(id) is { } list && list.Current.ProcessId==app.Id &&
            list.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>().Count(row=>
                row.Current.ProcessId==app.Id && row.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _))==1;
        LocalCaptureSnapshot ReadExact(LocalCaptureSummary row,string path)
        {
            Require(row is {Status:LocalCaptureStatus.Ready,SourceSha256:not null,Apps:1,Folders:0},"Expected one protected app.");
            var capture=store.Read(row.Id,row.SourceSha256) ?? throw new InvalidOperationException("Protected checkpoint unreadable.");
            Require(!capture.Imported && capture.Targets.Count==1 && capture.Targets[0].Kind==LocalCaptureTargetKind.Application &&
                string.Equals(capture.Targets[0].Path,path,StringComparison.OrdinalIgnoreCase),"Wrong captured app.");
            return capture;
        }
        string CaptureFile(Guid id)=>Path.Combine(records,$"capture-{id:N}.srse");

        Process? seed=null,safety=null,reopened=null;
        try
        {
            NoDispatch();
            NoFixture(safetyName);
            // This is the same append-only preference API and writer lease the
            // Settings page uses. Only the disposable account is affected.
            using(var held=store.CreateCheckpointWriteLease().TryAcquire() ?? throw new IOException("Preference lease busy."))
            {
                var fresh=settings.Read();
                Require(fresh.Revision==0 && !fresh.Protection.Enabled && !fresh.Protection.BeforeRestore &&
                    !fresh.Protection.ProtectAfterExit && !fresh.Protection.Tray && fresh.UndoKey==null,"Unexpected initial policy.");
                settings.Write(fresh.Edit(fresh.Theme,null,null) with {Protection=fresh.Protection with {
                    BeforeRestore=true,Tuning=new DesktopTuning { LaunchOrder="SRDesktopFixture.exe, 15" }}});
            }
            Console.WriteLine($"W02 UndoHarnessPid {Environment.ProcessId}");
            seed=Process.Start(new ProcessStartInfo(sourcePath){UseShellExecute=false}) ?? throw new InvalidOperationException();
            Until(app,"owned source fixture",()=>Owns(seed,sourcePath));
            Console.WriteLine($"W02 UndoSourceSeedPid {seed.Id}");
            click("LocalCaptureStart");
            SelectExact("LocalCaptureChoices",sourceName);
            click("LocalCaptureSave");
            Until(app,"source capture saved",()=>find("LocalCaptureStatus")?.Current.Name
                .Contains("Capture saved · Apps: 1 · Folders: 0")==true);
            var source=ReadExact(store.List().Single(),sourcePath);
            string replacementKey=DesktopPreferences.Key(source.Id,source.SourceSha256);
            string sourceDigest=Digest(CaptureFile(source.Id));
            // History refresh reloads the actual saved settings; verify the
            // safety option in the UI before opening the restore review.
            click("DesktopProtection");
            Until(app,"before-restore option active",()=>find("ProtectionUndo") is {Current.IsEnabled:true} option &&
                ((TogglePattern)option.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState==ToggleState.On);
            click("CloseButton");
            Until(app,"protection page closed",()=>find("LocalCaptureOpenRestore") is {Current.IsEnabled:true});
            CloseOwned(seed,sourcePath);
            NoDispatch();
            safety=Process.Start(new ProcessStartInfo(safetyPath){UseShellExecute=false}) ?? throw new InvalidOperationException();
            Until(app,"owned safety fixture",()=>Owns(safety,safetyPath));
            Console.WriteLine($"W02 UndoSafetyPid {safety.Id}");
            click("LocalCaptureOpenRestore");
            SelectExact("LocalRestoreChoices",sourcePath);
            click("LocalRestoreNext");
            Until(app,"reviewed source and existing launch delay",()=>HasPath("LocalRestoreExactItems",sourcePath) &&
                find("LocalRestoreExactItems")?.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>()
                    .Any(n=>n.Current.ProcessId==app.Id && n.Current.Name.Contains("Wait 15 s",StringComparison.Ordinal))==true &&
                find("LocalRestoreConsentCheck") is {Current.IsEnabled:true} initialConsent &&
                ((TogglePattern)initialConsent.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState==ToggleState.Off);
            Require(find("LocalRestoreOpen") is {Current.IsEnabled:false},"Restore requires consent.");
            NoDispatch();
            Console.WriteLine("W02 UndoDelay 1");
            var consent=(TogglePattern)find("LocalRestoreConsentCheck")!.GetCurrentPattern(TogglePattern.Pattern);
            consent.Toggle();
            Until(app,"explicit restore approval",()=>find("LocalRestoreOpen") is {Current.IsEnabled:true});
            NoDispatch();
            click("LocalRestoreOpen");

            // When the genuine pre-restore writer has published A, replace the
            // mutable pointer with the different verified source S, using the
            // same lease. No intent may exist before OR after this write.
            string? observedKey=null;
            Until(app,"new verified safety pointer",()=>{
                NoDispatch();
                observedKey=settings.Read().UndoKey;
                return observedKey!=null;
            });
            var race=Stopwatch.StartNew();
            string checkpointKey=observedKey!;
            Require(checkpointKey!=replacementKey,"Expected a different pre-restore checkpoint.");
            IDisposable? lease=null;
            string checkpointFile="",checkpointDigest="";
            try
            {
                Until(app,"checkpoint writer released",()=>{
                    NoDispatch();
                    Require(race.ElapsedMilliseconds<10000,"Missed pointer replacement budget.");
                    lease=store.CreateCheckpointWriteLease().TryAcquire();
                    return lease!=null;
                });
                var rows=store.List();
                Require(rows.Count==2,"Expected source and one undo checkpoint.");
                var checkpoint=ReadExact(rows.Single(r=>r.Id!=source.Id),safetyPath);
                Require(DesktopPreferences.Key(checkpoint.Id,checkpoint.SourceSha256)==checkpointKey,
                    "Undo key did not name exact read-back.");
                checkpointFile=CaptureFile(checkpoint.Id);
                checkpointDigest=Digest(checkpointFile);
                var current=settings.Read();
                Require(current.Revision==2 && current.UndoKey==checkpointKey && current.Protection.BeforeRestore &&
                    !current.Protection.Enabled && Owns(safety,safetyPath) &&
                    store.Read(source.Id,source.SourceSha256)!=null,"Unexpected pre-dispatch state.");
                NoDispatch();
                Require(race.ElapsedMilliseconds<10000,"Missed pointer replacement budget.");
                settings.Write(current.Edit(current.Theme,null,null) with {UndoKey=replacementKey});
                var changed=settings.Read();
                Require(changed.Revision==3 && changed.UndoKey==replacementKey && changed.Protection.BeforeRestore &&
                    race.ElapsedMilliseconds<10000,"Replacement was not published inside the budget.");
                NoDispatch();
                Require(Digest(CaptureFile(source.Id))==sourceDigest && Digest(CaptureFile(checkpoint.Id))==checkpointDigest,
                    "Pointer replacement changed protected input.");
            }
            finally { lease?.Dispose(); }
            Console.WriteLine("W02 UndoPointerReplaced 1");
            Until(app,"one genuine acknowledged and observed restore",()=>find("LocalRestoreStatus")?.Current.Name
                .Contains("Windows acknowledged 1 requests. App windows observed: 1/1.")==true);
            var returned=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(sourceName));
            try
            {
                Require(returned.Length==1 && returned[0].Id!=seed.Id && Owns(returned[0],sourcePath),"Wrong restored fixture.");
                reopened=returned[0];
            }
            finally {foreach(var process in returned)if(!ReferenceEquals(process,reopened))process.Dispose();}
            Console.WriteLine($"W02 UndoRestoredPid {reopened!.Id}");
            CloseOwned(reopened,sourcePath);
            CloseOwned(safety,safetyPath);
            NoFixture(sourceName);
            NoFixture(safetyName);
            click("LocalRestoreBack");
            Until(app,"two protected captures in history",()=>find("DesktopStats")?.Current.Name.StartsWith("2 snapshots")==true);
            Require(settings.Read().UndoKey==replacementKey,"Global pointer did not remain replaced.");
            var outcome=store.Overview(CancellationToken.None).History.Single();
            Require(outcome.Source==source.Id && outcome.Status==ApprovedRestoreStatus.RequestsRecorded &&
                outcome.Requested==1 && outcome.Applications==1 && outcome.Visible==1 && outcome.AlreadyOpen==0 &&
                outcome.Undo==checkpointKey && outcome.SeenIndices.SequenceEqual(new[]{0}) && outcome.AbsentIndices.Length==0,
                "Receipt did not bind the exact pre-restore key.");
            var plan=ApprovedRestore.OpenProfile(CaptureDataProfile.DesktopTest).Review(source.Id,source.SourceSha256,new[]{0}).Plan;
            Require(plan?.ReadPriorOutcomes().GetValueOrDefault(0)==PriorRestoreOutcome.RequestAcknowledged,
                "Missing exact durable launch acknowledgement.");
            var evidence=EvidenceFiles(outcomes).Concat(EvidenceFiles(journal).Where(p=>Path.GetFileName(p)!=".restore-writer.lock"))
                .ToDictionary(p=>p,Digest,StringComparer.OrdinalIgnoreCase);
            Require(evidence.Count==3 && evidence.Keys.Count(p=>p.EndsWith(".sro",StringComparison.Ordinal))==1 &&
                evidence.Keys.Count(p=>p.EndsWith(".intent.json",StringComparison.Ordinal))==1 &&
                evidence.Keys.Count(p=>p.EndsWith(".accepted.json",StringComparison.Ordinal))==1,"Unexpected restore publications.");
            Console.WriteLine("W02 UndoReceiptExact 1");

            // Click the receipt's own historical Undo action, not the
            // dashboard's mutable latest Undo button.
            click("DesktopInsights");
            AutomationElement? historical=null;
            Until(app,"receipt-specific review action",()=>{
                if(find("DesktopObservedReceipt") is not { } line || line.Current.ProcessId!=app.Id ||
                    !line.Current.Name.Contains("Windows seen 1/1",StringComparison.Ordinal))return false;
                var buttons=root.FindAll(TreeScope.Descendants,new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),
                    new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty,"Review this undo checkpoint")));
                if(buttons.Count!=1 || !buttons[0].Current.IsEnabled)return false;
                historical=buttons[0];return true;
            });
            Require(historical!.Current.ProcessId==app.Id,"Wrong receipt action owner.");
            ((InvokePattern)historical.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Until(app,"historical checkpoint rather than replacement",()=>OneChoice("LocalRestoreChoices") && HasPath("LocalRestoreChoices",safetyPath) &&
                !HasPath("LocalRestoreChoices",sourcePath));
            SelectExact("LocalRestoreChoices",safetyPath);
            click("LocalRestoreNext");
            Until(app,"historical review needs fresh consent",()=>HasPath("LocalRestoreExactItems",safetyPath) &&
                !HasPath("LocalRestoreExactItems",sourcePath) &&
                find("LocalRestoreConsentCheck") is {Current.IsEnabled:true} box &&
                ((TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState==ToggleState.Off);
            Require(find("LocalRestoreOpen") is {Current.IsEnabled:false},"Historical Undo opened without consent.");
            click("LocalRestoreBack");
            Until(app,"historical review cancelled",()=>find("LocalRestoreStatus")?.Current.Name.Contains("Review cancelled")==true);
            click("LocalRestoreBack");
            Until(app,"historical review closed",()=>find("DesktopProtection") is {Current.IsEnabled:true});
            Console.WriteLine("W02 UndoReviewConsent 1");
            NoFixture(sourceName);
            NoFixture(safetyName);
            var finalEvidence=EvidenceFiles(outcomes).Concat(EvidenceFiles(journal).Where(p=>Path.GetFileName(p)!=".restore-writer.lock"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Require(finalEvidence.SetEquals(evidence.Keys) && evidence.All(kv=>Digest(kv.Key)==kv.Value) &&
                store.List().Count==2 && Digest(CaptureFile(source.Id))==sourceDigest && Digest(checkpointFile)==checkpointDigest && Digest(sourcePath)==exact && Digest(safetyPath)==exact &&
                settings.Read().UndoKey==replacementKey && settings.Read().Revision==3,
                "Historical review changed the protected evidence.");
            Console.WriteLine("W02 UndoNoExtra 1");
        }
        finally
        {
            using(seed)CloseOwned(seed,sourcePath);
            using(safety)CloseOwned(safety,safetyPath);
            using(reopened)CloseOwned(reopened,sourcePath);
        }
    }
}
