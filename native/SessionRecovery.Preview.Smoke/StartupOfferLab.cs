using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SessionRecovery.Core;

// Test-only: compiled into the existing smoke and Contracts helpers, never the installed product.
[SupportedOSPlatform("windows")]
internal static class StartupOfferLab
{
    internal const string Prefix="StudioStartupOffer";
    internal const string Recovery=@"Software\Bilalmesk\Session Recovery Studio 5.3\Recovery";
    internal const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string RunValue="Bilalmesk.SessionRecovery.Studio53";
    internal static readonly string[] Scenarios=["ReviewEn","SkipAr","ReplaceEn","RemoveAr","CloseEn","DamagedAr"];
    internal static readonly string[] Labels=["A","B","I","F","P","O"];
    const FileAttributes Unsafe=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device;
    internal static void Check(bool ok)
    {
        if(!ok)throw new InvalidOperationException("Startup fixture assertion.");
    }
    internal static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static string Data => Path.Combine(Local,"Bilalmesk","Session Recovery Studio 5.3 Data");
    internal static string Records => Path.Combine(Data,"Local Captures");
    internal static string Temp => Path.Combine(Local,"Temp");
    internal static string Root => Path.Combine(Temp,"SRStartupOfferProof");
    internal static string LabRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),Environment.UserName);
    internal static string Studio => Path.Combine(Local,"Bilalmesk","Session Recovery Studio 5.3","SessionRecovery.DesktopTest.exe");
    internal static string ReceiptPath => Path.Combine(Root,"seed.json");
    internal static string CaptureFile(Guid id)=>Path.Combine(Records,$"capture-{id:N}.srse");
    internal static string Target(string label)
    {
        Check(Labels.Contains(label,StringComparer.Ordinal));
        return Path.Combine(Root,label,"SRDesktopFixture.exe");
    }
    internal static string RequireScope(string executableFolder)
    {
        using var process=Process.GetCurrentProcess();
        using var identity=WindowsIdentity.GetCurrent();
        var principal=new WindowsPrincipal(identity);
        Check(OperatingSystem.IsWindows() && Environment.Is64BitProcess && Environment.UserInteractive &&
            process.SessionId>0 && Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP")=="1" &&
            System.Text.RegularExpressions.Regex.IsMatch(Environment.UserName,"^srLab[0-9a-f]{8}$") &&
            identity.Name.EndsWith("\\"+Environment.UserName,StringComparison.OrdinalIgnoreCase) &&
            !principal.IsInRole(WindowsBuiltInRole.Administrator));
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check(Path.GetFileName(profile).StartsWith(Environment.UserName,StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Local,Path.Combine(profile,"AppData","Local"),StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Local,Environment.GetEnvironmentVariable("LOCALAPPDATA"),StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),Temp,StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar),
                Path.Combine(LabRoot,executableFolder),StringComparison.OrdinalIgnoreCase));
        Ordinary(Temp,true); Ordinary(LabRoot,true); Ordinary(Studio,false);
        string selector=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"StudioBrowserFixture","target.txt");
        Ordinary(selector,false);
        string target=File.ReadAllText(selector).Trim();
        string? scenario=Environment.GetEnvironmentVariable("SR_LAB_STARTUP_OFFER");
        Check(scenario!=null && Scenarios.Contains(scenario,StringComparer.Ordinal) && target==Prefix+scenario);
        return scenario!;
    }
    internal static void Ordinary(string path,bool directory)
    {
        string full=Path.GetFullPath(path);
        Check(Path.IsPathFullyQualified(full) && new DriveInfo(Path.GetPathRoot(full)!).DriveType==DriveType.Fixed);
        for(string? item=full;item!=null;item=Path.GetDirectoryName(item))
        {
            var attr=File.GetAttributes(item);
            Check((attr&Unsafe)==0 && (attr.HasFlag(FileAttributes.Directory)==(item!=full || directory)));
        }
    }
    internal static string Digest(string file)
    {
        Ordinary(file,false);
        using var stream=File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    internal static void VerifyTarget(string label)
    {
        string source=Path.Combine(LabRoot,"smoke","SRDesktopFixture.exe");
        Check(Digest(source)==Digest(Path.Combine(LabRoot,"smoke","SessionRecovery.Preview.Smoke.exe")) &&
            Digest(Target(label))==Digest(source));
    }
    internal sealed record Logon(uint Low,int High,int Session,uint Type,long Ticks)
    {
        internal DateTimeOffset At=>new(Ticks,TimeSpan.Zero);
    }
    internal static bool SameAs(Logon a,Logon b)=>a==b;
    [StructLayout(LayoutKind.Sequential)] private struct Luid { internal uint Low; internal int High; }
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool OpenProcessToken(nint process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int kind,nint data,uint length,out uint used);
    [DllImport("secur32.dll",ExactSpelling=true)] private static extern int LsaGetLogonSessionData(ref Luid id,out nint data);
    [DllImport("secur32.dll",ExactSpelling=true)] private static extern int LsaFreeReturnBuffer(nint data);
    [DllImport("advapi32.dll",ExactSpelling=true)] private static extern bool IsValidSid(nint sid);
    [DllImport("advapi32.dll",ExactSpelling=true)] private static extern uint GetLengthSid(nint sid);

    // Independent observer reads documented raw Win64 offsets, not the production
    // marshalling/validation helper. Only the exact same-owner primary process
    // token's authentication ID is queried; no other session enumeration.
    internal static Logon Observe(Process process)
    {
        using var own=WindowsIdentity.GetCurrent();
        Check(!process.HasExited && process.SessionId>0 && IntPtr.Size==8);
        bool opened=OpenProcessToken(process.Handle,8,out var token);
        using(token)
        {
            Check(opened && !token.IsInvalid);
            using var identity=new WindowsIdentity(token.DangerousGetHandle());
            Check(own.User!=null && identity.User!=null && own.User.Equals(identity.User));
            nint info=Marshal.AllocHGlobal(56), data=0;
            try
            {
                Check(GetTokenInformation(token,10,info,56,out uint used) && used==56 && Marshal.ReadInt32(info,24)==1);
                var id=new Luid {Low=unchecked((uint)Marshal.ReadInt32(info,8)),High=Marshal.ReadInt32(info,12)};
                Check(id.Low!=0 || id.High!=0);
                Check(GetTokenInformation(token,12,info,4,out used) && used==4 &&
                    Marshal.ReadInt32(info)==process.SessionId);
                Check(LsaGetLogonSessionData(ref id,out data)==0 && data!=0);
                uint size=unchecked((uint)Marshal.ReadInt32(data));
                Check(size is >=88 and <=4096 &&
                    unchecked((uint)Marshal.ReadInt32(data,4))==id.Low && Marshal.ReadInt32(data,8)==id.High);
                uint type=unchecked((uint)Marshal.ReadInt32(data,64));
                int session=Marshal.ReadInt32(data,68);
                Check(type is 2 or 10 or 11 or 12 && session==process.SessionId);
                nint sid=Marshal.ReadIntPtr(data,72);
                Check(sid!=0 && IsValidSid(sid));
                uint length=GetLengthSid(sid);
                Check(length==(uint)own.User!.BinaryLength && length>=SecurityIdentifier.MinBinaryLength && length<=SecurityIdentifier.MaxBinaryLength);
                byte[] bytes=new byte[(int)length];
                try { Marshal.Copy(sid,bytes,0,bytes.Length); Check(own.User.Equals(new SecurityIdentifier(bytes,0))); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
                var at=DateTimeOffset.FromFileTime(Marshal.ReadInt64(data,80)).ToUniversalTime();
                Check(at>DateTimeOffset.UnixEpoch && at<=DateTimeOffset.UtcNow);
                return new(id.Low,id.High,session,type,at.UtcTicks);
            }
            finally { if(data!=0)_=LsaFreeReturnBuffer(data);Marshal.FreeHGlobal(info); }
        }
    }
    internal static Logon OwnLogon()
    {
        using var own=Process.GetCurrentProcess();
        var result=Observe(own);
        Check(CurrentUserLogonTime.Read(DateTimeOffset.UtcNow)==result.At);
        return result;
    }
    internal sealed record Row(string Label,Guid Id,string Digest,long Ticks,bool Imported);
    internal sealed record Seed(string Scenario,Logon Logon,long Prior,long StudioPrior,long ProtectionPrior,Row[] Rows,Guid DamagedId);
    internal static Seed ReadSeed(string scenario)
    {
        Ordinary(ReceiptPath,false);
        Check(new FileInfo(ReceiptPath).Length is >0 and <=16384);
        var seed=JsonSerializer.Deserialize<Seed>(File.ReadAllBytes(ReceiptPath))??throw new InvalidDataException();
        Check(seed.Scenario==scenario && seed.Prior>0 && seed.Prior==Math.Max(seed.StudioPrior,seed.ProtectionPrior) &&
            seed.Rows.Length==(scenario=="DamagedAr"?4:6) && seed.Rows.All(r=>r.Id!=Guid.Empty &&
                Labels.Contains(r.Label,StringComparer.Ordinal) && r.Digest.Length==64) &&
            seed.Rows.Select(r=>r.Id).Distinct().Count()==seed.Rows.Length &&
            seed.Rows.Select(r=>r.Label).Distinct().Count()==seed.Rows.Length && seed.Rows.All(r=>r.Imported==(r.Label=="I")) &&
            (seed.DamagedId!=Guid.Empty)==(scenario=="DamagedAr"));
        return seed;
    }
    internal static void ReadBack(LocalCaptureStore store,Row row)
    {
        VerifyTarget(row.Label);
        var saved=store.Read(row.Id,row.Digest);
        Check(saved!=null && saved.Id==row.Id && saved.SourceSha256==row.Digest && saved.CapturedAt.UtcTicks==row.Ticks &&
            saved.Imported==row.Imported && saved.Targets.Count==1 && saved.Targets[0].Kind==LocalCaptureTargetKind.Application &&
            string.Equals(saved.Targets[0].Path,Target(row.Label),StringComparison.OrdinalIgnoreCase) &&
            Digest(CaptureFile(row.Id))==row.Digest);
    }
    internal static (long Studio,long Protection,long Reviewed) Markers()
    {
        using var key=Registry.CurrentUser.OpenSubKey(Recovery);
        long Get(string name)=>key?.GetValue(name) is long value && StartupRecoveryMarkers.Legal(value)?value:
            throw new InvalidDataException();
        return (Get("Studio"),Get("Protection"),Get("Reviewed"));
    }
    internal static void NoRestore()
    {
        foreach(var path in new[]{Path.Combine(Data,"Restore Requests"),Path.Combine(Records,"Outcomes")})
            if(Directory.Exists(path))
            {
                Ordinary(path,true);
                Check(!Directory.EnumerateFileSystemEntries(path).Any());
            }
    }
}
