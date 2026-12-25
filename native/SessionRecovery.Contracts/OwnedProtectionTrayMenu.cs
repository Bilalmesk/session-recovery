using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

// Used only by the disposable installed-process lab. No global input, Explorer
// manipulation or production test switch. Exercise the owned native popup, not
// the physical notification-area icon. Fail if the menu cannot be identified.
[SupportedOSPlatform("windows")]
internal static class OwnedProtectionTrayMenu
{
    private delegate bool Visit(nint hwnd, nint ignored);
    [DllImport("user32")] private static extern bool EnumWindows(Visit visit, nint ignored);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int size);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder text, int size);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("shell32", CharSet=CharSet.Unicode)] private static extern nint ExtractIconW(nint instance, string file, uint index);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern nint FindWindowW(string cls, string? title);
    [DllImport("kernel32")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier { public uint Size; public nint Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IconRect { public int Left, Top, Right, Bottom; }
    [DllImport("shell32")] private static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon, out IconRect rect);
    [DllImport("user32")] private static extern bool PostMessageW(nint hwnd, uint message, nint wp, nint lp);
    [DllImport("oleacc")] private static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessibleMenu menu);

    [ComImport, Guid("618736e0-3c3d-11cf-810c-00aa00389b71"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IAccessibleMenu
    {
        [DispId(-5001)] int ChildCount { get; }
        [DispId(-5003)] string this[[MarshalAs(UnmanagedType.Struct)] object child] { get; }
        [DispId(-5018)] void accDoDefaultAction([MarshalAs(UnmanagedType.Struct)] object child);
    }

    // A visible icon rectangle is positive readiness, not a prerequisite for
    // callback proof: an overflow icon or another user's shell may not expose it.
    private static bool ObserveNotificationIcon(nint hwnd)
    {
        var icon = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = hwnd, Id = 17 };
        return Shell_NotifyIconGetRect(ref icon, out var r) == 0 && r.Right > r.Left && r.Bottom > r.Top;
    }

    internal static bool Evidence(string phase, bool success)
    {
        Console.WriteLine($"W03 {phase} {(success ? 1 : 0)}");
        Console.Out.Flush();
        return success;
    }

    // The alternate-credential lab may have an interactive desktop but no
    // notification area belonging to its account. Verify that separately from
    // the installed resource. Query-only handles; no shell process or input.
    internal static void RequireEnvironment(string image)
    {
        nint icon = ExtractIconW(0, image, 0);
        bool extracted = icon > 1;
        Evidence("NativeIconExtracted", extracted);
        if (extracted && !DestroyIcon(icon)) throw new IOException("Could not free the test icon.");
        uint shellPid = 0, taskbarPid = 0;
        nint shell = GetShellWindow(), taskbar = FindWindowW("Shell_TrayWnd", null);
        bool shellPresent = shell != 0 && GetWindowThreadProcessId(shell, out shellPid) != 0 && shellPid != 0;
        using var self = Process.GetCurrentProcess();
        bool sameSession = shellPresent && ProcessIdToSessionId(shellPid, out uint session) && session == self.SessionId;
        bool tokenReadable = false, sameUser = false;
        if (sameSession)
        {
            using var process = OpenProcess(0x1000, false, shellPid); // PROCESS_QUERY_LIMITED_INFORMATION only.
            if (!process.IsInvalid && OpenProcessToken(process, 8, out var token)) // TOKEN_QUERY only.
            {
                using (token)
                using (var current = WindowsIdentity.GetCurrent())
                using (var shellIdentity = new WindowsIdentity(token.DangerousGetHandle()))
                {
                    var currentSid = current.User;
                    var shellSid = shellIdentity.User;
                    tokenReadable = currentSid is not null && shellSid is not null;
                    sameUser = currentSid is not null && shellSid is not null && currentSid.Equals(shellSid);
                }
            }
        }
        bool taskbarSameShell = shellPresent && taskbar != 0 && GetWindowThreadProcessId(taskbar, out taskbarPid) != 0 && taskbarPid == shellPid;
        Evidence("ShellPresent", shellPresent);
        Evidence("ShellSameSession", sameSession);
        Evidence("ShellTokenReadable", tokenReadable);
        Evidence("ShellSameUser", sameUser);
        Evidence("TaskbarSameShell", taskbarSameShell);
        bool unavailable = !shellPresent || !sameSession || !sameUser || !taskbarSameShell;
        Evidence("MenuEnvironmentUnavailable", unavailable);
        if (!extracted) throw new IOException("Installed worker icon extraction failed.");
        if (unavailable) throw new IOException("Owned notification-area environment unavailable.");
    }

    internal static void Select(Process worker, string image, bool resume)
    {
        bool OwnsProcess() => !worker.HasExited &&
            string.Equals(worker.MainModule?.FileName, image, StringComparison.OrdinalIgnoreCase);
        nint Find(bool popup, uint ownerThread)
        {
            nint result = 0;
            EnumWindows((w, _) => {
                uint tid = GetWindowThreadProcessId(w, out var pid);
                if (pid != worker.Id || ownerThread != 0 && tid != ownerThread) return true;
                var buf = new StringBuilder(160);
                if (popup) GetClassNameW(w, buf, buf.Capacity);
                else GetWindowTextW(w, buf, buf.Capacity);
                if (buf.ToString() == (popup ? "#32768" : "Session Recovery · Background protection"))
                {
                    if (result != 0) { result = -1; return false; }
                    result = w;
                }
                return true;
            }, 0);
            return result;
        }
        nint WaitFor(bool popup, uint thread)
        {
            var elapsed = Stopwatch.StartNew();
            while (OwnsProcess() && elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                nint hwnd = Find(popup, thread);
                if (hwnd == -1) throw new IOException("Ambiguous owned tray window.");
                if (hwnd != 0) return hwnd;
                Thread.Sleep(100);
            }
            throw new IOException(popup ? "No menu from verified worker tray callback." : "No owned background window.");
        }
        nint owner;
        try { owner = WaitFor(false, 0); }
        catch { Evidence("MenuWindow", false); throw; }
        Evidence("MenuWindow", true);
        uint thread = GetWindowThreadProcessId(owner, out uint pid);
        if (!OwnsProcess() || thread == 0 || pid != worker.Id || Find(true, thread) != 0)
            throw new IOException("Cannot identify a unique owned worker for the tray callback.");
        // Arm() precedes WinUI construction and the native notification icon.
        // Don't post merely because the titled window already exists.
        var readiness = Stopwatch.StartNew();
        bool iconReady = false, fallbackVisible = false;
        while (OwnsProcess() && Find(false, 0) == owner && readiness.Elapsed < TimeSpan.FromSeconds(8))
        {
            iconReady = ObserveNotificationIcon(owner);
            fallbackVisible = IsWindowVisible(owner);
            if (iconReady || fallbackVisible) break;
            Thread.Sleep(100);
        }
        Evidence("MenuIconRect", iconReady);
        Evidence("MenuFallbackVisible", fallbackVisible);
        bool posted = OwnsProcess() && Find(false, 0) == owner && GetWindowThreadProcessId(owner, out pid) == thread &&
            pid == worker.Id && Find(true, thread) == 0 && PostMessageW(owner, 0x8351, 17, 0x205);
        if (!Evidence("MenuCallback", posted)) throw new IOException("Cannot open owned tray menu.");
        nint popup;
        try { popup = WaitFor(true, thread); }
        catch { Evidence("MenuPopup", false); throw; }
        Evidence("MenuPopup", true);
        Guid iid = typeof(IAccessibleMenu).GUID;
        int accessible = AccessibleObjectFromWindow(popup, 0xfffffffc, ref iid, out var menu);
        if (!Evidence("MenuAccessible", accessible == 0 && menu is not null) || menu is null)
            throw new IOException("Owned native menu is not accessible.");
        try
        {
            string label = resume ? "Resume protection" : "Pause protection";
            bool shape;
            try { shape = menu.ChildCount == 3 && menu[1] == "Open Studio" && menu[2] == label && menu[3] == "Stop background protection"; }
            catch { Evidence("MenuShape", false); throw; }
            if (!Evidence("MenuShape", shape)) throw new IOException("Unexpected owned native menu or pause state.");
            if (!OwnsProcess() || GetWindowThreadProcessId(popup, out pid) != thread || pid != worker.Id ||
                Find(true, thread) != popup) throw new IOException("Owned tray menu changed before selection.");
            try { menu.accDoDefaultAction(2); }
            catch { Evidence("MenuInvoked", false); throw; }
            Evidence("MenuInvoked", true);
        }
        finally { Marshal.FinalReleaseComObject(menu); }
    }
}
