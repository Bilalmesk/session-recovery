using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Accessibility;

// Invoked solely by Verify-Installer on the isolated hosted fixture. SetupLdr's
// direct Setup.tmp child owns the wizard, not the outer Setup.exe.
internal static class HostedFinishSmoke
{
    private delegate bool Walk(nint hwnd, nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Walk visit, nint param);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint root, Walk visit, nint param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint hwnd, uint msg, nuint count, StringBuilder text,
        uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint hwnd, uint message, nuint wparam, nint lparam);
    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static void Until(Process owner, string step, Func<bool> test)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 60)
        {
            Require(!owner.HasExited, "Process exited during " + step);
            try { if (test()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(75);
        }
        throw new TimeoutException(step);
    }

    internal static void Drive(int pid, bool arabic, bool launch)
    {
        HostedInstallScope.RequireHost();
        using var process = Process.GetProcessById(pid);
        using var current = Process.GetCurrentProcess();
        Require(process.SessionId == current.SessionId &&
            string.Equals(Path.GetFileName(process.MainModule?.FileName), "Setup.tmp", StringComparison.OrdinalIgnoreCase),
            "Wrong wizard process.");
        bool Owned(nint hwnd) => !process.HasExited && GetWindowThreadProcessId(hwnd, out var id) != 0 &&
            id == pid && IsWindowVisible(hwnd);
        nint Find(nint parent, string type, string? caption = null)
        {
            List<nint> matches = [];
            bool Inspect(nint hwnd, nint unused)
            {
                if (!Owned(hwnd)) return true;
                var text = new StringBuilder(256);
                if (GetClassName(hwnd, text, text.Capacity) == 0 || text.ToString() != type) return true;
                if (caption != null && (SendMessageTimeout(hwnd, 0x000D, (nuint)text.Capacity, text.Clear(),
                    2, 1000, out _) == 0 || text.ToString().Replace("&", "") != caption)) return true;
                matches.Add(hwnd);
                return true;
            }
            if (parent == 0) EnumWindows(Inspect, 0);
            else EnumChildWindows(parent, Inspect, 0);
            return matches.SingleOrDefault();
        }
        nint root = 0;
        Until(process, "owned Setup wizard", () => (root = Find(0, "TWizardForm")) != 0);
        void Click(string label)
        {
            nint button = 0;
            Until(process, "enabled " + label, () => Owned(root) &&
                (button = Find(root, "TNewButton", label)) != 0 && IsWindowEnabled(button));
            Require(Owned(button) && PostMessage(button, 0x00F5, 0, 0), "Could not post BM_CLICK.");
        }
        var next = arabic ? "التالي >" : "Next >";
        Click(next);
        Until(process, "installation directory page", () => Find(root, "TNewPathEdit") != 0);
        Click(next);
        Click(arabic ? "تثبيت" : "Install");
        var finish = arabic ? "إنهاء" : "Finish";
        var choice = arabic ? "تشغيل معاينة استعادة الجلسة" : "Launch Session Recovery Preview";
        nint list = 0;
        Until(process, "launch checklist on Finish", () => Find(root, "TNewButton", finish) != 0 &&
            (list = Find(root, "TNewCheckListBox")) != 0 && IsWindowEnabled(list));

        IAccessible Read()
        {
            Require(Owned(list) && Owned(root), "Wizard lost its checklist.");
            var iid = typeof(IAccessible).GUID;
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(list, 0xfffffffc, ref iid, out var item));
            Require(item.accChildCount == 1 && item.get_accName(1) == choice &&
                item.get_accRole(1) is 0x2c, "Expected one localized MSAA check button.");
            return item;
        }
        bool Checked()
        {
            int state = (int)Read().get_accState(1);
            Require((state & (0x01 | 0x20 | 0x8000 | 0x10000)) == 0, "Launch option not available.");
            return (state & 0x10) != 0;
        }
        Require(!Checked(), "Launch must start unchecked.");
        if (launch)
        {
            // Inno 7.1.1's MSAA implementation has no default action. Focus
            // only the single item and send Space to that exact HWND.
            Read().accSelect(3, 1); // TAKEFOCUS | TAKESELECTION
            Until(process, "focused launch choice", () => ((int)Read().get_accState(1) & 4) != 0);
            Require(!Checked() && Owned(list) &&
                PostMessage(list, 0x100, 0x20, 0x390001) &&
                PostMessage(list, 0x101, 0x20, unchecked((nint)0xc0390001)), "Could not post Space.");
            Until(process, "checked launch choice", Checked);
        }
        Require(Checked() == launch, "Incorrect launch choice.");
        Require(Process.GetProcessesByName("SessionRecovery.Preview").Length == 0,
            "Preview started before Finish.");
        Click(finish);
        Require(process.WaitForExit(30000) && process.ExitCode == 0, "Wizard did not exit cleanly.");
    }

    internal static void VerifyHome(int pid)
    {
        var directory = HostedInstallScope.Require();
        using var process = Process.GetProcessById(pid);
        using var current = Process.GetCurrentProcess();
        Require(process.SessionId == current.SessionId &&
            string.Equals(process.MainModule?.FileName, Path.Combine(directory, "SessionRecovery.Preview.exe"),
                StringComparison.OrdinalIgnoreCase), "Wrong launched image.");
        Until(process, "installed preview Home", () =>
        {
            process.Refresh();
            if (process.MainWindowHandle == 0) return false;
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            Require(window.Current.ProcessId == pid, "Wrong Home window.");
            AutomationElement? Find(string id) => window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            return Find("RecoveryHomeTitle") is { Current.IsOffscreen: false } &&
                Find("HomeSampleCount")?.Current.Name.EndsWith(": 4", StringComparison.Ordinal) == true &&
                Find("HomeOpenStudio") is { Current.IsEnabled: true };
        });
        Require(process.CloseMainWindow() && process.WaitForExit(10000) && process.ExitCode == 0,
            "Installed preview did not exit normally.");
    }
}
