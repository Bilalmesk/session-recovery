using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    [StructLayout(LayoutKind.Sequential)] private struct LayoutRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct LayoutPlacement
    {
        public int Length,Flags,Show,MinX,MinY,MaxX,MaxY;
        public LayoutRect Normal;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LayoutMonitor
    {
        public int Size;
        public LayoutRect Display,Work;
        public uint Flags;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint hwnd,ref LayoutPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint hwnd,ref LayoutPlacement placement);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref LayoutRect rect,uint mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor,ref LayoutMonitor info);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out LayoutRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    private static LayoutPlacement Placement(nint hwnd)
    {
        var info=new LayoutPlacement {Length=Marshal.SizeOf<LayoutPlacement>()};
        Require(GetWindowPlacement(hwnd,ref info),"No observed placement.");
        return info;
    }
    private static LayoutMonitor Monitor(LayoutRect rect)
    {
        var info=new LayoutMonitor {Size=Marshal.SizeOf<LayoutMonitor>()};
        Require(GetMonitorInfoW(MonitorFromRect(ref rect,2),ref info),"No fixture work area.");
        return info;
    }

    private static void MaximizedLayoutParity(Process app,Func<string,AutomationElement?> find,Action<string> click)
    {
        RequireDesktopLab();
        const string name="SRDesktopFixture.exe";
        string path=MakeDisposableTarget(name);
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        Require(store.List().Count==0,"Expected empty disposable history.");
        using var fixture=Process.Start(new ProcessStartInfo(path){UseShellExecute=false}) ?? throw new InvalidOperationException();
        Process? restored=null;
        try
        {
            Until(app,"owned layout fixture",()=>{fixture.Refresh();return fixture.MainWindowHandle!=0 && fixture.MainWindowTitle=="Disposable lab window";});
            nint hwnd=fixture.MainWindowHandle;
            Require(GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==(uint)fixture.Id,"Wrong fixture owner.");
            var before=Placement(hwnd);
            var monitor=Monitor(before.Normal);
            int width=monitor.Work.Right-monitor.Work.Left,height=monitor.Work.Bottom-monitor.Work.Top;
            Require(width>=640 && height>=400,"Disposable display is too small for off-edge fixture.");
            // The normal restore rectangle is partly off-screen, not wholly
            // inaccessible. Maximize the same owned window, then observe what
            // Windows actually kept, rather than trusting the requested rect.
            before.Normal=new LayoutRect {Left=monitor.Display.Left-60,Top=monitor.Display.Top+70,
                Right=monitor.Display.Left+420,Bottom=monitor.Display.Top+350};
            before.Show=3;
            Require(SetWindowPlacement(hwnd,ref before),"Cannot prepare maximized off-edge fixture.");
            Until(app,"fixture genuinely maximized",()=>IsZoomed(hwnd)&&!IsIconic(hwnd));
            var savedRect=Placement(hwnd).Normal;
            var work=Monitor(savedRect);
            int left=work.Display.Left,top=work.Display.Top;
            int right=left+work.Work.Right-work.Work.Left,bottom=top+work.Work.Bottom-work.Work.Top;
            int fittedWidth=Math.Min(savedRect.Right-savedRect.Left,right-left);
            int fittedHeight=Math.Min(savedRect.Bottom-savedRect.Top,bottom-top);
            Require(fittedWidth>=48 && fittedHeight>=32 && (savedRect.Left<left || savedRect.Top<top ||
                savedRect.Right>right || savedRect.Bottom>bottom),"Fixture did not actually require fitting.");
            int x=Math.Clamp(savedRect.Left,left,right-fittedWidth),y=Math.Clamp(savedRect.Top,top,bottom-fittedHeight);
            uint dpi=GetDpiForWindow(hwnd);
            Require(dpi>0,"Fixture DPI unavailable.");

            void Choose(string id)
            {
                SelectionItemPattern? row=null;
                Until(app,"select owned fixture",()=>{
                    if(find(id) is not { } list) return false;
                    foreach(AutomationElement item in list.FindAll(TreeScope.Descendants,Condition.TrueCondition))
                    {
                        if(!item.Current.Name.Contains(name,StringComparison.OrdinalIgnoreCase)) continue;
                        for(var parent=item;parent!=null && !parent.Equals(list);parent=TreeWalker.ControlViewWalker.GetParent(parent))
                            if(parent.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern) && pattern is SelectionItemPattern selectable)
                            {row=selectable;return true;}
                    }
                    return false;
                });
                row!.Select();
            }
            click("LocalCaptureStart");
            Choose("LocalCaptureChoices");
            click("LocalCaptureSave");
            LocalCaptureSummary? record=null;
            Until(app,"saved layout fixture",()=>{
                record=store.List().SingleOrDefault();
                return record is {Apps:1,Folders:0,SourceSha256:not null} &&
                    find("LocalCaptureStatus")?.Current.Name.Contains("Capture saved")==true;
            });
            var exact=store.Read(record!.Id,record.SourceSha256);
            var saved=exact?.Targets.Single().Context?.Position;
            Require(saved is {Maximized:true} && saved.X==savedRect.Left && saved.Y==savedRect.Top &&
                saved.Width==savedRect.Right-savedRect.Left && saved.Height==savedRect.Bottom-savedRect.Top &&
                string.Equals(exact!.Targets.Single().Path,path,StringComparison.OrdinalIgnoreCase),
                "The source did not preserve the actual maximized restore rectangle.");
            Require(fixture.CloseMainWindow() && fixture.WaitForExit(15000),"Could not close source fixture.");
            click("LocalCaptureOpenRestore");
            Choose("LocalRestoreChoices");
            click("LocalRestoreNext");
            Until(app,"reviewed maximized source",()=>find("LocalRestoreExactItems")?.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty,path,PropertyConditionFlags.IgnoreCase))!=null &&
                find("LocalRestoreConsentCheck") is {Current.IsEnabled:true});
            Require(find("LocalRestoreOpen") is {Current.IsEnabled:false},"Review is not consent.");
            var consent=(TogglePattern)find("LocalRestoreConsentCheck")!.GetCurrentPattern(TogglePattern.Pattern);
            Require(consent.Current.ToggleState==ToggleState.Off,"Consent must start off.");
            consent.Toggle();
            click("LocalRestoreOpen");
            Until(app,"observed restore",()=>find("LocalRestoreStatus")?.Current.Name.Contains("App windows observed: 1/1.")==true);
            Until(app,"owned replacement window",()=>{
                var processes=Process.GetProcessesByName("SRDesktopFixture");
                foreach(var process in processes)
                {
                    if(restored==null && process.Id!=fixture.Id && process.MainWindowHandle!=0 &&
                        string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase))
                        restored=process;
                    else process.Dispose();
                }
                return restored!=null;
            });
            restored!.Refresh();
            nint live=restored.MainWindowHandle;
            Require(GetWindowThreadProcessId(live,out uint owner)!=0 && owner==(uint)restored.Id &&
                IsZoomed(live)&&!IsIconic(live),"Replacement is not actually maximized.");
            var actual=Placement(live).Normal;
            Require(actual.Left==x && actual.Top==y && actual.Right==x+fittedWidth && actual.Bottom==y+fittedHeight,
                "Observed normal restore rectangle is not the independently fitted rectangle.");
            Require(GetDpiForWindow(live)==dpi && GetWindowRect(live,out var bounds) &&
                bounds.Left<work.Work.Right && bounds.Right>work.Work.Left &&
                bounds.Top<work.Work.Bottom && bounds.Bottom>work.Work.Top,"Replacement is not reachable on the measured display.");
            Require(find("LocalRestoreStatus")?.Current.Name.Contains("Layout fitted to display [L10]")==true,
                "Studio must label measured fitted maximize as fitted, not exact.");
            Console.WriteLine("W02 LayoutFittedMaximized 1");
            click("LocalRestoreBack");
        }
        finally
        {
            if(restored!=null)
            {
                using(restored) if(!restored.HasExited) Require(restored.CloseMainWindow()&&restored.WaitForExit(15000),"Could not close replacement fixture.");
            }
            if(!fixture.HasExited) Require(fixture.CloseMainWindow()&&fixture.WaitForExit(15000),"Could not close source fixture.");
        }
    }
}
