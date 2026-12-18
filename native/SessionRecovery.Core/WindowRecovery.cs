using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SessionRecovery.Core;

public sealed record WindowBox(int X, int Y, int Width, int Height, bool Maximized)
{
    internal bool Valid => Math.Abs((long)X) <= 200000 && Math.Abs((long)Y) <= 200000 &&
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

    internal static WindowBox? Capture(nint window)
    {
        var place = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(window, ref place)) return null;
        var r = place.Normal;
        var box = new WindowBox(r.Left, r.Top, r.Right-r.Left, r.Bottom-r.Top, place.Show == 3 || (place.Flags & 2) != 0);
        return box.Valid ? box : null;
    }

    internal static bool HasMarker(string text)
    {
        var name = text.Trim();
        return name.Length > 1 && (name[0] is '*' or '●' or '•' ||
            name[^1] == '*' && !char.IsWhiteSpace(name[^2]) || name.Contains("[+]", StringComparison.Ordinal));
    }

    internal static string Caption(nint window)
    {
        var text = new StringBuilder(1024);
        return GetWindowTextW(window, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    internal static void Apply(Process process, WindowBox saved)
    {
        if (!saved.Valid || process.HasExited) return;
        nint window = process.MainWindowHandle;
        if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0 || pid != (uint)process.Id) return;
        var r = new Rect { Left = saved.X, Top = saved.Y, Right = saved.X + saved.Width, Bottom = saved.Y + saved.Height };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromRect(ref r, 2), ref info)) return;
        int left = info.Display.Left, top = info.Display.Top;
        int w = info.Work.Right - info.Work.Left, h = info.Work.Bottom - info.Work.Top;
        if (w < 100 || h < 100) return;
        var box = saved.Fit(left, top, left+w, top+h);
        var place = new Placement { Length = Marshal.SizeOf<Placement>(), Show = box.Maximized ? 3 : 4,
            MinX = -1, MinY = -1, MaxX = -1, MaxY = -1,
            Normal = new Rect { Left = box.X, Top = box.Y, Right = box.X+box.Width, Bottom = box.Y+box.Height } };
        if (GetWindowThreadProcessId(window, out uint actual) != 0 && actual == pid && !process.HasExited)
            _ = SetWindowPlacement(window, ref place);
    }
}
