using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SessionRecovery.Core;

public sealed record WindowBox(int X, int Y, int Width, int Height, bool Maximized)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Desktop {get; init;}
    internal bool Valid => Desktop!=Guid.Empty && Math.Abs((long)X) <= 200000 && Math.Abs((long)Y) <= 200000 &&
        Width is >= 48 and <= 32768 && Height is >= 32 and <= 32768;
    internal WindowBox Fit(int left, int top, int right, int bottom)
    {
        int width = Math.Min(Width, right - left), height = Math.Min(Height, bottom - top);
        return new(Math.Clamp(X, left, right - width), Math.Clamp(Y, top, bottom - height), width, height, Maximized);
    }
}

internal static class WindowRecovery
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Placement
    {
        public int Length, Flags, Show, MinX, MinY, MaxX, MaxY;
        public Rect Normal;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo
    {
        public int Size;
        public Rect Display, Work;
        public uint Flags;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint hwnd, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint hwnd, ref Placement placement);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect, uint mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    internal static WindowBox? Capture(nint window)
    {
        var place = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(window, ref place)) return null;
        var r = place.Normal;
        if (place.Show is 1 or 4 or 5 or 8 && GetWindowRect(window,out var actual))
        {
            // Persist a normal window in workspace coordinates, including its resize frame.
            var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
            if(GetMonitorInfoW(MonitorFromRect(ref actual,2),ref info))
            {
                int dx=info.Work.Left-info.Display.Left,dy=info.Work.Top-info.Display.Top;
                r=new Rect {Left=actual.Left-dx,Top=actual.Top-dy,Right=actual.Right-dx,Bottom=actual.Bottom-dy};
            }
        }
        var box = new WindowBox(r.Left, r.Top, r.Right-r.Left, r.Bottom-r.Top, place.Show == 3 || (place.Flags & 2) != 0);
        return box.Valid ? box : null;
    }

    internal static bool HasMarker(string text)
    {
        // Inspect the caption only for an editor hint; never retain it or infer document contents.
        var title = text.AsSpan().Trim();
        if (title.Length < 2) return false;
        static bool Marker(char c) => c is '*' or '●' or '•';
        static bool Other(char c) => !Marker(c) && !char.IsWhiteSpace(c);

        if (Marker(title[0]) && title[1..].TrimStart() is [var first, ..] && Other(first)) return true;
        if (Marker(title[^1]) && Other(title[^2])) return true;

        // Vim uses a standalone [+] token or appends it to the buffer name.
        for (int start = 0; start < title.Length;)
        {
            int offset = title[start..].IndexOf("[+]", StringComparison.Ordinal);
            if (offset < 0) break;
            int i = start + offset;
            start = i + 3;
            if (start == title.Length && i > 0 && Other(title[i - 1])) return true;
            if ((i == 0 || char.IsWhiteSpace(title[i - 1])) &&
                (start == title.Length || char.IsWhiteSpace(title[start]))) return true;
        }
        return false;
    }

    internal static string Caption(nint window)
    {
        var text = new StringBuilder(1024);
        return GetWindowTextW(window, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window,nint after,int left,int top,int width,int height,uint flags);

    // Success is evidence of both the requested/fitted rectangle and the
    // observed normal/maximized state. Never turn a fitted placement into exact.
    internal static int VerifiedLayoutStatus(WindowBox saved, WindowBox fitted, WindowBox? observed)
        => observed == fitted ? (saved == fitted ? 1 : 10) : 0;

    internal static int Apply(Process process, WindowBox saved) => Apply(process,saved,out _);

    internal static int Apply(Process process, WindowBox saved,out DesktopPlacementStatus desktopStatus)
    {
        desktopStatus=saved.Desktop.HasValue ? DesktopPlacementStatus.Unverified : DesktopPlacementStatus.NotRequested;
        if (!saved.Valid || process.HasExited) return 2;
        nint window = process.MainWindowHandle;
        if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0 || pid != (uint)process.Id) return 3;
        if(saved.Desktop is { } desktop)
        {
            desktopStatus=OperatingSystem.IsWindows() ? VirtualDesktop.TryPlace(window,desktop) : DesktopPlacementStatus.Unavailable;
            saved=saved with {Desktop=null};
        }
        var r = new Rect { Left = saved.X, Top = saved.Y, Right = saved.X + saved.Width, Bottom = saved.Y + saved.Height };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromRect(ref r, 2), ref info)) return 4;
        int left = info.Display.Left, top = info.Display.Top;
        int w = info.Work.Right - info.Work.Left, h = info.Work.Bottom - info.Work.Top;
        if (w < 100 || h < 100) return 5;
        var box = saved.Fit(left, top, left+w, top+h);
        var place = new Placement { Length = Marshal.SizeOf<Placement>(), Show = box.Maximized ? 3 : 4,
            MinX = -1, MinY = -1, MaxX = -1, MaxY = -1,
            Normal = new Rect { Left = box.X, Top = box.Y, Right = box.X+box.Width, Bottom = box.Y+box.Height } };
        // Wait for the initial layout, then adjust only the original owned window.
        // Use screen coordinates for a normal window and workspace coordinates for maximize.
        int x=box.X+info.Work.Left-left, y=box.Y+info.Work.Top-top;
        const uint noZOrder=4, noActivate=16, asyncPosition=0x4000;
        int status=6;
        for(int attempt=0;attempt<6;attempt++)
        {
            Thread.Sleep(attempt==0?300:180);
            process.Refresh();
            if (process.HasExited || process.MainWindowHandle!=window ||
                GetWindowThreadProcessId(window,out uint actual)==0 || actual!=pid) return 7;
            if (box.Maximized)
            {
                int verified=IsZoomed(window) && !IsIconic(window) ? VerifiedLayoutStatus(saved,box,Capture(window)) : 0;
                if(verified!=0) return verified;
                if (attempt==5) break;
                status=SetWindowPlacement(window,ref place)?8:9;
                continue;
            }
            if (!IsZoomed(window) && !IsIconic(window) && GetWindowRect(window,out var bounds) &&
                bounds.Left==x && bounds.Top==y && bounds.Right-x==box.Width && bounds.Bottom-y==box.Height)
            {
                int verified=VerifiedLayoutStatus(saved,box,Capture(window));
                if(verified!=0) return verified;
            }
            if (attempt==5) break;
            if(IsZoomed(window) || IsIconic(window))
            {
                status=SetWindowPlacement(window,ref place)?8:9;
                continue;
            }
            if (attempt==0)
            {
                status=SetWindowPos(window,0,x,y,box.Width,box.Height,noZOrder|noActivate|asyncPosition)?11:12;
                continue;
            }
            // Some windows ignore queued positioning requests at startup. Bound
            // the synchronous call and never look up a replacement window by name.
            var move=Task.Run(() =>
            {
                if (GetWindowThreadProcessId(window,out uint owner)==0 || owner!=pid || process.HasExited) return false;
                return SetWindowPos(window,0,x,y,box.Width,box.Height,noZOrder|noActivate);
            });
            if(!move.Wait(750)) return 13;
            status=move.Result?14:15;
        }
        return status;
    }
}
