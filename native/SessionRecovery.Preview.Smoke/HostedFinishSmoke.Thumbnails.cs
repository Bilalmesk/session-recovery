using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint { public int X,Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc,int x,int y);

    // Only the bounding rectangle of an owned, visible synthetic thumbnail
    // is sampled, never a desktop screenshot or unrelated window. The three
    // distinctive fixture colors are tested in memory; no pixel is logged.
    private static bool RenderedBands(Process app,AutomationElement image)
    {
        if(image.Current.ProcessId!=app.Id || image.Current.IsOffscreen) return false;
        var bounds=image.Current.BoundingRectangle;
        if(bounds.Width<60 || bounds.Height<36 || bounds.IsEmpty) return false;
        _=SetForegroundWindow(app.MainWindowHandle);
        var dc=GetDC(0);
        if(dc==0) return false;
        int red=0,green=0,blue=0;
        try
        {
            for(int y=1;y<9;y++)
                for(int x=1;x<15;x++)
                {
                    var point=new PixelPoint {X=(int)(bounds.Left+bounds.Width*x/15),Y=(int)(bounds.Top+bounds.Height*y/9)};
                    if(GetWindowThreadProcessId(WindowFromPoint(point),out uint owner)==0 || owner!=(uint)app.Id)
                        return false;
                    uint color=GetPixel(dc,point.X,point.Y);
                    if(color==uint.MaxValue) return false;
                    uint r=color&255,g=(color>>8)&255,b=(color>>16)&255;
                    if(r>180 && g<90 && b<90) red++;
                    if(g>180 && r<90 && b<90) green++;
                    if(b>180 && r<90 && g<90) blue++;
                }
        }
        finally { _=ReleaseDC(0,dc); }
        return red>=4 && green>=4 && blue>=4;
    }

    private static void ThumbnailParity(Process app,AutomationElement root,Func<string,AutomationElement?> find,Action<string> click)
    {
        RequireDesktopLab();
        const string fixtureName="SRDesktopFixture.exe";
        string path=MakeDisposableTarget(fixtureName);
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        Require(store.List().Count==0,"Expected an empty disposable capture store.");
        Console.WriteLine("W02 ThumbnailStep 1");
        using var fixture=Process.Start(new ProcessStartInfo(path){UseShellExecute=false}) ?? throw new InvalidOperationException();
        try
        {
            Until(app,"owned colored fixture",()=>{fixture.Refresh();return fixture.MainWindowHandle!=0 && fixture.MainWindowTitle=="Disposable lab window";});
            Console.WriteLine("W02 ThumbnailStep 2");
            var target=AutomationElement.FromHandle(fixture.MainWindowHandle);
            var transform=(TransformPattern)target.GetCurrentPattern(TransformPattern.Pattern);
            transform.Move(92,110);
            transform.Resize(468,243);
            if(root.Current.BoundingRectangle.Width<780 && root.TryGetCurrentPattern(WindowPattern.Pattern,out var shellState))
                ((WindowPattern)shellState).SetWindowVisualState(WindowVisualState.Maximized);
            Until(app,"capture controls ready",()=>find("LocalCaptureStart") is {Current.IsEnabled:true,Current.IsOffscreen:false});

            void TogglePreviews(bool enabled)
            {
                Console.WriteLine("W02 ThumbnailStep "+(enabled?21:20));
                click("DesktopProtection");
                Until(app,"preview preference",()=>find("Thumbnails") is {Current.IsEnabled:true});
                Console.WriteLine("W02 ThumbnailStep 22");
                var toggle=(TogglePattern)find("Thumbnails")!.GetCurrentPattern(TogglePattern.Pattern);
                if((toggle.Current.ToggleState==ToggleState.On)!=enabled) toggle.Toggle();
                Require((toggle.Current.ToggleState==ToggleState.On)==enabled,"Preview preference did not change.");
                click("PrimaryButton");
                Until(app,"preference saved",()=>DesktopPreferenceStore.ForCurrentUser().Read().Protection.Thumbnails==enabled &&
                    find("DesktopProtection") is {Current.IsEnabled:true,Current.IsOffscreen:false});
                Console.WriteLine("W02 ThumbnailStep 23");
            }
            LocalCaptureSummary Capture(bool schedule,string? browserPath=null)
            {
                var expectedPath=browserPath??path;
                var name=Path.GetFileName(expectedPath);
                var previous=store.List().Select(row=>row.Id).ToHashSet();
                Console.WriteLine("W02 ThumbnailStep 11");
                click("LocalCaptureStart");
                void ChooseTarget()
                {
                SelectionItemPattern? chosen=null;
                Until(app,"only owned fixture selected",()=>{
                    var choices=find("LocalCaptureChoices");
                    if(choices==null) return false;
                    foreach(AutomationElement item in choices.FindAll(TreeScope.Descendants,Condition.TrueCondition))
                    {
                        if(!item.Current.Name.Contains(name,StringComparison.OrdinalIgnoreCase)) continue;
                        for(var parent=item;parent!=null && !parent.Equals(choices);parent=TreeWalker.ControlViewWalker.GetParent(parent))
                            if(parent.TryGetCurrentPattern(SelectionItemPattern.Pattern,out object row))
                            {chosen=(SelectionItemPattern)row;return true;}
                    }
                    return false;
                });
                chosen!.Select();
                }
                ChooseTarget();
                Console.WriteLine("W02 ThumbnailStep 12");
                if(browserPath!=null && find("RetryBrowserTabs") is {Current.IsOffscreen:false,Current.IsEnabled:true})
                {
                    click("RetryBrowserTabs");
                    Until(app,"browser retry complete",()=>find("LocalCaptureChoices") is {Current.IsEnabled:true});
                    ChooseTarget();
                }
                var consent=(TogglePattern)find("ScheduleConsent")!.GetCurrentPattern(TogglePattern.Pattern);
                if((consent.Current.ToggleState==ToggleState.On)!=schedule) consent.Toggle();
                click("LocalCaptureSave");
                Console.WriteLine("W02 ThumbnailStep 13");
                LocalCaptureSummary? saved=null;
                Until(app,"manual capture saved",()=>{
                    saved=store.List().SingleOrDefault(row=>!previous.Contains(row.Id));
                    return saved is {Apps:1,Folders:0,SourceSha256:not null} &&
                        find("LocalCaptureStart") is {Current.IsEnabled:true,Current.IsOffscreen:false};
                });
                var exact=store.Read(saved!.Id,saved.SourceSha256);
                Require(exact?.Targets.Count==1 && string.Equals(exact.Targets[0].Path,expectedPath,StringComparison.OrdinalIgnoreCase),
                    "Unexpected capture target.");
                Console.WriteLine("W02 ThumbnailStep 14");
                return saved;
            }
            void Snapshots()
            {
                Console.WriteLine("W02 ThumbnailStep 31");
                if(find("DesktopPageTitle")?.Current.Name!="Snapshots")
                {
                    // The sidebar is the normal entry; the dashboard shortcut
                    // is intentionally hidden on smaller windows.
                    var nav=find("DesktopNavSnapshots");
                    if(nav is {Current.IsEnabled:true,Current.IsOffscreen:false} &&
                        nav.TryGetCurrentPattern(InvokePattern.Pattern,out var invoke))
                        ((InvokePattern)invoke).Invoke();
                    else if(find("DesktopShowHistory") is {Current.IsEnabled:true,Current.IsOffscreen:false}) click("DesktopShowHistory");
                    else if(nav is {Current.IsEnabled:true,Current.IsOffscreen:false} &&
                        nav.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var select))
                        ((SelectionItemPattern)select).Select();
                    else throw new InvalidOperationException("No accessible snapshot navigation.");
                }
                Until(app,"snapshots visible",()=>find("DesktopPageTitle")?.Current.Name=="Snapshots");
                Console.WriteLine("W02 ThumbnailStep 32");
            }
            void Select(LocalCaptureSummary capture)
            {
                Snapshots();
                var rows=store.List().ToArray();
                Console.WriteLine("W02 ThumbnailStep 33");
                var index=Array.FindIndex(rows,row=>row.Id==capture.Id);
                Require(index>=0 && rows[index].SourceSha256==capture.SourceSha256,"Capture changed.");
                Until(app,"history rows available",()=>find("LocalCaptureHistory")?.FindAll(TreeScope.Descendants,Condition.TrueCondition)
                    .Cast<AutomationElement>().Count(item=>item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _))==rows.Length);
                var choices=find("LocalCaptureHistory")!.FindAll(TreeScope.Descendants,Condition.TrueCondition)
                    .Cast<AutomationElement>().Where(item=>item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _)).ToArray();
                var selection=(SelectionItemPattern)choices[index].GetCurrentPattern(SelectionItemPattern.Pattern);
                selection.Select();
                Until(app,"exact history row selected",()=>selection.Current.IsSelected);
                Console.WriteLine("W02 ThumbnailStep 34");
            }
            AutomationElement? Preview()=>root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty,"Saved window preview"));
            void Readback(LocalCaptureSummary record,int want)
            {
                var data=store.ReadWindowPreviews(record.Id,record.SourceSha256!);
                try
                {
                    Require(data.Length==want,"Unexpected protected preview count.");
                    if(want==1)
                    {
                        int red=0,green=0,blue=0;
                        var bytes=data[0];
                        for(int i=0;i+3<bytes.Length;i+=4)
                        {
                            if(bytes[i+3]!=255) continue;
                            if(bytes[i+2]>180 && bytes[i+1]<90 && bytes[i]<90) red++;
                            if(bytes[i+1]>180 && bytes[i+2]<90 && bytes[i]<90) green++;
                            if(bytes[i]>180 && bytes[i+1]<90 && bytes[i+2]<90) blue++;
                        }
                        Require(red>100 && green>100 && blue>100,"Protected preview must contain the owned fixture's three bands.");
                    }
                }
                finally {foreach(var bytes in data) CryptographicOperations.ZeroMemory(bytes);}
            }
            void Visible(LocalCaptureSummary row)
            {
                Select(row);
                Until(app,"fixture colors rendered in Studio",()=>Preview() is { } image && RenderedBands(app,image));
            }
            void Hidden(LocalCaptureSummary row)
            {
                Select(row);
                Thread.Sleep(750);
                Require(Preview() is null or {Current.IsOffscreen:true},"Unexpected preview in Studio.");
            }

            Console.WriteLine("W02 ThumbnailStep 10");
            var off=Capture(false);
            Readback(off,0);
            Console.WriteLine("W02 ThumbnailStep 15");
            TogglePreviews(true);
            Hidden(off); // enabling cannot reveal a preview that was never saved.
            Console.WriteLine("W02 ThumbnailOff 1");

            void Exclusion(string next)
            {
                click("DesktopOrganize");
                Until(app,"exclusion field",()=>find("DesktopExclusions") is {Current.IsEnabled:true});
                var input=(ValuePattern)find("DesktopExclusions")!.GetCurrentPattern(ValuePattern.Pattern);
                input.SetValue(next);
                click("PrimaryButton");
                Until(app,"exclusion saved",()=>DesktopPreferenceStore.ForCurrentUser().Read().Exclusions.Contains(fixtureName)==(next==fixtureName) &&
                    find("DesktopOrganize") is {Current.IsEnabled:true,Current.IsOffscreen:false});
            }
            Exclusion(fixtureName);
            click("LocalCaptureStart");
            Until(app,"excluded preview fixture",()=>find("LocalCaptureStatus")?.Current.Name.Contains("Excluded by settings: 1")==true);
            if(find("LocalCaptureCancel") is {Current.IsOffscreen:false}) click("LocalCaptureCancel");
            Require(store.List().Count==1,"Exclusion unexpectedly created a capture.");
            Exclusion("");
            Console.WriteLine("W02 ThumbnailExcluded 1");

            Console.WriteLine("W02 ThumbnailStep 40");
            var manual=Capture(true);
            Readback(manual,1);
            Visible(manual);
            Console.WriteLine("W02 ThumbnailManualColors 1");
            var previous=store.List().Select(row=>row.Id).ToHashSet();
            LocalCaptureSummary? periodic=null;
            var timer=Stopwatch.StartNew();
            while(timer.Elapsed<TimeSpan.FromSeconds(230))
            {
                Require(!app.HasExited,"Studio exited during checkpoint.");
                periodic=store.List().SingleOrDefault(row=>!previous.Contains(row.Id));
                if(periodic!=null) break;
                Thread.Sleep(1000);
            }
            Require(periodic is {SourceSha256:not null} && timer.Elapsed>TimeSpan.FromSeconds(100),"Periodic capture missing.");
            click("ScheduleStop");
            Until(app,"periodic capture stopped",()=>find("ScheduleStop") is null or {Current.IsOffscreen:true});
            Readback(periodic!,0);
            Hidden(periodic!);
            Console.WriteLine("W02 ThumbnailPeriodic 1");

            TogglePreviews(false);
            Hidden(manual); // hiding does not delete or rewrite the exact capture.
            Readback(manual,1);
            TogglePreviews(true);
            Visible(manual);
            Readback(manual,1);
            Hidden(off);
            Require(store.List().Any(row=>row.Id==manual.Id && row.SourceSha256==manual.SourceSha256),"Saved capture was rewritten.");
            Console.WriteLine("W02 ThumbnailToggleRetention 1");

            // Previewing a support report must not leak fixture pixels, paths,
            // captions or clipboard data. Only a bounded text report is read.
            var beforeClipboard=GetClipboardSequenceNumber();
            click("LocalDesktopSupportReport");
            click("LocalDesktopSupportGenerate");
            Until(app,"support report preview",()=>find("LocalDesktopSupportCopy") is {Current.IsEnabled:true});
            var report=find("LocalDesktopSupportPreview")?.Current.Name??"";
            Require(report.Length is >0 and <1000 && !report.Contains(fixtureName,StringComparison.OrdinalIgnoreCase) &&
                !report.Contains("Disposable lab window") && !report.Contains("data:image",StringComparison.OrdinalIgnoreCase) &&
                GetClipboardSequenceNumber()==beforeClipboard,"Unexpected support report content or clipboard write.");
            click("CloseButton");
            Console.WriteLine("W02 ThumbnailReportPrivacy 1");

            // Same real, local-only browser actor as the installed recovery
            // suite, but this test stops after manual capture, without restore.
            var results=Environment.GetEnvironmentVariable("SR_BROWSER_RESULTS")!;
            var browserPath=Environment.GetEnvironmentVariable("SR_TEST_BROWSER")!;
            var actorPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"StudioBrowserFixture","SessionRecovery.BrowserCheck.exe");
            Require(Path.IsPathFullyQualified(browserPath) && File.Exists(browserPath) &&
                Path.IsPathFullyQualified(results) && Directory.Exists(results),"Missing disposable browser fixture.");
            // A fresh disposable profile already starts in Smart mode. The
            // earlier thumbnail preference changes must not alter that mode.
            // Verify both durable settings before exercising the real browser;
            // no unrelated accessibility dropdown interaction is needed.
            var policy=DesktopPreferenceStore.ForCurrentUser().Read().Protection;
            Require(policy.Browser==1 && policy.Thumbnails,
                "Expected Smart browser capture with manual previews enabled.");
            Console.WriteLine("W02 ThumbnailStep 51");
            using var actor=Process.Start(new ProcessStartInfo(actorPath,"installed-thumbnails")
                {WorkingDirectory=results,UseShellExecute=false,CreateNoWindow=true}) ?? throw new InvalidOperationException();
            Console.WriteLine("W02 ThumbnailStep 52");
            try
            {
                Until(app,"disposable browser ready",()=>{
                    if(actor.HasExited) Console.WriteLine($"W02 BrowserExit {actor.ExitCode}");
                    Require(!actor.HasExited,"Browser actor stopped before capture.");
                    return File.Exists(Path.Combine(results,"ready"));
                });
                Console.WriteLine("W02 ThumbnailStep 53");
                var browser=Capture(false,browserPath);
                Require(browser.Browsers==1,"Expected one real synthetic browser capture.");
                Console.WriteLine("W02 ThumbnailStep 54");
                Readback(browser,0);
                Hidden(browser);
                Console.WriteLine("W02 ThumbnailBrowser 1");
            }
            finally
            {
                File.WriteAllText(Path.Combine(results,"stop"),"");
                Console.WriteLine("W02 ThumbnailCleanupStage 1");
                // Closing the persistent browser can take longer after another
                // separate installed scenario. Require a normal exit and its
                // closed marker; never treat a timeout as a pass.
                bool actorExited=actor.WaitForExit(45000);
                Console.WriteLine($"W02 ThumbnailActorExited {(actorExited?1:0)}");
                if(actorExited) Console.WriteLine($"W02 ThumbnailActorExit {unchecked((uint)actor.ExitCode)}");
                Require(actorExited && actor.ExitCode==0 && File.Exists(Path.Combine(results,"closed")),"Browser actor did not close normally.");
                Console.WriteLine("W02 ThumbnailCleanupStage 2");
            }
        }
        finally
        {
            Console.WriteLine("W02 ThumbnailCleanupStage 3");
            if(!fixture.HasExited)
            {
                bool requested=fixture.CloseMainWindow();
                Console.WriteLine($"W02 ThumbnailFixtureClose {(requested?1:0)}");
                bool fixtureExited=fixture.WaitForExit(15000);
                Console.WriteLine($"W02 ThumbnailFixtureExited {(fixtureExited?1:0)}");
                Require(requested && fixtureExited,"Could not close owned fixture.");
            }
            Console.WriteLine("W02 ThumbnailCleanupStage 4");
        }
    }
}
