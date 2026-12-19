using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SessionRecovery.Core;

// Manual review and enabled automatic protection. Stay in the browser frame, never descend into a web document.
[SupportedOSPlatform("windows")]
internal static class NativeBrowserTabs
{
    [ComImport,Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class Automation { }
    [ComImport,Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Client
    {
        void Compare(); void CompareIds(); void Root();
        Element ElementFromHandle(nint hwnd);
        void Point(); void Focus(); void BuildRoot(); void BuildHandle(); void BuildPoint(); void BuildFocus(); void CreateWalker();
        Walker ControlView();
    }

    [ComImport,Guid("4042c624-389c-4afc-a630-9df854a541fc"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Walker
    {
        void Parent();
        Element? First(Element parent);
        void Last();
        Element? Next(Element current);
    }
    [ComImport,Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Element
    {
        void Focus(); void RuntimeId(); void FindFirst(); void FindAll(); void FindFirstCache(); void FindAllCache(); void Updated();
        [return:MarshalAs(UnmanagedType.Struct)] object Property(int property);
        void Ex(); void Cached(); void CachedEx(); void PatternAs(); void CachedAs();
        [return:MarshalAs(UnmanagedType.IUnknown)] object Pattern(int id);
    }
    [ComImport,Guid("a8efa66a-0fda-421a-9194-38021f3578ea"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Selection { void Select(); }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd,uint relation);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback,nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    private static uint? InputTick()
    {
        var input=new LastInput { Size=(uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) ? input.Tick : null;
    }
    private delegate bool Callback(nint hwnd,nint data);
    private static readonly string[] PrivateMarkers=["incognito","private window","inprivate","private browsing","private with tor","guest","privée","privado","privatfenster","privates fenster","anónima","anonima","تصفح خاص","التصفح المتخفي","نافذة خاصة","隐身","無痕","シークレット","инкогнито"];

    internal static string Read(string image,string[] blocked,bool dedup,CancellationToken token,Action<string>? trace=null)
    {
        if(!BrowserProfiles.Supported(image) || BrowserProfiles.Gecko(image)) return "";
        var output=new StringBuilder();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var handles=new List<nint>();
        EnumWindows((h,_)=>{
            if(IsWindowVisible(h) && !IsIconic(h) && GetWindow(h,4)==0) handles.Add(h);
            return handles.Count<512;
        },0);
        int group=0,count=0;
        var watch=Stopwatch.StartNew();
        foreach(var hwnd in handles)
        {
            if(group==20 || count>=150 || watch.Elapsed.TotalSeconds>18) break;
            if(GetWindowThreadProcessId(hwnd,out var pid)==0) continue;
            try
            {
                using var proc=Process.GetProcessById((int)pid);
                if(!string.Equals(proc.MainModule?.FileName,image,StringComparison.OrdinalIgnoreCase)) continue;
                bool Current()=>!proc.HasExited && GetWindowThreadProcessId(hwnd,out var actual)!=0 && actual==pid;
                if(!Current()) continue;
                var client=(Client)new Automation();
                var frame=client.ElementFromHandle(hwnd);
                var walker=client.ControlView();
                var tabs=new List<Element>();
                Element? bar=null;
                bool excluded=false;
                int nodes=0;
                void Visit(Element element,int depth,bool toolbar)
                {
                    if(excluded || depth>22 || ++nodes>800) return;
                    token.ThrowIfCancellationRequested();
                    int kind=(int)element.Property(30003);
                    if(kind==50030) return;
                    if(kind==50019) { tabs.Add(element); return; }
                    if(kind==50004)
                    {
                        if(toolbar && element.Property(30019) is false &&
                            element.Property(30012) is string cls && cls.Contains("Omnibox",StringComparison.OrdinalIgnoreCase))
                            bar=element;
                        return;
                    }
                    if(kind is 50000 or 50032 or 50020 || depth==0)
                    {
                        var label=element.Property(30005) as string ?? "";
                        if(PrivateMarkers.Any(m=>label.Contains(m,StringComparison.OrdinalIgnoreCase))) {excluded=true;return;}
                    }
                    for(var child=walker.First(element);child!=null && nodes<800 && !excluded;child=walker.Next(child))
                        Visit(child,depth+1,toolbar || kind==50021);
                }
                Visit(frame,0,false);
                trace?.Invoke($"Browser frame controls={nodes} tabs={tabs.Count} address={bar!=null} excluded={excluded}");
                if(excluded || bar==null || tabs.Count is 0 or >150 || nodes>=800) continue;
                static bool Active(Element tab)=>tab.Property(30079) is true || tab.Property(30096) is int flags && (flags&2)!=0;
                var initial=tabs.SingleOrDefault(Active);
                trace?.Invoke($"Browser frame initial={initial!=null} editing={bar.Property(30008) is true}");
                if(initial==null || bar.Property(30008) is true || InputTick() is not uint idle) continue;
                // Selecting a background tab can itself focus the omnibox. Stop on real input.
                bool Interrupted()=>InputTick()!=idle;
                static void Select(Element tab)=>((Selection)tab.Pattern(10010)).Select();
                string Address()=>bar.Property(30045) as string ?? bar.Property(30093) as string ?? "";
                int before=count;
                try
                {
                    foreach(var tab in tabs)
                    {
                        token.ThrowIfCancellationRequested();
                        if(!Current() || Interrupted() || watch.Elapsed.TotalSeconds>18 || count>=150) break;
                        string previous=Address();
                        if(!Active(tab))
                        {
                            Select(tab);
                            for(int i=0;i<16;i++)
                            {
                                Thread.Sleep(25);
                                if(Active(tab) && Address()!=previous) break;
                            }
                            if(!Active(tab)) break;
                        }
                        if(Interrupted()) break;
                        string value=Address();
                        var legacy=bar.Property(30093) as string ?? "";
                        trace?.Invoke($"Browser frame address present={value.Length>0} scheme={value.Contains("://")} legacy scheme={legacy.Contains("://")}");
                        if(!value.Contains("://") && legacy.Contains("://")) value=legacy;
                        // Chromium elides HTTP for local development pages, including the port.
                        if(value.StartsWith("127.0.0.1:",StringComparison.Ordinal) &&
                            value.Split('/')[0][10..].All(char.IsAsciiDigit)) value="http://"+value;
                        if(!value.Contains("://") && !value.Any(char.IsWhiteSpace) && value.Split('/')[0].Contains('.') &&
                            !value.Contains('@') && !value.Contains(':')) value="https://"+value;
                        if(!BrowserSessionUrl.TryProject(value,out var url) || BrowserProfiles.Excluded(url,blocked) ||
                            dedup && !seen.Add(url)) continue;
                        if(output.Length+url.Length>20000) break;
                        output.Append(FormattableString.Invariant($"{group}\t{url}\n"));
                        count++;
                    }
                }
                finally {if(Current() && !Interrupted() && !Active(initial)) Select(initial);}
                if(count>before) group++;
            }
            catch(Exception ex) when(ex is not (OutOfMemoryException or OperationCanceledException))
            {trace?.Invoke("Browser frame check "+ex.GetType().Name);}
        }
        return output.ToString().TrimEnd('\n');
    }
}
