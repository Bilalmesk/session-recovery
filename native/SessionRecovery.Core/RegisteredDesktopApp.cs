using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace SessionRecovery.Core;

// This adapter accepts only the signed Codex package's main app. Captures cannot
// supply an activation id, command line, protocol or manifest entry.
[SupportedOSPlatform("windows")]
internal sealed class RegisteredDesktopApp(string path,WindowBox? saved) : ApprovedRestore.ITargetLease
{
    private const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    private const string AppId=Family+"!App";
    private static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
    internal static bool Matches(string path)
    {
        if(!string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(path))),Root,StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(@"\app\ChatGPT.exe",StringComparison.OrdinalIgnoreCase)) return false;
        var folder=Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)));
        return folder?.Split('_') is ["OpenAI.Codex",var version,"x64","","2p2nqsd0c76g0"] &&
            Version.TryParse(version,out var parsed) && parsed.Revision>=0 && version==parsed.ToString();
    }

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern int GetPackagesByPackageFamily(string family,ref uint count,IntPtr names,ref uint length,IntPtr buffer);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern int GetPackagePathByFullName(string package,ref uint length,StringBuilder output);

    internal static string? Installed()
    {
        uint count=0,length=0;
        if(GetPackagesByPackageFamily(Family,ref count,0,ref length,0)!=122 ||
            count is 0 or >32 || length is 0 or >16384) return null;
        int slots=checked((int)count*IntPtr.Size);
        var memory=Marshal.AllocHGlobal(slots+checked((int)length*2));
        try
        {
            if(GetPackagesByPackageFamily(Family,ref count,memory,ref length,memory+slots)!=0) return null;
            string? result=null;
            for(int i=0;i<count;i++)
            {
                var name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory,i*IntPtr.Size));
                if(string.IsNullOrWhiteSpace(name)) continue;
                uint capacity=1024;
                var folder=new StringBuilder((int)capacity);
                if(GetPackagePathByFullName(name,ref capacity,folder)!=0) continue;
                string exe=Path.Combine(folder.ToString(),"app","ChatGPT.exe");
                if(!Matches(exe) || !string.Equals(folder.ToString(),Path.Combine(Root,name),StringComparison.OrdinalIgnoreCase) ||
                   !File.Exists(exe)) continue;
                if(result!=null) return null;
                result=exe;
            }
            return result;
        }
        finally {Marshal.FreeHGlobal(memory);}
    }

    [ComImport,Guid("2e941141-7f97-4756-ba1d-9decde894a3d"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string app,
            [MarshalAs(UnmanagedType.LPWStr)] string? args,uint options,out uint processId);
    }

    private Process? started;
    public string Identity {get;}=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(AppId+"\n"+path)));
    public void Request()
    {
        if(WindowsApprovedRestore.IsElevated() || !string.Equals(Installed(),path,StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        started=ActivateCodex();
    }

    // Activation of the fixed, registered package only. Restore policy and
    // revision checks are applied separately in Request.
    private static Process ActivateCodex()
    {
        var type=Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"),true)!;
        var manager=(IActivationManager)Activator.CreateInstance(type)!;
        try
        {
            int hr=manager.ActivateApplication(AppId,null,0,out uint pid);
            Marshal.ThrowExceptionForHR(hr);
            if(pid==0) throw new IOException();
            return Process.GetProcessById(checked((int)pid));
        }
        finally {Marshal.ReleaseComObject(manager);}
    }
    public IRequestedWindow? TakeWindow()
    {
        var process=started;
        started=null;
        return process==null?null:new WindowsApprovedRestore.RequestedWindow(process,path,saved);
    }
    public void Dispose()=>started?.Dispose();
}
