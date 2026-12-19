using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SessionRecovery.Core;

// Live tabs are requested only from an explicitly paired, connected browser.
// No tab inventory is written by the connector. Each request gets a fresh response.
[SupportedOSPlatform("windows")]
public static class LiveTabs
{
    private const string Host="com.bilalmesk.session_recovery_studio";
    private const int Max=512*1024;
    private static readonly string[] Vendors=[@"Google\Chrome",@"BraveSoftware\Brave-Browser",@"Microsoft\Edge",@"Chromium"];
    private static string Reg(string vendor)=>@"Software\"+vendor+@"\NativeMessagingHosts\"+Host;
    private static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Bilalmesk","Session Recovery Studio 5.1 Connector");
    private static string Manifest=>Path.Combine(Folder,"studio51.json");
    private static bool ValidId(string id)=>id.Length==32 && id.All(c=>c is >= 'a' and <= 'p');
    private static string Origin(string id)=>"chrome-extension://"+id+"/";
    private static string Pipe(string leaf)
    {
        using var self=Process.GetCurrentProcess();
        return "SessionRecovery.Studio51."+self.SessionId+"."+leaf;
    }
    private static bool Supported(string leaf)=>leaf is "brave.exe" or "chrome.exe" or "msedge.exe" or "chromium.exe" or "vivaldi.exe" or "opera.exe";

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool WaitNamedPipeW(string name,uint timeout);

