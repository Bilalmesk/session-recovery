using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    private static void CaptureStorageParity(Process app,AutomationElement root,
        Func<string,AutomationElement?> find,Action<string> click)
    {
        RequireDesktopLab();
        Require(Environment.GetEnvironmentVariable("SR_LAB_CAPTURE_STORAGE")=="1","Wrong storage scenario.");
        const string fixtureName="SRDesktopFixture.exe";
        const FileAttributes unsafeAttributes=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device;
        string ownedPath=MakeDisposableTarget(fixtureName), folder=Path.GetDirectoryName(ownedPath)!;
        string data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk","Session Recovery Studio 5.3 Data");
        string records=Path.Combine(data,"Local Captures");
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        var prefs=DesktopPreferenceStore.ForCurrentUser().Read();
        Require(prefs.Revision==0 && !prefs.Protection.Enabled && !prefs.Protection.BeforeRestore &&
            !prefs.Protection.ProtectAfterExit && !prefs.Protection.Tray && store.List().Count==0,
            "Expected unused standard-user store.");
        Require(!Directory.Exists(records) || !Directory.EnumerateFileSystemEntries(records).Any(),"Unexpected existing capture data.");
        Require(Path.GetFileName(folder).StartsWith("SRDisposableApp",StringComparison.Ordinal) &&
            string.Equals(Path.GetDirectoryName(folder),Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase) && (File.GetAttributes(folder)&unsafeAttributes)==0,"Wrong fixture folder.");
        static string Digest(string path)
        {
            using var stream=File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        string exact=Digest(Path.Combine(AppContext.BaseDirectory,"SessionRecovery.Preview.Smoke.exe"));
        Require(File.Exists(ownedPath) && (File.GetAttributes(ownedPath)&(unsafeAttributes|FileAttributes.Directory))==0 &&
            Digest(ownedPath)==exact,"Wrong synthetic fixture payload.");
        var drive=new DriveInfo(Path.GetPathRoot(data)!);
        Require(drive.DriveType==DriveType.Fixed,"Profile drive must be fixed.");
        long Free()
        {
            long available=drive.AvailableFreeSpace;
            Require(available>=0,"Profile drive free capacity unavailable.");
            return available;
        }
        // Independent formatting of the actual lengths and independently
        // sampled Windows free bytes; do not use CaptureStorageText or Overview
        // to predict the UI result under test.
        var culture=CultureInfo.GetCultureInfo("en-US");
        static (decimal Scale,string Unit,decimal Step) Quantity(long bytes)=>bytes switch
        {
            >= 1L<<30 => (1L<<30,"GiB",(1L<<30)/10m),
            >= 1L<<20 => (1L<<20,"MiB",(1L<<20)/10m),
            >= 1L<<10 => (1L<<10,"KiB",(1L<<10)/10m),
            _ => (1,"B",1)
        };
        string LengthText(long bytes)
        {
            var quantity=Quantity(bytes);
            return (bytes/quantity.Scale).ToString(quantity.Unit=="B"?"N0":"N1",culture)+" "+quantity.Unit;
        }
        const string scope="Logical file lengths; excludes archive, unreadable captures and other profile data.";
        Regex DetailPattern(long bytes,int unreadable,bool dashboard)=>new(
            @"\AReadable active captures:\s+"+Regex.Escape(LengthText(bytes))+
            @"\s+Free space on profile drive:\s+(?<number>[0-9,]+(?:\.[0-9])?) (?<unit>B|KiB|MiB|GiB)\s+"+
            Regex.Escape(scope)+(dashboard?@"\s+"+Regex.Escape($"{unreadable} unreadable captures"):"")+@"\s*\z",
            RegexOptions.CultureInvariant);
        int VerifyFree(string text,Regex pattern,long before,int scoreWithoutDisk)
        {
            var match=pattern.Match(text);
            Require(match.Success,"Wrong storage detail.");
            long after=Free();
            string unit=match.Groups["unit"].Value, number=match.Groups["number"].Value;
            Require(decimal.TryParse(number,NumberStyles.AllowThousands|NumberStyles.AllowDecimalPoint,culture,out decimal displayed)
                && displayed>=0,"Unparseable available-space figure.");
            var quantity=unit switch
            {
                "GiB"=>Quantity(1L<<30),"MiB"=>Quantity(1L<<20),"KiB"=>Quantity(1L<<10),_=>Quantity(0)
            };
            Require(number==displayed.ToString(unit=="B"?"N0":"N1",culture) &&
                (unit==Quantity(before).Unit || unit==Quantity(after).Unit),"Wrong free-space unit or precision.");
            decimal displayedBytes=displayed*quantity.Scale;
            Require(displayedBytes>=Math.Min(before,after)-quantity.Step &&
                displayedBytes<=Math.Max(before,after)+quantity.Step,"Displayed free capacity outside independent rounded samples.");
            bool lowBefore=before<200L*1024*1024, lowAfter=after<200L*1024*1024;
            Require(lowBefore==lowAfter,"Free space crossed the score threshold during evidence.");
            return Math.Max(0,scoreWithoutDisk-(lowBefore?25:0));
        }
        AutomationElement[] TextNodes()=>root.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text))).Cast<AutomationElement>().ToArray();
        bool TextEquals(string text,bool visible)=>TextNodes().Any(n=>n.Current.Name==text && (!visible || !n.Current.IsOffscreen));
        AutomationElement? Detail(Regex pattern,bool visible)
        {
            var matches=TextNodes().Where(n=>(!visible || !n.Current.IsOffscreen) && pattern.IsMatch(n.Current.Name)).ToArray();
            return matches.Length==1?matches[0]:null;
        }
        void Dashboard(long bytes,int unreadable,long before,int scoreWithoutDisk)
        {
            var pattern=DetailPattern(bytes,unreadable,true);
            AutomationElement? detail=null;
            Until(app,"visible scoped dashboard metric",()=>(detail=Detail(pattern,true))!=null &&
                TextEquals("READABLE ACTIVE CAPTURES",true) && TextEquals(LengthText(bytes),true));
            int score=VerifyFree(detail!.Current.Name,pattern,before,scoreWithoutDisk);
            Until(app,"visible recovery score gauge and value",()=>{
                var gauges=root.FindAll(TreeScope.Descendants,new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),
                    new PropertyCondition(AutomationElement.NameProperty,"Recovery score"))).Cast<AutomationElement>()
                    .Where(g=>!g.Current.IsOffscreen && !g.Current.BoundingRectangle.IsEmpty).ToArray();
                if(gauges.Length!=1)return false;
                var gauge=gauges[0];var bounds=gauge.Current.BoundingRectangle;
                var values=TextNodes().Where(scoreElement=>!scoreElement.Current.IsOffscreen &&
                    scoreElement.Current.Name==score.ToString(culture) &&
                    bounds.Contains(scoreElement.Current.BoundingRectangle)).ToArray();
                if(values.Length!=1)return false;
                if(gauge.TryGetCurrentPattern(RangeValuePattern.Pattern,out var range))
                    return ((RangeValuePattern)range).Current.Value==score;
                return true;
            });
        }
        void NoPublication()
        {
            foreach(var path in new[]{Path.Combine(data,"Restore Requests"),Path.Combine(records,"Outcomes")})
                Require(!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any(),"Unexpected restore evidence.");
        }
        void NoFixture()
        {
            var found=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(fixtureName));
            try {Require(found.Length==0,"Unexpected fixture launch.");}
            finally {foreach(var item in found)item.Dispose();}
        }
        bool Owns(Process fixture)
        {
            fixture.Refresh();
            return !fixture.HasExited && fixture.SessionId==app.SessionId &&
                string.Equals(fixture.MainModule?.FileName,ownedPath,StringComparison.OrdinalIgnoreCase) &&
                fixture.MainWindowHandle!=0 && fixture.MainWindowTitle=="Disposable lab window" &&
                GetWindowThreadProcessId(fixture.MainWindowHandle,out uint pid)!=0 && pid==(uint)fixture.Id;
        }
        void OnlyFixture(Process fixture)
        {
            var found=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(fixtureName));
            try {Require(found.Length==1 && found[0].Id==fixture.Id && Owns(fixture),"Unexpected fixture start or identity.");}
            finally {foreach(var item in found)item.Dispose();}
        }
        void SelectOwned()
        {
            SelectionItemPattern? selected=null;
            Until(app,"exact owned fixture choice",()=>{
                if(find("LocalCaptureChoices") is not {Current.IsEnabled:true} list || list.Current.ProcessId!=app.Id)return false;
                var rows=new List<AutomationElement>();
                foreach(AutomationElement node in list.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,fixtureName,PropertyConditionFlags.IgnoreCase)))
                    for(var row=node;row!=null && !row.Equals(list);row=TreeWalker.ControlViewWalker.GetParent(row))
                    {
                        if(row.Current.ProcessId!=app.Id)continue;
                        if(row.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var p) && p is SelectionItemPattern)
                        {if(!rows.Any(r=>r.Equals(row)))rows.Add(row);break;}
                    }
                if(rows.Count!=1)return false;
                selected=(SelectionItemPattern)rows[0].GetCurrentPattern(SelectionItemPattern.Pattern);return true;
            });
            selected!.Select();
        }
        LocalCaptureSnapshot Capture(Process fixture,out long before)
        {
            OnlyFixture(fixture); NoPublication();
            click("LocalCaptureStart");
            SelectOwned();
            before=Free();
            click("LocalCaptureSave");
            Until(app,"actual selected fixture saved",()=>find("LocalCaptureStatus")?.Current.Name
                .Contains("Capture saved · Apps: 1 · Folders: 0")==true);
            var row=store.List().Single(r=>r.Status==LocalCaptureStatus.Ready);
            Require(row.SourceSha256!=null && row.Apps==1 && row.Folders==0,"Wrong active capture summary.");
            var result=store.Read(row.Id,row.SourceSha256) ?? throw new IOException("Capture unreadable.");
            Require(!result.Imported && result.Targets.Count==1 &&
                result.Targets[0].Kind==LocalCaptureTargetKind.Application &&
                string.Equals(result.Targets[0].Path,ownedPath,StringComparison.OrdinalIgnoreCase),"Wrong captured fixture.");
            return result;
        }
        string CaptureFile(Guid id)=>Path.Combine(records,$"capture-{id:N}.srse");
        void AssertOrdinaryDirectory(string path)
        {
            for(string? current=path;current!=null;current=Path.GetDirectoryName(current))
                Require(Directory.Exists(current) && (File.GetAttributes(current)&unsafeAttributes)==0,
                    "Wrong synthetic evidence directory.");
        }
        void SyntheticFile(string path,int count)
        {
            AssertOrdinaryDirectory(records);
            Require(string.Equals(Path.GetDirectoryName(path),records,StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(path) && !Directory.Exists(path),"Unexpected synthetic evidence destination.");
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(new byte[count]);
            file.Flush(true);
        }

        NoFixture();NoPublication();
        Require(root.Current.ProcessId==app.Id && root.Current.NativeWindowHandle==app.MainWindowHandle.ToInt64() &&
            GetWindowThreadProcessId(app.MainWindowHandle,out uint owner)!=0 && owner==(uint)app.Id,
            "Wrong Studio window.");
        var window=(WindowPattern)root.GetCurrentPattern(WindowPattern.Pattern);
        if(window.Current.WindowVisualState!=WindowVisualState.Maximized)
        {
            Require(window.Current.CanMaximize,"Studio cannot expose wide dashboard.");
            window.SetWindowVisualState(WindowVisualState.Maximized);
        }
        Until(app,"owned Studio maximized",()=>window.Current.WindowVisualState==WindowVisualState.Maximized);
        Console.WriteLine($"W02 StorageHarnessPid {Environment.ProcessId}");
        using var fixture=Process.Start(new ProcessStartInfo(ownedPath){UseShellExecute=false}) ?? throw new InvalidOperationException();
        try
        {
            Until(app,"owned capture fixture",()=>Owns(fixture));
            Console.WriteLine($"W02 StorageFixturePid {fixture.Id}");
            var first=Capture(fixture,out long firstSample);
            string firstPath=CaptureFile(first.Id),firstHash=Digest(firstPath);
            long firstLength=new FileInfo(firstPath).Length;
            Require(firstLength>0 && store.List().Count==1,"Expected one protected capture.");
            Dashboard(firstLength,0,firstSample,85);
            Console.WriteLine("W02 StorageFirstMetric 1");

            // The real archive operation validates identity and takes the
            // existing writer lease. It is not a direct harness file move.
            store.MoveHistoryItem(first.Id,first.SourceSha256,false);
            string archivePath=Path.Combine(records,"Archive",Path.GetFileName(firstPath));
            AssertOrdinaryDirectory(Path.GetDirectoryName(archivePath)!);
            Require(!File.Exists(firstPath) && File.Exists(archivePath) && Digest(archivePath)==firstHash &&
                new FileInfo(archivePath).Length==firstLength && store.List().Count==0 &&
                store.RecentArchived(CancellationToken.None).Single() is { } old &&
                old.Id==first.Id && old.SourceSha256==first.SourceSha256,"Archive operation changed protected capture.");

            string corrupt=CaptureFile(Guid.NewGuid()),unrelated=Path.Combine(records,"scope-sentinel.bin");
            SyntheticFile(corrupt,32768);
            SyntheticFile(unrelated,16384);
            var unreadable=store.List().Single();
            Require(unreadable.Status==LocalCaptureStatus.Unavailable && unreadable.SourceSha256==null,
                "Expected one unreadable synthetic record.");
            string corruptHash=Digest(corrupt),unrelatedHash=Digest(unrelated);
            var second=Capture(fixture,out long secondSample);
            string activePath=CaptureFile(second.Id),secondHash=Digest(activePath);
            long secondLength=new FileInfo(activePath).Length;
            Require(second.Id!=first.Id && store.List().Count==2 && secondLength>0 &&
                LengthText(secondLength)!=LengthText(firstLength+secondLength) &&
                LengthText(secondLength)!=LengthText(secondLength+32768) &&
                LengthText(secondLength)!=LengthText(secondLength+16384),"Fixture cannot distinguish scope.");
            Dashboard(secondLength,1,secondSample,50);
            Require(Digest(archivePath)==firstHash && new FileInfo(archivePath).Length==firstLength &&
                Digest(activePath)==secondHash && Digest(corrupt)==corruptHash && Digest(unrelated)==unrelatedHash,
                "Dashboard assessment changed evidence.");
            Console.WriteLine("W02 StorageArchiveExcluded 1");
            Console.WriteLine("W02 StorageFreeMeasured 1");
            Console.WriteLine("W02 StorageScore 1");

            long diagnosticSample=Free();
            click("DesktopInsights");
            var diagnosticPattern=DetailPattern(secondLength,1,false);
            AutomationElement? report=null;
            Until(app,"diagnostics scoped storage and unreadable count",()=>
                find("StudioPageTitle")?.Current.Name=="Diagnostics" && (report=Detail(diagnosticPattern,false))!=null &&
                TextEquals("Storage · 1 unreadable · 0 partial files",false));
            int expected=VerifyFree(report!.Current.Name,diagnosticPattern,diagnosticSample,50);
            string grade=expected>=90?"Excellent":expected>=75?"Good":expected>=55?"Fair":expected>=30?"Poor":"Critical";
            Require(TextEquals($"Recovery score · {expected}/100 · {grade}",false),"Wrong diagnostic recovery score.");
            click("CloseButton");
            Until(app,"dashboard returned",()=>find("DesktopPageTitle")?.Current.Name=="Dashboard" &&
                find("LocalCaptureOpenRestore") is {Current.IsEnabled:true});
            Console.WriteLine("W02 StorageDiagnostics 1");
            OnlyFixture(fixture);NoPublication();
            Require(store.List().Count==2 && store.RecentArchived(CancellationToken.None).Single().Id==first.Id &&
                Digest(archivePath)==firstHash && Digest(activePath)==secondHash && Digest(corrupt)==corruptHash &&
                Digest(unrelated)==unrelatedHash && Digest(ownedPath)==exact &&
                DesktopPreferenceStore.ForCurrentUser().Read().Revision==0,"Storage views changed protected evidence.");
        }
        finally
        {
            if(!fixture.HasExited)Require(Owns(fixture) && fixture.CloseMainWindow() && fixture.WaitForExit(15000),
                "Could not close exact owned storage fixture.");
        }
        NoFixture();NoPublication();
        Console.WriteLine("W02 StorageNoLaunch 1");
    }
}
