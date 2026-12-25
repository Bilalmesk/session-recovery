using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using SessionRecovery.Core;

if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Hosted Windows only."); return 64; }
try { await SiblingLab.Run(args); return 0; }
catch (Exception e) when (e is not OutOfMemoryException)
{
    // Exception type only: never emit a path, caption, HWND, or unrelated process information.
    Console.Error.WriteLine("FAIL sibling lab: " + e.GetType().Name);
    return 1;
}

[SupportedOSPlatform("windows")]
internal static class SiblingLab
{
    private const string FixtureExe="SROwnedSiblingFixture.exe", HarnessExe="SessionRecovery.Contracts.exe";
    private const string Ready="SR-SIBLING-READY";
    private static readonly TimeSpan ScanBound=TimeSpan.FromSeconds(40);
    private enum Color { Red, Blue, Green }
    private static void Check(bool value,string tag)
    {
        Console.WriteLine((value?"PASS ":"FAIL ")+tag);
        if (!value) throw new InvalidOperationException(tag);
    }
    private static string Need(string key)=>Environment.GetEnvironmentVariable(key)??throw new InvalidOperationException();
    private static bool IsClientLane => Need("GITHUB_HEAD_REF")=="dot/windows11-arm-client-lab";
    private static void Guard()
    {
        using var account=WindowsIdentity.GetCurrent();
        using var self=Process.GetCurrentProcess();
        var route=(Need("GITHUB_HEAD_REF"),Need("GITHUB_JOB"),Need("GITHUB_WORKFLOW_REF"));
        var prefix="Bilalmesk/session-recovery/.github/workflows/";
        var suffix="@"+Need("GITHUB_REF");
        bool approvedRoute=route==("dot/native-sibling-window-hints","sibling-window-lab",prefix+"native-sibling-window-lab.yml"+suffix) ||
            route==("dot/windows11-arm-client-lab","windows11-arm-client",prefix+"windows11-arm-client-lab.yml"+suffix);
        if (Need("GITHUB_ACTIONS")!="true" || Need("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Need("GITHUB_REPOSITORY")!="Bilalmesk/session-recovery" || Need("GITHUB_EVENT_NAME")!="pull_request" ||
            !approvedRoute || Need("GITHUB_BASE_REF")!="main" ||
            !System.Text.RegularExpressions.Regex.IsMatch(Need("GITHUB_REF"),@"\Arefs/pull/[1-9][0-9]*/merge\z") ||
            !System.Text.RegularExpressions.Regex.IsMatch(Need("GITHUB_SHA"),@"\A[0-9a-f]{40}\z") ||
            Need("SR_SIBLING_SCOPE")!="1" || account.User?.Value!=Need("SR_SIBLING_SID") ||
            !System.Text.RegularExpressions.Regex.IsMatch(Environment.UserName,@"\AsrSibling[0-9a-f]{8}\z") ||
            new WindowsPrincipal(account).IsInRole(WindowsBuiltInRole.Administrator) ||
            !Environment.UserInteractive || !Environment.Is64BitProcess || self.SessionId==0) throw new InvalidOperationException();
        if (IsClientLane && (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000) ||
            RuntimeInformation.OSArchitecture!=Architecture.Arm64 || RuntimeInformation.ProcessArchitecture!=Architecture.Arm64 ||
            !string.Equals(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\ProductOptions","ProductType",null) as string,
                "WinNT",StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException();
        var registered=(string?)Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\"+account.User.Value,
            "ProfileImagePath",null);
        if (registered is null || !Path.GetFileName(registered).StartsWith(Environment.UserName,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(registered,"AppData","Local"),StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
                Path.Combine(registered,"AppData","Local","Temp"),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        LocalCapturePath.CheckOrdinaryPath(registered,false);
        LocalCapturePath.CheckOrdinaryPath(Path.GetTempPath(),false);
    }

    internal static async Task Run(string[] args)
    {
        Guard();
        if (args is ["--fixture",var mode] && mode is "pair" or "separate")
        {
            if (!string.Equals(Environment.ProcessPath,Path.Combine(AppContext.BaseDirectory,FixtureExe),StringComparison.OrdinalIgnoreCase) ||
                !Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!
                    .Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).StartsWith("sr-sibling-",StringComparison.Ordinal) ||
                !Guid.TryParseExact(Need("SR_SIBLING_NONCE"),"N",out var nonce) ||
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"scope.txt"))!=nonce.ToString("N"))
                throw new InvalidOperationException();
            Fixture(mode);
            return;
        }
        if (args.Length!=0 || !string.Equals(Environment.ProcessPath,Path.Combine(AppContext.BaseDirectory,HarnessExe),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        if (IsClientLane) Check(true,"native-windows-client-arm64"); // Guard checked the actual process and OS, not a runner label.
        var profile=CaptureProfilePaths.ForCurrentWindowsUser(CaptureDataProfile.DesktopTest);
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string productRoot=Path.Combine(local,"Bilalmesk");
        if (Directory.Exists(productRoot) || File.Exists(productRoot) ||
            Directory.Exists(Path.Combine(local,"SessionRecovery")) || File.Exists(Path.Combine(local,"SessionRecovery")))
            throw new InvalidOperationException();
        string fixtureRoot=Directory.CreateTempSubdirectory("sr-sibling-").FullName;
        LocalCapturePath.CheckOrdinaryPath(fixtureRoot,false);
        var children=new List<Child>();
        var ownedFiles=new List<string>();
        try
        {
            string nonceText=Guid.NewGuid().ToString("N");
            ownedFiles.Add(Path.Combine(fixtureRoot,"scope.txt"));
            File.WriteAllText(ownedFiles[^1],nonceText);
            foreach (var file in new[]{HarnessExe,"SessionRecovery.Contracts.dll","SessionRecovery.Contracts.deps.json",
                "SessionRecovery.Contracts.runtimeconfig.json","SessionRecovery.Core.dll","System.Security.Cryptography.ProtectedData.dll"})
            {
                string source=Path.Combine(AppContext.BaseDirectory,file);
                // The framework may supply ProtectedData instead of a loose assembly.
                if (file=="System.Security.Cryptography.ProtectedData.dll" && !File.Exists(source)) continue;
                string dest=Path.Combine(fixtureRoot,file==HarnessExe?FixtureExe:file);
                ownedFiles.Add(dest);
                File.Copy(source,dest);
                if (!SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(dest))))
                    throw new InvalidOperationException();
            }
            var prefs=DesktopPreferenceStore.ForCurrentUser();
            void SetHints(bool enabled)
            {
                var old=prefs.Read();
                prefs.Write(old with {Revision=old.Revision+1,Protection=new DesktopProtection {
                    Unsaved=enabled,Layout=true,Thumbnails=true,Browser=0,Documents=false,Media=false}});
            }
            SetHints(true);
            var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
            string expected=Path.Combine(fixtureRoot,FixtureExe);
            async Task<(LocalCaptureService Service,LocalCaptureDraft Draft,int Index,LocalCaptureTarget Target)> Discover()
            {
                var service=LocalCaptureService.OpenForReview(CaptureDataProfile.DesktopTest);
                var clock=Stopwatch.StartNew();
                var draft=await service.DiscoverAsync().WaitAsync(ScanBound);
                Check(clock.Elapsed<ScanBound && !draft.Limited,"scan-bounded");
                var matches=draft.Targets.Select((target,i)=>(target,i))
                    .Where(x=>x.target.Path.Equals(expected,StringComparison.OrdinalIgnoreCase)).ToArray();
                Check(matches.Length==1,"one-owned-review-row");
                return(service,draft,matches[0].i,matches[0].target);
            }
            async Task<Child> Spawn(string mode)
            {
                var child=await Child.Start(expected,nonceText,mode);
                children.Add(child);
                return child;
            }
            var pair=await Spawn("pair");
            {
                Check(pair.Second!=0 && pair.Box(pair.First)!=pair.Box(pair.Second),"two-owned-distinct-geometry");
                var baseline=await Discover();
                Check(baseline.Target.Context is {Unsaved:false},"clean-clean");
                bool firstIsRed=baseline.Target.Context?.Position==pair.Box(pair.First);
                nint primary=firstIsRed?pair.First:pair.Second, secondary=firstIsRed?pair.Second:pair.First;
                Check(baseline.Target.Context?.Position==pair.Box(primary),"first-geometry-observed");
                await pair.Command(firstIsRed?"blue-dirty":"red-dirty");
                var marked=await Discover();
                Check(marked.Target.Context is {Unsaved:true} && marked.Target.Context.Position==pair.Box(primary) &&
                    marked.Target.Context.Resources==baseline.Target.Context!.Resources,"dirty-sibling-first-geometry");
                Check(pair.Box(primary)!=pair.Box(secondary),"original-and-sibling-still-distinct");
                var saved=await marked.Service.SaveAsync(marked.Draft,[marked.Index]).WaitAsync(TimeSpan.FromSeconds(12));
                var reopened=store.Read(saved.Id,saved.SourceSha256);
                Check(reopened?.Targets.Count==1 && reopened.Targets[0]==marked.Target && reopened.Targets[0].Context?.Position==pair.Box(primary),
                    "protected-exact-review-roundtrip");
                var thumbnails=store.ReadWindowPreviews(saved.Id,saved.SourceSha256);
                try
                {
                    Check(thumbnails.Length==1 && HasColor(thumbnails[0],firstIsRed?Color.Red:Color.Blue) &&
                        !HasColor(thumbnails[0],firstIsRed?Color.Blue:Color.Red),"original-window-thumbnail-color");
                }
                finally { foreach(var image in thumbnails) CryptographicOperations.ZeroMemory(image); }
                Check(store.List().Count==1,"only-synthetic-record");
                SetHints(false);
                var disabled=await Discover();
                Check(disabled.Target.Context is {Unsaved:false} && disabled.Target.Context.Position==pair.Box(primary),"disabled-hints");
                SetHints(true);
                await pair.Command("clean");
                var other=await Spawn("separate");
                Check(other.Process.Id!=pair.Process.Id && other.Box(other.First)!=pair.Box(primary),"different-process-same-image");
                await pair.Command(firstIsRed?"red-top":"blue-top");
                var negative=await Discover();
                Check(negative.Target.Context is {Unsaved:false} && negative.Target.Context.Position==pair.Box(primary),
                    "marked-different-process-does-not-taint-first");
                await other.Close();
                using(var cancelled=new CancellationTokenSource())
                {
                    cancelled.Cancel();
                    try { await marked.Service.DiscoverAsync(cancelled.Token); throw new InvalidOperationException(); }
                    catch(OperationCanceledException) { Check(true,"pre-cancel-discovery"); }
                    try { await marked.Service.SaveAsync(marked.Draft,[marked.Index],cancelled.Token); throw new InvalidOperationException(); }
                    catch(OperationCanceledException) { Check(true,"cancelled-save"); }
                }
                // Deterministic cancellation after the discovery worker starts and before the native
                // scanner begins; not a claim about interrupting a Win32 call already in progress.
                using(var entered=new ManualResetEventSlim())
                using(var returned=new ManualResetEventSlim())
                using(var release=new ManualResetEventSlim())
                using(var cts=new CancellationTokenSource())
                {
                    bool nativeCancelled=false;
                    var inflight=new LocalCaptureService(store,scanToken=>
                    {
                        entered.Set();
                        try
                        {
                            if(!release.Wait(5000) || !scanToken.IsCancellationRequested) throw new TimeoutException();
                            try { return WindowsLocalCapture.ScanForReview(scanToken); }
                            catch(OperationCanceledException) { nativeCancelled=true; throw; }
                        }
                        finally { returned.Set(); }
                    },LocalCapturePath.VerifyLocalTarget,prefs.Read);
                    var clock=Stopwatch.StartNew();
                    var work=inflight.DiscoverAsync(cts.Token);
                    bool started=entered.Wait(5000);
                    cts.Cancel();
                    release.Set();
                    Check(started,"native-worker-entered");
                    try { await work.WaitAsync(ScanBound); throw new InvalidOperationException(); }
                    catch(OperationCanceledException) { Check(returned.Wait(5000) && nativeCancelled && clock.Elapsed<ScanBound,"in-flight-cancel-bounded"); }
                }
                Check(store.List().Count==1,"cancellation-no-publication");
            }
            Check(!Directory.Exists(profile.RestoreRequests),"no-restore-requests");
        }
        finally
        {
            bool clean=true,allExited=true;
            foreach(var child in children)
            {
                try { await child.Close(); }
                catch(Exception e) when(e is IOException or InvalidOperationException or TimeoutException)
                { clean=false; }
                finally
                {
                    allExited &= child.Process.HasExited;
                    child.Dispose();
                }
            }
            if(allExited)
            {
                // Exact files created in this fresh synthetic directory only. A surprising
                // file or reparse point is left untouched and causes failure, not a recursive sweep.
                foreach(var file in ownedFiles)
                    if(File.Exists(file))
                    {
                        LocalCapturePath.CheckOrdinaryPath(file,false);
                        File.Delete(file);
                    }
                Directory.Delete(fixtureRoot,recursive:false);
            }
            Check(clean && allExited,"owned-fixture-cleanup");
        }
        Console.WriteLine("PASS complete");
    }

    private static bool HasColor(byte[] image,Color color)
    {
        int count=0;
        for (int y=27;y<64;y++) for (int x=43;x<117;x++)
        {
            int i=4*(160*y+x);
            int b=image[i],g=image[i+1],r=image[i+2];
            if ((color==Color.Red && r>180 && b<80 && g<80) ||
                (color==Color.Blue && b>180 && r<80 && g<80)) count++;
        }
        return count>700;
    }

    private sealed class Child(Process process,nint first,nint second):IDisposable
    {
        private readonly Microsoft.Win32.SafeHandles.SafeProcessHandle lifetime=process.SafeHandle;
        private bool closed;
        internal Process Process=>process;
        internal nint First=>first;
        internal nint Second=>second;
        internal static async Task<Child> Start(string exe,string nonceText,string mode)
        {
            var start=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardInput=true,
                RedirectStandardOutput=true,WorkingDirectory=Path.GetDirectoryName(exe)!};
            start.ArgumentList.Add("--fixture");start.ArgumentList.Add(mode);
            start.Environment["SR_SIBLING_NONCE"]=nonceText;
            var p=Process.Start(start)??throw new InvalidOperationException();
            try
            {
                using var controller=Process.GetCurrentProcess();
                using var owner=WindowsIdentity.GetCurrent();
                bool OwnedProcess()
                {
                    if (p.HasExited || p.SessionId!=controller.SessionId ||
                        !string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase) ||
                        !OpenProcessToken(p.SafeHandle,0x0008,out var token)) return false;
                    using(token)
                    using(var candidate=new WindowsIdentity(token.DangerousGetHandle()))
                        return owner.User is {} sid && candidate.User is {} other && sid.Equals(other) && WaitForSingleObject(p.SafeHandle,0)==258;
                }
                if(!OwnedProcess()) throw new InvalidOperationException();
                string[] parts=(await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12))??"").Split(' ');
                if (parts.Length!=3 || parts[0]!=Ready || !long.TryParse(parts[1],out var a) ||
                    !long.TryParse(parts[2],out var b)) throw new InvalidOperationException();
                var child=new Child(p,(nint)a,(nint)b);
                if (!OwnedProcess() || child.Box(child.First)==null || (mode=="pair" && child.Box(child.Second)==null) ||
                    (mode=="separate" && child.Second!=0)) throw new InvalidOperationException();
                Check(true,"synthetic-sid-session-image-owned");
                return child;
            }
            catch { p.StandardInput.Close(); if (!p.WaitForExit(1500) && !p.HasExited) p.Kill(); p.Dispose(); throw; }
        }
        internal WindowBox? Box(nint hwnd)
        {
            bool Current()=>GetWindowThreadProcessId(hwnd,out uint pid)!=0 && pid==process.Id &&
                IsWindowVisible(hwnd) && WaitForSingleObject(lifetime,0)==258;
            if (hwnd==0 || !Current()) throw new InvalidOperationException();
            var box=WindowRecovery.Capture(hwnd)??throw new InvalidOperationException();
            return Current()?box:throw new InvalidOperationException();
        }
        internal async Task Command(string command)
        {
            await process.StandardInput.WriteLineAsync(command);
            if (await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5))!="ACK")
                throw new InvalidOperationException();
        }
        internal async Task Close()
        {
            if (closed) return;
            if (process.HasExited) throw new InvalidOperationException();
            {
                bool graceful=true;
                try {await Command("quit");}
                catch(Exception e) when(e is IOException or TimeoutException or InvalidOperationException) {graceful=false;}
                if (!process.WaitForExit(3000) && WaitForSingleObject(lifetime,0)==258)
                {
                    graceful=false;
                    process.Kill(); // Only the retained child process handle, never a process-name search.
                }
                if (!process.WaitForExit(3000) || !graceful || process.ExitCode!=0) throw new InvalidOperationException();
                closed=true;
            }
        }
        public void Dispose()=>process.Dispose();
    }

    private static void Fixture(string mode)
    {
        // This process creates only its own fixed synthetic windows. No global hook or desktop census.
        string cls="SRFixtureWindow";
        var procedure=new WndProc(Paint);
        var registration=new WndClass{Proc=procedure,Name=cls,Instance=GetModuleHandle(null)};
        if(RegisterClassW(ref registration)==0) throw new InvalidOperationException();
        nint red=0,blue=0;
        nint New(Color color,int x,int y,int width,int height,string title)
        {
            nint w=CreateWindowExW(0,cls,title,0x00cf0000,x,y,width,height,0,0,registration.Instance,0);
            if(w==0) throw new InvalidOperationException();
            Colors.Add(w,color);
            ShowWindow(w,4);UpdateWindow(w);
            return w;
        }
        try
        {
            if(mode=="pair")
            {
                red=New(Color.Red,72,80,412,228,"Synthetic red");
                blue=New(Color.Blue,126,110,352,182,"Synthetic blue");
            }
            else red=New(Color.Green,188,152,290,152,"* Synthetic distinct instance");
            Console.WriteLine($"{Ready} {red.ToInt64()} {blue.ToInt64()}");
            var commands=new ConcurrentQueue<string>();
            _=Task.Run(async()=>
            {
                string? line;
                while((line=await Console.In.ReadLineAsync())!=null) commands.Enqueue(line);
                commands.Enqueue("quit");
            });
            var clock=Stopwatch.StartNew();
            bool done=false;
            while(!done && clock.Elapsed<TimeSpan.FromMinutes(5))
            {
                while(PeekMessageW(out var input,0,0,0,1))
                { TranslateMessage(ref input);DispatchMessageW(ref input); }
                while(commands.TryDequeue(out var command))
                {
                    bool ok=command switch {
                        "blue-dirty" when blue!=0 => SetWindowTextW(blue,"* Synthetic blue"),
                        "red-dirty" when blue!=0 => SetWindowTextW(red,"* Synthetic red"),
                        "clean" when blue!=0 => SetWindowTextW(red,"Synthetic red") && SetWindowTextW(blue,"Synthetic blue"),
                        "red-top" when blue!=0 => SetWindowPos(red,0,0,0,0,0,0x13),
                        "blue-top" when blue!=0 => SetWindowPos(blue,0,0,0,0,0,0x13),
                        "quit" => done=true,
                        _=>false};
                    if(!ok) throw new InvalidOperationException();
                    Console.WriteLine("ACK");
                }
                Thread.Sleep(10);
            }
        }
        finally
        {
            if(blue!=0) DestroyWindow(blue);
            if(red!=0) DestroyWindow(red);
            GC.KeepAlive(procedure);
        }
    }

    private static readonly Dictionary<nint,Color> Colors=new();
    private static nint Paint(nint hwnd,uint msg,nint wp,nint lp)
    {
        if(Colors.TryGetValue(hwnd,out Color color) && msg is 0x317 or 0x318 or 0x14 or 0x0f)
        {
            var paint=new PaintStruct {Reserved=new byte[32]};
            nint dc=msg==0x0f?BeginPaint(hwnd,ref paint):wp;
            uint rgb=color switch{Color.Red=>0x000000ff,Color.Blue=>0x00ff0000,_=>0x0000ff00};
            nint brush=CreateSolidBrush(rgb);
            if(dc!=0 && brush!=0 && GetClientRect(hwnd,out Rect area)) FillRect(dc,ref area,brush);
            if(brush!=0) DeleteObject(brush);
            if(msg==0x0f) EndPaint(hwnd,ref paint);
            return msg==0x14?1:0;
        }
        return DefWindowProcW(hwnd,msg,wp,lp);
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WndProc(nint h,uint m,nint w,nint l);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct WndClass
    { public uint Style; [MarshalAs(UnmanagedType.FunctionPtr)] public WndProc Proc; public int Extra,WindowExtra;
      public nint Instance,Icon,Cursor,Brush; public string? Menu; public string Name; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] private struct PaintStruct
    { public nint Dc;public int Erase;public Rect Area;public int Restore,Update;
      [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] public byte[] Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct Message
    { public nint Hwnd;public uint Msg;public nint WParam,LParam;public uint Time;public int X,Y;public uint Private; }
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(Microsoft.Win32.SafeHandles.SafeProcessHandle process,uint access,out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(Microsoft.Win32.SafeHandles.SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern ushort RegisterClassW(ref WndClass c);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern nint CreateWindowExW(uint e,string c,string title,uint s,int x,int y,int w,int h,nint p,nint m,nint i,nint param);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint h,int mode);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetWindowTextW(nint h,string t);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint h,out Rect r);
    [DllImport("user32.dll")] private static extern nint BeginPaint(nint h,ref PaintStruct p);
    [DllImport("user32.dll")] private static extern bool EndPaint(nint h,ref PaintStruct p);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc,ref Rect r,nint brush);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint rgb);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint o);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint h,uint m,nint w,nint l);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message m,nint h,uint a,uint b,uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message m);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message m);
}