    public static string[] Inventory()
    {
        string[] names=["brave.exe","chrome.exe","msedge.exe","firefox.exe","waterfox.exe","librewolf.exe","chromium.exe","vivaldi.exe","opera.exe"];
        var result=new List<string>();
        foreach(var name in names)
        {
            var key=@"Software\Microsoft\Windows\CurrentVersion\App Paths\"+name;
            try
            {
                using var user=Registry.CurrentUser.OpenSubKey(key);
                using var machine=Registry.LocalMachine.OpenSubKey(key);
                bool installed=user?.GetValue("") is string || machine?.GetValue("") is string;
                bool live=Supported(name) && WaitNamedPipeW(@"\\.\pipe\"+Pipe(name),1);
                if(installed || live) result.Add(name+" · "+(live?"live tabs connected":"registered"));
            }
            catch(Exception ex) when(ex is not OutOfMemoryException) { }
        }
        return result.ToArray();
    }

    public static void Pair(string id)
    {
        if(!ValidId(id)) throw new InvalidDataException();
        var exe=Environment.ProcessPath ?? throw new IOException();
        LocalCapturePath.CheckOrdinaryPath(Folder,true);
        Directory.CreateDirectory(Folder);
        LocalCapturePath.CheckOrdinaryPath(Folder,false);
        LocalCapturePath.CheckOrdinaryPath(Manifest,true);
        var json=JsonSerializer.SerializeToUtf8Bytes(new {name=Host,description="Session Recovery Studio live tabs",path=exe,type="stdio",allowed_origins=new[]{Origin(id)}});
        if(File.Exists(Manifest))
        {
            if(!BrowserProfiles.ReadBounded(Manifest,8192).SequenceEqual(json)) throw new IOException();
        }
        else
        {
            using var output=new FileStream(Manifest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(json);
        }
        foreach(string vendor in Vendors)
        {
            using var key=Registry.CurrentUser.CreateSubKey(Reg(vendor));
            if(key.GetValue("") is { } prior && !Equals(prior,Manifest)) throw new IOException();
            key.SetValue("",Manifest,RegistryValueKind.String);
        }
    }

    public static void Disconnect()
    {
        if(!File.Exists(Manifest)) return;
        using var json=JsonDocument.Parse(BrowserProfiles.ReadBounded(Manifest,8192));
        if(json.RootElement.GetProperty("path").GetString()!=Environment.ProcessPath ||
            json.RootElement.GetProperty("name").GetString()!=Host) return;
        foreach(var vendor in Vendors)
        {
            using var key=Registry.CurrentUser.OpenSubKey(Reg(vendor),true);
            if(Equals(key?.GetValue(""),Manifest)) key!.DeleteValue("",false);
        }
        File.Move(Manifest,Manifest+"."+Guid.NewGuid().ToString("N")+".disabled");
    }

    private static bool Paired(string origin)
    {
        using var json=JsonDocument.Parse(BrowserProfiles.ReadBounded(Manifest,8192));
        return json.RootElement.GetProperty("path").GetString()==Environment.ProcessPath &&
            json.RootElement.GetProperty("allowed_origins")[0].GetString()==origin;
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
    private static bool Studio(uint pid)
    {
        using var peer=Process.GetProcessById(checked((int)pid));
        return string.Equals(peer.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<byte[]> Receive(Stream source,CancellationToken ct)
    {
        byte[] length=new byte[4];
        await source.ReadExactlyAsync(length,ct).ConfigureAwait(false);
        int size=BitConverter.ToInt32(length);
        if(size is < 2 or > Max) throw new InvalidDataException();
        byte[] data=new byte[size];
        await source.ReadExactlyAsync(data,ct).ConfigureAwait(false);
        return data;
    }

    private static async Task Send(Stream target,byte[] data,CancellationToken ct)
    {
        await target.WriteAsync(BitConverter.GetBytes(data.Length),ct);
        await target.WriteAsync(data,ct);
        await target.FlushAsync(ct);
    }

    public static bool IsConnector(string[] args)=>args.Length is 1 or 2 &&
        args[0].Length==52 && args[0].StartsWith("chrome-extension://",StringComparison.Ordinal) &&
        ValidId(args[0][19..51]) && args[0][51]=='/' &&
        (args.Length==1 || args[1].StartsWith("--parent-window=",StringComparison.Ordinal) && ulong.TryParse(args[1][16..],out _));

    public static async Task RunAsync(string origin)
    {
        try
        {
            if(!Paired(origin)) return;
            using var input=Console.OpenStandardInput();
            using var output=Console.OpenStandardOutput();
            using var lifetime=new CancellationTokenSource();
            var ct=lifetime.Token;
            var leaf=JsonSerializer.Deserialize<string>(await Receive(input,ct));
            if(leaf==null || !Supported(leaf)) return;
            using var pipe=new NamedPipeServerStream(Pipe(leaf),PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
            await Send(output,"\"connected\""u8.ToArray(),ct);
            while(true)
            {
                var response=Task.Run(()=>Receive(input,ct),ct);
                var pending=pipe.WaitForConnectionAsync(ct);
                if(await Task.WhenAny(response,pending)==response) { lifetime.Cancel(); return; }
                await pending;
                if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid) || !Studio(pid) || !Paired(origin)) return;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await Send(output,"\"capture\""u8.ToArray(),timeout.Token);
                var data=await response.WaitAsync(timeout.Token);
                await Send(pipe,data,timeout.Token);
                pipe.Disconnect();
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { }
    }

    internal static string? TryRead(string image,string[] blocked,bool deduplicate)
    {
        var leaf=BrowserProfiles.Leaf(image);
        if(!Supported(leaf) || !File.Exists(Manifest)) return null;
        try
        {
            using var pipe=new NamedPipeClientStream(".",Pipe(leaf),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            pipe.Connect(150);
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid) || !Studio(pid)) return null;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var bytes=Receive(pipe,timeout.Token).ConfigureAwait(false).GetAwaiter().GetResult();
            var windows=JsonSerializer.Deserialize<string[][]>(bytes);
            if(windows is null || windows.Length>20) return null;
            var result=new StringBuilder();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            int n=0;
            for(int i=0;i<windows.Length;i++)
            {
                foreach(var raw in windows[i])
                {
                    if(!BrowserSessionUrl.TryProject(raw,out var url) || BrowserProfiles.Excluded(url,blocked) ||
                        deduplicate && !seen.Add(url)) continue;
                    if(++n>150 || result.Length+url.Length>20000) return result.ToString().TrimEnd('\n');
                    result.Append(FormattableString.Invariant($"{i}\t{url}\n"));
                }
            }
            return result.ToString().TrimEnd('\n');
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) {return null;}
    }
}
