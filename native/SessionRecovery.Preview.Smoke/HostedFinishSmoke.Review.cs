using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Text.Json;
using Accessibility;
using Microsoft.Win32.SafeHandles;

internal static partial class HostedFinishSmoke
{
    private static void ReviewReport(Process app)
    {
        var root = AutomationElement.FromHandle(app.MainWindowHandle);
        AutomationElement? Find(string id)
        {
            var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
            if (!id.StartsWith("LocalRestore",StringComparison.Ordinal)) return root.FindFirst(TreeScope.Descendants,condition);
            foreach(AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id)))
                if(window.Current.NativeWindowHandle!=root.Current.NativeWindowHandle &&
                    window.FindFirst(TreeScope.Descendants,condition) is { } match) return match;
            return null;
        }
        void Click(string id)
        {
            AutomationElement? found=null;
            Until(app, id, () => (found=Find(id)) is { Current.IsEnabled: true });
            var control = found!;
            Require(control.Current.ProcessId == app.Id, "Control owner changed.");
            ((InvokePattern)control.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_PREVIEW_DEPARTURE") is "en" or "ar")
        {
            PreviewDepartureParity(app,root);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_CAPTURE_STORAGE")=="1")
        {
            CaptureStorageParity(app,root,Find,Click);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_UNDO_RECEIPT")=="1")
        {
            UndoReceiptBinding(app,root,Find,Click);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_DRILL")=="1")
        {
            MixedDrillParity(app,Find,Click);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_THUMBNAILS")=="1")
        {
            ThumbnailParity(app,root,Find,Click);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_LAYOUT")=="1")
        {
            MaximizedLayoutParity(app,Find,Click);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_APPS")=="1")
        {
            PublisherApps(app,Find,Click);
            return;
        }
        if(Environment.GetEnvironmentVariable("SR_LAB_RECOVERY")=="1")
        {
            Until(app,"recovery after interrupted worker",()=>Find("PrimaryButton")?.Current.Name=="Review" &&
                Find("CloseButton")?.Current.Name=="Skip");
            Require(Find("LocalRestoreChoices")==null,"No automatic launch before approval.");
            Console.WriteLine("W02 InterruptedPrompt 1");
            Click("PrimaryButton");
            Until(app,"review opened separately",()=>Find("LocalRestoreChoices")!=null);
            Require(Find("LocalRestoreOpen") is not {Current.IsEnabled:true},"Restore without consent.");
            Click("LocalRestoreBack");
            Until(app,"review closed",()=>Find("DesktopProtection") is {Current.IsEnabled:true});
            Console.WriteLine("W02 InterruptedReview 1");
            return;
        }
        Until(app,"live dashboard",()=>Find("DesktopPageTitle")?.Current.Name=="Dashboard" &&
            Find("BrowserControl")?.Current.Name.Contains("Smart")==true && Find("AutoControl") is {Current.IsEnabled:true});
        foreach(var item in new[]{"Snapshots","Workspaces","Exclusions","Kit","Settings","Diagnostics","About","Protection","Restore"})
            Require(Find("DesktopNav"+item)!=null,"Missing sidebar destination.");
        var preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Studio 5.3 Data", "Preferences", "preferences-0001.srp");
        Require(!File.Exists(preferences), "Expected fresh settings.");
        const string fixtureName = "SRDesktopFixture.exe";
        var fixturePath=MakeDisposableTarget(fixtureName);
        void ChangeRule(string expected, string next)
        {
            Click("DesktopOrganize");
            Until(app, "capture exclusions field", () => Find("DesktopExclusions") is { Current.IsEnabled: true });
            var editor = (ValuePattern)Find("DesktopExclusions")!.GetCurrentPattern(ValuePattern.Pattern);
            Require(editor.Current.Value == expected, "Exclusion readback mismatch.");
            editor.SetValue(next);
            Until(app, "exclusion edit", () => editor.Current.Value == next);
        }
        bool Highlighted(string key)=>Find("DesktopNav"+key) is { } tab &&
            tab.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var p) && ((SelectionItemPattern)p).Current.IsSelected;
        Click("DesktopTransfer");
        Until(app,"recovery kit page",()=>Find("StudioPageTitle")?.Current.Name=="Recovery Kit");
        Until(app,"kit highlighted",()=>Highlighted("Kit"));
        Click("PrimaryButton");
        Until(app,"empty password keeps editor open",()=>Find("StudioPageHint")?.Current.Name.Contains("[K01]")==true &&
            Find("StudioPageTitle")?.Current.Name=="Recovery Kit" && Find("CloseButton") is {Current.IsEnabled:true});
        Click("CloseButton");
        Until(app,"kit highlight cleared",()=>!Highlighted("Kit"));
        Console.WriteLine("W02 NavigationReset 1");
        ChangeRule("", fixtureName);
        Click("PrimaryButton");
        Until(app, "protected preference saved", () => File.Exists(preferences) &&
            new FileInfo(preferences).Length > 0 && Find("DesktopOrganize") is { Current.IsEnabled: true });
        using var fixture = Process.Start(new ProcessStartInfo(fixturePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to open the fixture.");
        Until(app, "disposable window", () =>
        {
            fixture.Refresh();
            return fixture.MainWindowHandle != 0 && fixture.MainWindowTitle == "Disposable lab window";
        });
        var seedWindow = AutomationElement.FromHandle(fixture.MainWindowHandle);
        var transform = (TransformPattern)seedWindow.GetCurrentPattern(TransformPattern.Pattern);
        transform.Move(92, 110);
        transform.Resize(468, 243);
        Until(app, "seed window layout settled", () =>
        {
            var box=seedWindow.Current.BoundingRectangle;
            return Math.Abs(box.Left-92)<=8 && Math.Abs(box.Top-110)<=8 &&
                Math.Abs(box.Width-468)<=8 && Math.Abs(box.Height-243)<=8;
        });
        var expectedBounds = seedWindow.Current.BoundingRectangle;
        Require(expectedBounds.Width >= 450, "Synthetic resize failed.");
        Click("LocalCaptureStart");
        Until(app, "excluded matching fixture", () => Find("LocalCaptureStatus")?.Current.Name
            .Contains("Excluded by settings: 1") == true);
        if (Find("LocalCaptureCancel") is { Current.IsOffscreen: false }) Click("LocalCaptureCancel");
        ChangeRule(fixtureName, "");
        Click("PrimaryButton");
        Until(app, "new preference revision", () => File.Exists(preferences.Replace("0001.srp", "0002.srp")) &&
            Find("DesktopOrganize") is { Current.IsEnabled: true });
        Click("LocalCaptureStart");
        SelectionItemPattern? fixtureItem = null;
        Until(app, "owned fixture row", () =>
        {
            var choices = Find("LocalCaptureChoices");
            if (choices is null) return false;
            foreach (AutomationElement item in choices.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                if (!item.Current.Name.Contains(fixtureName, StringComparison.OrdinalIgnoreCase)) continue;
                for (var target = item; target is not null && !target.Equals(choices);
                    target = TreeWalker.ControlViewWalker.GetParent(target))
                    if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object row))
                    {
                        fixtureItem = (SelectionItemPattern)row;
                        return true;
                    }
            }
            return false;
        });
        fixtureItem!.Select();
        var consent = (TogglePattern)Find("ScheduleConsent")!.GetCurrentPattern(TogglePattern.Pattern);
        Require(consent.Current.ToggleState == ToggleState.Off, "Periodic capture must start off.");
        consent.Toggle();
        Until(app, "schedule opted in", () => consent.Current.ToggleState == ToggleState.On);
        Click("LocalCaptureSave");
        Until(app, "one application saved", () => Find("LocalCaptureStatus")?.Current.Name
            .Contains("Capture saved · Apps: 1 · Folders: 0") == true);
        Click("SchedulePause");
        Until(app, "paused", () => Find("SchedulePause")?.Current.Name == "Resume");
        Click("SchedulePause");
        Until(app, "resumed", () => Find("SchedulePause")?.Current.Name == "Pause");
        var records = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Studio 5.3 Data", "Local Captures");
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(220) && Directory.GetFiles(records, "capture-*.srse").Length == 1)
        {
            Require(!app.HasExited, "Application closed while waiting for checkpoint.");
            Thread.Sleep(1000);
        }
        Require(timer.Elapsed > TimeSpan.FromSeconds(170) &&
            Directory.GetFiles(records, "capture-*.srse").Length == 2, "Expected a three-minute checkpoint.");
        Until(app, "read back checkpoint", () => Find("ScheduleStatus")?.Current.Name.Contains("Saved") == true);
        Click("ScheduleStop");
        Until(app, "schedule stopped", () => Find("ScheduleStop") is null or { Current.IsOffscreen: true });
        Until(app,"visible reviewed checkpoint",()=>Find("DesktopStats")?.Current.Name.StartsWith("2 snapshots")==true);
        Click("DesktopCompare");
        Click("DesktopCompareApply");
        Until(app,"compare matching workspace",()=>Find("DesktopComparisonSummary")?.Current.Name=="+ 0   − 0");
        Click("CloseButton");
        Until(app,"restore enabled after save",()=>Find("LocalCaptureOpenRestore") is {Current.IsEnabled:true});
        Click("AutoControl");
        TogglePattern ReadyToggle(string id)
        {
            TogglePattern? found=null;
            Until(app,id,()=>{
                if(Find(id) is not {Current.IsEnabled:true} element || element.Current.ProcessId!=app.Id ||
                    !element.TryGetCurrentPattern(TogglePattern.Pattern,out var raw) || raw is not TogglePattern toggle) return false;
                found=toggle;
                return true;
            });
            return found!;
        }
        void Enable(string id)
        {
            var toggle=ReadyToggle(id);
            Require(toggle.Current.ToggleState == ToggleState.Off, "Unexpected automatic opt-in.");
            toggle.Toggle();
            Until(app, id, () => toggle.Current.ToggleState == ToggleState.On);
        }
        Enable("ProtectionActive");
        var switches=ReadyToggle("ProtectionChanges");
        if(switches.Current.ToggleState==ToggleState.On) switches.Toggle();
        Click("PrimaryButton");
        Until(app,"protection countdown",()=>Find("ProtectionClock")?.Current.Name.Contains("Next automatic snapshot")==true);
        timer.Restart();
        while(timer.Elapsed<TimeSpan.FromSeconds(220) && Directory.GetFiles(records,"capture-*.srse").Length==2)
        {
            Require(!app.HasExited,"Recorder exited early.");
            Thread.Sleep(1000);
        }
        Require(timer.Elapsed.TotalSeconds>165 && Directory.GetFiles(records,"capture-*.srse").Length==3,
            "Expected a separate automatic snapshot even with an unchanged workspace.");
        Until(app,"visible automatic snapshot",()=>Find("DesktopStats")?.Current.Name.StartsWith("3 snapshots")==true);
        Click("DesktopProtection");
        Until(app,"enabled automatic protection",()=>Find("ProtectionActive")!=null);
        var enabled=ReadyToggle("ProtectionActive");
        Require(enabled.Current.ToggleState==ToggleState.On,"Automatic setting lost.");
        enabled.Toggle();
        Enable("ProtectionStartup");
        Enable("ProtectionUndo");
        Click("PrimaryButton");
        Until(app, "protection saved", () => Find("LocalCaptureStatus")?.Current.Name.Contains("Protection settings saved.") == true);
        int original = fixture.Id;
        Require(fixture.CloseMainWindow() && fixture.WaitForExit(15000), "Lab window still open.");
        var undoImage = Path.Combine(AppContext.BaseDirectory, "SRUndoFixture.exe");
        using var undoFixture = Process.Start(new ProcessStartInfo(undoImage) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start safety fixture.");
        Until(app, "second disposable app", () => { undoFixture.Refresh(); return undoFixture.MainWindowTitle == "Disposable lab window"; });
        void Choose(string listId)
        {
            SelectionItemPattern? row = null;
            Until(app, "select synthetic row", () =>
            {
                if (Find(listId) is not { } list) return false;
                foreach (AutomationElement item in list.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    if (!item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern)) continue;
                    row = (SelectionItemPattern)pattern;
                    return true;
                }
                return false;
            });
            row!.Select();
        }
        void NoLaunch()
        {
            Require(Process.GetProcessesByName("SRDesktopFixture").Length == 0, "Unexpected fixture launch.");
        }
        Choose("LocalCaptureHistory");
        Click("DesktopDrill");
        Until(app, "no-launch comparison", () => Find("LocalCaptureStatus")?.Current.Name.Contains(
            "Local checks passed: 1/1. Restore review still required. No launches. " +
            "Blocked by restore path rules: 0. Not verified locally: 0. Excluded by current capture settings: 0.") == true);
        NoLaunch();
        Click("LocalCaptureOpenRestore");
        Choose("LocalRestoreChoices");
        Until(app,"review includes saved placement",()=>Find("LocalRestoreChoices")?.FindAll(TreeScope.Descendants,
            Condition.TrueCondition).Cast<AutomationElement>().Any(node=>node.Current.Name.Contains("Window position"))==true);
        string reviewedWindow = Find("LocalRestoreChoices")!.FindAll(TreeScope.Descendants,Condition.TrueCondition)
            .Cast<AutomationElement>().Select(node=>node.Current.Name).First(name=>name.Contains("Window position"));
        CheckMissing(app,Find,Click,NoLaunch,fixturePath);
        Choose("LocalRestoreChoices");
        bool savedSize=reviewedWindow.Contains(FormattableString.Invariant($"{(int)expectedBounds.Width}×{(int)expectedBounds.Height}"));
        bool savedOrigin=reviewedWindow.Contains(FormattableString.Invariant($"({(int)expectedBounds.Left},{(int)expectedBounds.Top})"));
        void Review()
        {
            Click("LocalRestoreNext");
            Until(app, "reviewed exact fixture", () => Find("LocalRestoreExactItems")?.FindFirst(
                TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, fixturePath,
                    PropertyConditionFlags.IgnoreCase)) != null && Find("LocalRestoreConsentCheck") is { Current.IsEnabled: true });
            Require(Find("LocalRestoreOpen") is { Current.IsEnabled: false, Current.Name: "Restore selected items" }, "Missing restore button or consent gate.");
            NoLaunch();
        }
        Review();
        Click("LocalRestoreBack");
        Until(app, "cancelled", () => Find("LocalRestoreStatus")?.Current.Name.Contains("Review cancelled") == true);
        NoLaunch();
        Review();
        var acknowledge = (TogglePattern)Find("LocalRestoreConsentCheck")!.GetCurrentPattern(TogglePattern.Pattern);
        Require(acknowledge.Current.ToggleState == ToggleState.Off, "Consent must start off.");
        acknowledge.Toggle();
        Until(app, "explicit consent", () => Find("LocalRestoreOpen") is { Current.IsEnabled: true });
        NoLaunch();
        Click("LocalRestoreOpen");
        Until(app, "request recorded", () => Find("LocalRestoreStatus")?.Current.Name.Contains("Windows acknowledged 1 requests. App windows observed: 1/1.") == true);
        Until(app, "reopened owned window", () =>
        {
            var processes = Process.GetProcessesByName("SRDesktopFixture");
            try
            {
                return processes.Length == 1 && processes[0].Id != original &&
                    string.Equals(processes[0].MainModule?.FileName, fixturePath, StringComparison.OrdinalIgnoreCase) &&
                    processes[0].MainWindowHandle != 0 && processes[0].MainWindowTitle == "Disposable lab window";
            }
            finally { foreach (var process in processes) process.Dispose(); }
        });
        using var reopened = Process.GetProcessesByName("SRDesktopFixture").Single();
        int differences=0;
        try
        {
            Until(app, "restored position and dimensions", () =>
            {
                reopened.Refresh();
                var box = AutomationElement.FromHandle(reopened.MainWindowHandle).Current.BoundingRectangle;
                differences=(Math.Abs(box.Left-expectedBounds.Left)<=8?0:1) |
                    (Math.Abs(box.Top-expectedBounds.Top)<=8?0:2) |
                    (Math.Abs(box.Width-expectedBounds.Width)<=8?0:4) |
                    (Math.Abs(box.Height-expectedBounds.Height)<=8?0:8);
                return differences==0;
            });
        }
        catch(TimeoutException)
        {
            // Bounded flags for the synthetic window only. Never log OS or user text.
            Console.WriteLine($"W02 LayoutMismatch {differences}");
            Console.WriteLine($"W02 CapturedShape {(savedSize?1:0)+(savedOrigin?2:0)}");
            var observedStatus=Find("LocalRestoreStatus")?.Current.Name??"";
            int code=Enumerable.Range(1,15).FirstOrDefault(i=>observedStatus.Contains(FormattableString.Invariant($"[L{i:D2}]")));
            Console.WriteLine($"W02 PlacementStatus {code}");
            var finalBox=AutomationElement.FromHandle(reopened.MainWindowHandle).Current.BoundingRectangle;
            Console.WriteLine($"W02 DefaultSize {(Math.Abs(finalBox.Width-320)<9 && Math.Abs(finalBox.Height-140)<9?1:0)}");
            if(!reopened.HasExited) reopened.CloseMainWindow();
            if(!undoFixture.HasExited) undoFixture.CloseMainWindow();
            throw;
        }
        var restoredWindow=AutomationElement.FromHandle(reopened.MainWindowHandle);
        Require(restoredWindow.TryGetCurrentPattern(WindowPattern.Pattern,out var restoredPattern) &&
            ((WindowPattern)restoredPattern).Current.WindowVisualState==WindowVisualState.Normal,
            "The normal fixture must be observed normal, not just at matching pixels.");
        Require(Find("LocalRestoreStatus")?.Current.Name.Contains("Layout verified [L01]")==true,
            "Actual normal geometry and the Studio result must agree.");
        Console.WriteLine("W02 LayoutNormalVerified 1");
        Require(string.Equals(reopened.MainModule?.FileName, fixturePath, StringComparison.OrdinalIgnoreCase) &&
            reopened.CloseMainWindow() && reopened.WaitForExit(15000), "Could not close the reopened fixture.");
        Click("LocalRestoreBack");
        Until(app, "undo checkpoint read back", () => Find("DesktopUndo") is { Current.IsEnabled: true } &&
            Directory.GetFiles(records, "capture-*.srse").Length == 4);
        Require(undoFixture.CloseMainWindow() && undoFixture.WaitForExit(15000), "Failed to close safety fixture.");
        Click("DesktopInsights");
        Until(app,"local outcome",()=>root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty,"DesktopObservedReceipt"))?.Current.Name.Contains("Windows seen 1/1")==true);
        Click("CloseButton");
        uint before = GetClipboardSequenceNumber();
        Click("LocalDesktopSupportReport");
        Until(app, "report entry", () => Find("LocalDesktopSupportCopy") is { Current.IsEnabled: false });
        Click("LocalDesktopSupportGenerate");
        Until(app, "report preview", () => Find("LocalDesktopSupportCopy") is { Current.IsEnabled: true });
        var text = Find("LocalDesktopSupportPreview")?.Current.Name?.Replace("\r\n", "\n").TrimEnd() ?? "";
        Require(text.Contains("Build revision: " + Environment.GetEnvironmentVariable("SR_TEST_REVISION")) &&
            text.Contains("Latest capture stage (this window): save returned") &&
            text.Contains("Latest restore stage (this window): requests recorded, window seen for each direct app") &&
            text.Contains("Visible outcome (your observation): unknown") &&
            !text.Contains(fixtureName, StringComparison.OrdinalIgnoreCase) && !text.Contains("Disposable lab window") &&
            !text.Contains("://") && !text.Contains('\\') && text.Length < 1000, "Unexpected report fields.");
        Console.WriteLine("Fields verified");
        Require(before == GetClipboardSequenceNumber(), "Clipboard changed before Copy.");
        Click("LocalDesktopSupportCopy");
        Until(app, "explicit copy", () => GetClipboardSequenceNumber() != before);
        bool same = false;
        var reader = new Thread(() =>
        {
            try { same = System.Windows.Clipboard.GetText().Replace("\r\n", "\n").TrimEnd() == text; }
            catch (ExternalException) { }
        });
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();
        Require(reader.Join(5000) && same, "Clipboard does not match preview.");
        var close = root.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "CloseButton"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
        if (close is not null && close.Current.ProcessId == app.Id)
            ((InvokePattern)close.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Click("DesktopUndo");
        Until(app, "review exact safety target", () => Find("LocalRestoreChoices")?.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, undoImage, PropertyConditionFlags.IgnoreCase)) != null);
        Require(Process.GetProcessesByName("SRUndoFixture").Length == 0, "Undo review issued a launch.");
        Click("LocalRestoreBack");
        Until(app,"return to dashboard",()=>Find("DesktopProtection") is {Current.IsEnabled:true});
        var results=Environment.GetEnvironmentVariable("SR_BROWSER_RESULTS")!;
        var check=Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"StudioBrowserFixture","SessionRecovery.BrowserCheck.exe"));
        using var actor=Process.Start(new ProcessStartInfo(check,"installed"){
            WorkingDirectory=results,UseShellExecute=false,CreateNoWindow=true
        }) ?? throw new InvalidOperationException();
        void Signal(string name)
        {
            Until(app,"browser fixture",()=>{
                if(File.Exists(Path.Combine(results,name))) return true;
                if(actor.HasExited) Console.WriteLine($"W02 BrowserExit {actor.ExitCode}");
                Require(!actor.HasExited,"Browser test failed.");
                return false;
            });
        }
        Signal("ready");
        Click("DesktopProtection");
        Enable("ProtectionActive");
        void Disable(string id)
        {
            var option=ReadyToggle(id);
            Require(option.Current.ToggleState==ToggleState.On,"Expected enabled option.");
            option.Toggle();
            Until(app,id,()=>option.Current.ToggleState==ToggleState.Off);
        }
        Disable("ProtectionUndo");
        AutomationElement? interval=null;
        Until(app,"interval selector",()=>(interval=Find("ProtectionInterval")) is {Current.IsEnabled:true});
        var minutes=interval!;
        ((ExpandCollapsePattern)minutes.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        Until(app,"one minute option",()=>minutes.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty,"1"))!=null);
        var firstMinute=minutes.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"1"));
        ((SelectionItemPattern)firstMinute.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        if(((ExpandCollapsePattern)minutes.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState==ExpandCollapseState.Expanded)
            ((ExpandCollapsePattern)minutes.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
        Until(app,"interval dropdown closed",()=>
            ((ExpandCollapsePattern)minutes.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState==ExpandCollapseState.Collapsed);
        Click("PrimaryButton");
        timer.Restart();
        while(timer.Elapsed.TotalSeconds<235 && Directory.GetFiles(records,"capture-*.srse").Length==4)
        {
            Require(!app.HasExited && !actor.HasExited,"Fixture unavailable.");
            Thread.Sleep(1000);
        }
        Require(Directory.GetFiles(records,"capture-*.srse").Length==5,"Automatic capture missing.");
        Until(app,"live count",()=>Find("DesktopStats")?.Current.Name.Contains("2 browser tabs")==true);
        Click("DesktopProtection");
        Disable("ProtectionActive");
        Click("PrimaryButton");
        File.WriteAllText(Path.Combine(results,"stop"),"");
        Signal("closed");
        Console.WriteLine("W02 AutomaticTabs 2");
        // The dashboard shortcut collapses on narrow screens. Choose the latest history row.
        Choose("LocalCaptureHistory");
        Click("LocalCaptureOpenRestore");
        SelectionItemPattern? browserRow=null;
        Until(app,"browser row",()=>{
            if(Find("LocalRestoreChoices") is not { } list) return false;
            foreach(AutomationElement item in list.FindAll(TreeScope.Descendants,Condition.TrueCondition))
            {
                if(!item.Current.Name.Equals(Environment.GetEnvironmentVariable("SR_TEST_BROWSER"),StringComparison.OrdinalIgnoreCase)) continue;
                for(var node=item;node!=null && !node.Equals(list);node=TreeWalker.ControlViewWalker.GetParent(node))
                    if(node.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern))
                    {
                        browserRow=(SelectionItemPattern)pattern;
                        return true;
                    }
            }
            return false;
        });
        browserRow!.Select();
        Click("LocalRestoreNext");
        Until(app,"review browser",()=>Find("LocalRestoreExactItems")?.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty,Environment.GetEnvironmentVariable("SR_TEST_BROWSER")!,
                PropertyConditionFlags.IgnoreCase))!=null);
        Require(Find("LocalRestoreOpen") is {Current.IsEnabled:false},"Browser consent gate.");
        Enable("LocalRestoreConsentCheck");
        Click("LocalRestoreOpen");
        Until(app,"browser acknowledged",()=>Find("LocalRestoreStatus")?.Current.Name.Contains("Windows acknowledged 1 requests.")==true);
        Signal("observed");
        Console.WriteLine("W02 RestoredTabs 2");
        Require(actor.WaitForExit(10000) && actor.ExitCode==0,"Reopened tabs not verified.");
        Click("LocalRestoreBack");
        Until(app,"back after browser restore",()=>Find("DesktopProtection") is {Current.IsEnabled:true});
        Click("DesktopProtection");
        Enable("ProtectionActive");
        Enable("ProtectAfterExit");
        Enable("ProtectionCrash");
        Click("PrimaryButton");
        Until(app,"background preference saved",()=>File.Exists(preferences.Replace("0001.srp","0008.srp")) &&
            Find("ProtectionClock")?.Current.Name.Contains("Protection continues")==true);
        Require(Directory.GetFiles(records,"capture-*.srse").Length==5,"Unexpected pre-close snapshot.");
    }
}
