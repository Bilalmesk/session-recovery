using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SessionRecovery.Core;

// A handle is valid only for the current manual review and is never serialized.
internal static class WindowThumbnail
{
    private sealed record Source(nint Window,uint Pid);
    private static readonly ConditionalWeakTable<LocalCaptureTarget,Source> Sources=new();
    internal static void Attach(LocalCaptureTarget target,nint window,uint pid) => Sources.Add(target,new(window,pid));
    private static int busy;
    internal const int Bytes=160*90*4;

    internal static byte[][]? Selected(IReadOnlyList<LocalCaptureTarget> targets)
    {
        if(!OperatingSystem.IsWindows() || !targets.Any(t=>Sources.TryGetValue(t,out _)) ||
            !DesktopPreferenceStore.ForCurrentUser().Read().Protection.Thumbnails) return null;
        var output=new List<byte[]>();
        foreach(var target in targets)
        {
            if(output.Count==3) break;
            if(!Sources.TryGetValue(target,out var source) || BrowserProfiles.Supported(target.Path)) continue;
            if(Interlocked.Exchange(ref busy,1)!=0) break;
            var task=Task.Run(()=>
            {
                try {return Read(source,target.Path);}
                catch(Exception ex) when(ex is not OutOfMemoryException) {return null;}
                finally {Volatile.Write(ref busy,0);}
            });
            if(!task.Wait(600)) break;
            if(task.Result is { } data) output.Add(data);
        }
        return output.Count>0?output.ToArray():null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int X,Y,R,B; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public int Size,Width,Height;
        public ushort Planes,Depth;
        public int Compression,ImageSize,X,Y,Colors,Important;
    }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window,nint dc,uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint bits,nint section,uint offset);

    private static byte[]? Read(Source source,string path)
    {
        var hwnd=source.Window;
        using var process=Process.GetProcessById((int)source.Pid);
        bool Same()=>GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==source.Pid && !process.HasExited;
        if(!Same() || !string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase) ||
            !IsWindowVisible(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd,out var rect)) return null;
        int w=rect.R-rect.X,h=rect.B-rect.Y;
        if(w is <32 or >4096 || h is <32 or >4096 || (long)w*h>9000000) return null;
        var info=new BitmapInfo {Size=Marshal.SizeOf<BitmapInfo>(),Width=w,Height=-h,Planes=1,Depth=32};
        var dc=CreateCompatibleDC(0);
        if(dc==0) return null;
        nint bitmap=0,old=0;
        try
        {
            bitmap=CreateDIBSection(dc,ref info,0,out var pixels,0,0);
            if(bitmap==0 || pixels==0) return null;
            old=SelectObject(dc,bitmap);
            if(old==0 || !Same() || !PrintWindow(hwnd,dc,2) || !GdiFlush() || !Same()) return null;
            var preview=new byte[Bytes];
            double scale=Math.Min(160.0/w,90.0/h);
            int width=(int)(w*scale),height=(int)(h*scale);
            bool content=false;
            for(int y=0;y<height;y++)
                for(int x=0;x<width;x++)
                {
                    int index=4*((y+(90-height)/2)*160+x+(160-width)/2);
                    int pixel=Marshal.ReadInt32(pixels,4*((y*h/height)*w+x*w/width));
                    content|=(pixel&0xFFFFFF)!=0;
                    preview[index]=(byte)pixel;
                    preview[index+1]=(byte)(pixel>>8);
                    preview[index+2]=(byte)(pixel>>16);
                    preview[index+3]=255;
                }
            return content?preview:null;
        }
        finally
        {
            if(old!=0) SelectObject(dc,old);
            if(bitmap!=0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }
}
