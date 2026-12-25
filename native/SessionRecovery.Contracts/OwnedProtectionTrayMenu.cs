using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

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
        nint owner = WaitFor(false, 0);
        uint thread = GetWindowThreadProcessId(owner, out uint pid);
        if (!OwnsProcess() || thread == 0 || pid != worker.Id || Find(true, thread) != 0 ||
            !PostMessageW(owner, 0x8351, 17, 0x205)) throw new IOException("Cannot open owned tray menu.");
        nint popup = WaitFor(true, thread);
        Guid iid = typeof(IAccessibleMenu).GUID;
        if (AccessibleObjectFromWindow(popup, 0xfffffffc, ref iid, out var menu) != 0 || menu is null)
            throw new IOException("Owned native menu is not accessible.");
        try
        {
            string label = resume ? "Resume protection" : "Pause protection";
            if (menu.ChildCount != 3 || menu[1] != "Open Studio" || menu[2] != label || menu[3] != "Stop background protection")
                throw new IOException("Unexpected owned native menu or pause state.");
            if (!OwnsProcess() || GetWindowThreadProcessId(popup, out pid) != thread || pid != worker.Id ||
                Find(true, thread) != popup) throw new IOException("Owned tray menu changed before selection.");
            menu.accDoDefaultAction(2);
        }
        finally { Marshal.FinalReleaseComObject(menu); }
    }
}
