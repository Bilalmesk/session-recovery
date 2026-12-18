using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Text.Json;
using Accessibility;
using Microsoft.Win32.SafeHandles;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    // GetProcessById alone does not retain a handle for ExitCode. Hold only
    // synchronize and query access to the verified process before closing it.
    private static SafeProcessHandle ObserveExit(Process process)
    {
        const uint synchronize = 0x00100000, queryLimitedInformation = 0x1000, waitTimeout = 258;
        var handle = OpenProcess(synchronize | queryLimitedInformation, false, (uint)process.Id);
        if (!handle.IsInvalid && WaitForSingleObject(handle, 0) == waitTimeout) return handle;
        handle.Dispose();
        throw new InvalidOperationException("Could not retain the running fixture process to verify exit.");
    }

    private static void VerifyExit(SafeProcessHandle process, uint milliseconds, string stage)
    {
        uint waited = WaitForSingleObject(process, milliseconds);
        Require(waited == 0, $"{stage} did not signal exit (wait status 0x{waited:X8}).");
        Require(GetExitCodeProcess(process, out uint code), $"{stage} did not provide an exit code.");
        Require(code == 0, $"{stage} exited with 0x{code:X8}.");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static void Until(Process owner, string step, Func<bool> test, Func<string>? describe = null)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 60)
        {
            Require(!owner.HasExited, "Process exited during " + step);
            try { if (test()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(75);
        }
        throw new TimeoutException(describe is null ? step : step + ": " + describe());
    }

    private static void RequireDesktopLab()
    {
        using var self = Process.GetCurrentProcess();
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        Require(OperatingSystem.IsWindows() && Environment.UserInteractive && self.SessionId != 0 &&
            Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP") == "1" &&
            Environment.UserName.StartsWith("srLab", StringComparison.Ordinal) &&
            !principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator),
            "Expected interactive standard lab user.");
    }

    internal static void Drive(int pid, bool arabic, bool launch, bool desktop = false)
    {
        if (desktop) RequireDesktopLab();
        else HostedInstallScope.RequireHost();
        using var process = Process.GetProcessById(pid);
        using var current = Process.GetCurrentProcess();
        Require(process.SessionId == current.SessionId &&
            string.Equals(Path.GetFileName(process.MainModule?.FileName), "Setup.tmp", StringComparison.OrdinalIgnoreCase),
            "Wrong wizard process.");
        bool Owned(nint hwnd) => !process.HasExited && GetWindowThreadProcessId(hwnd, out var id) != 0 &&
            id == pid && IsWindowVisible(hwnd);
        List<nint> Windows(nint parent)
        {
            List<nint> handles = [];
            bool Inspect(nint hwnd, nint unused)
            {
                if (Owned(hwnd)) handles.Add(hwnd);
                return true;
            }
            if (parent == 0) EnumWindows(Inspect, 0);
            else EnumChildWindows(parent, Inspect, 0);
            return handles;
        }
        static string Class(nint hwnd)
        {
            var text = new StringBuilder(128);
            return GetClassName(hwnd, text, text.Capacity) == 0 ? "" : text.ToString();
        }
        static string? Caption(nint hwnd)
        {
            var text = new StringBuilder(512);
            return SendMessageTimeout(hwnd, 0x000D, (nuint)text.Capacity, text, 2, 1000, out _) == 0
                ? null : text.ToString();
        }
        static string? ButtonLabel(nint hwnd)
        {
            var raw = Caption(hwnd);
            // Also ignore RTL direction markers that have no display width.
            return raw is null ? null : string.Concat(raw.Where(ch => ch != '&' &&
                char.GetUnicodeCategory(ch) != UnicodeCategory.Format)).Trim();
        }
        static bool IsButton(nint hwnd) => Class(hwnd) is "TNewButton" or "Button";
        nint root = 0;
        nint FindChild(Func<nint, bool> match) => Windows(root).SingleOrDefault(match);
        string Describe()
        {
            // All HWNDs come from the exact Setup.tmp process. Log structure,
            // not Edit/capture contents or installer/account paths.
            var forms = Windows(0).Take(8).Select(h => $"{Class(h)} enabled={IsWindowEnabled(h)}");
            var controls = root == 0 ? [] : Windows(root);
            var buttons = controls.Where(IsButton).Take(12).Select(h =>
                $"{Class(h)} caption={JsonSerializer.Serialize(Caption(h))} enabled={IsWindowEnabled(h)}");
            return $"locale={(arabic ? "ar" : "en")}; forms=[{string.Join(", ", forms)}]; " +
                $"buttons=[{string.Join(", ", buttons)}]; child classes=[{string.Join(", ", controls.Select(Class).Distinct().Take(16))}]";
        }
        Until(process, "owned Setup wizard", () => (root = Windows(0).SingleOrDefault(
            h => Class(h) == "TWizardForm")) != 0, Describe);
        bool ButtonMatches(nint hwnd, string label) =>
            Owned(hwnd) && IsButton(hwnd) && IsWindowEnabled(hwnd) && ButtonLabel(hwnd) == label;
        bool Heading(string name) => Windows(root).Any(h => (Class(h) is "TNewStaticText" or "Static") &&
            Caption(h)?.Trim() == name);
        void Click(string page, string heading, string label)
        {
            nint button = 0;
            Until(process, $"{page}: enabled {label}", () => Owned(root) && IsWindowEnabled(root) && Heading(heading) &&
                (button = FindChild(h => ButtonMatches(h, label))) != 0, Describe);
            Require(ButtonMatches(button, label) && IsWindowEnabled(root) && Heading(heading) &&
                PostMessage(button, 0x00F5, 0, 0),
                $"{page}: could not click the exact enabled Setup button.");
        }
        // Inno 7.1.1 SetActiveLanguage removes the legacy " >" suffix after
        // parsing the .isl files. These are the runtime captions with the
        // accelerator removed, not the literal messages in Default/Arabic.isl.
        var next = arabic ? "التالي" : "Next";
        var preview = desktop ? "Session Recovery Desktop Test" : "Session Recovery Preview";
        var welcome = arabic ? $"مرحبا بكم في معالج تثبيت {preview}" : $"Welcome to the {preview} Setup Wizard";
        Click("welcome", welcome, next);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var destination = Path.Combine(local, "Bilalmesk", desktop ? "Session Recovery Desktop Test App" : "Session Recovery Preview");
        Until(process, "installation directory page", () =>
            FindChild(h => (Class(h) is "TNewPathEdit" or "Edit") &&
                string.Equals(Caption(h), destination, StringComparison.OrdinalIgnoreCase)) != 0, Describe);
        var directory = arabic ? "تحديد موقع الوِجْهة" : "Select Destination Location";
        Click("directory", directory, next);
        var ready = arabic ? "جاهز للتثبيت" : "Ready to Install";
        Click("ready", ready, arabic ? "تثبيت" : "Install");
        var finish = arabic ? "إنهاء" : "Finish";
        var choice = desktop ? "Launch Session Recovery Desktop Test" : arabic ? "تشغيل معاينة استعادة الجلسة" : "Launch Session Recovery Preview";
        var finished = arabic ? $"إنهاء معالج تثبيت {preview}" : $"Completing the {preview} Setup Wizard";
        var preparing = arabic ? "التحضير للتثبيت" : "Preparing to Install";
        var cannotContinue = arabic ? "لا يمكن لبرنامج الإعداد المتابعة. يرجى الضغط على \"إلغاء\" للخروج." :
            "Setup cannot continue. Please click Cancel to exit.";
        nint list = 0;
        Until(process, "launch checklist on Finish", () =>
        {
            if (Heading(preparing) && Windows(root).Any(h => (Class(h) is "TNewStaticText" or "Static") &&
                Caption(h)?.TrimEnd().EndsWith(cannotContinue, StringComparison.Ordinal) == true))
                throw new InvalidOperationException("Setup refused to prepare the install. " + Describe());
            return Heading(finished) && FindChild(h => ButtonMatches(h, finish)) != 0 &&
                (list = FindChild(h => Class(h) == "TNewCheckListBox")) != 0 && IsWindowEnabled(list);
        }, Describe);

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
            Until(process, "focused launch choice", () => ((int)Read().get_accState(1) & 4) != 0, Describe);
            Require(!Checked() && Owned(list) &&
                PostMessage(list, 0x100, 0x20, 0x390001) &&
                PostMessage(list, 0x101, 0x20, unchecked((nint)0xc0390001)), "Could not post Space.");
            Until(process, "checked launch choice", Checked, Describe);
        }
        Require(Checked() == launch, "Incorrect launch choice.");
        Require(Process.GetProcessesByName(desktop ? "SessionRecovery.DesktopTest" : "SessionRecovery.Preview").Length == 0,
            "Preview started before Finish.");
        using var exitHandle = ObserveExit(process);
        Click("finished", finished, finish);
        VerifyExit(exitHandle, 30000, "Setup wizard");
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    // No clipboard contents are logged. Only read after explicit Copy in the disposable session.
    internal static void RunDesktopFixture()
    {
        RequireDesktopLab();
        var thread = new Thread(() =>
        {
            var window = new System.Windows.Window { Width = 320, Height = 140, Title = "Disposable lab window",
                Content = "Synthetic capture target" };
            window.ShowDialog();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private static void ReviewReport(Process app)
    {
        var root = AutomationElement.FromHandle(app.MainWindowHandle);
        AutomationElement? Find(string id) => root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        void Click(string id)
        {
            Until(app, id, () => Find(id) is { Current.IsEnabled: true });
            var control = Find(id)!;
            Require(control.Current.ProcessId == app.Id, "Control owner changed.");
            ((InvokePattern)control.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }
        var preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Desktop Test Data", "Preferences", "preferences-0001.srp");
        Require(!File.Exists(preferences), "Expected fresh settings.");
        const string fixtureName = "SRDesktopFixture.exe";
        var fixturePath = Path.Combine(AppContext.BaseDirectory, fixtureName);
        void ChangeRule(string expected, string next)
        {
            Click("DesktopOrganize");
            Until(app, "capture exclusions field", () => Find("DesktopExclusions") is { Current.IsEnabled: true });
            var editor = (ValuePattern)Find("DesktopExclusions")!.GetCurrentPattern(ValuePattern.Pattern);
            Require(editor.Current.Value == expected, "Exclusion readback mismatch.");
            editor.SetValue(next);
            Until(app, "exclusion edit", () => editor.Current.Value == next);
        }
        ChangeRule("", fixtureName);
        Click("PrimaryButton");
        Until(app, "protected preference saved", () => File.Exists(preferences) &&
            new FileInfo(preferences).Length > 0 && Find("DesktopOrganize") is { Current.IsEnabled: true });
        using var fixture = Process.Start(new ProcessStartInfo(fixturePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to open the fixture.");
        Until(app, "disposable window", () =>
        {
            fixture.Refresh();
            return fixture.MainWindowHandle != 0 && fixture.MainWindowTitle == "Disposable lab window";
        });
        Click("LocalCaptureStart");
        Until(app, "excluded matching fixture", () => Find("LocalCaptureStatus")?.Current.Name
            .Contains("Excluded by settings: 1") == true);
        if (Find("LocalCaptureCancel") is { Current.IsOffscreen: false }) Click("LocalCaptureCancel");
        ChangeRule(fixtureName, "");
        Click("PrimaryButton");
        Until(app, "new preference revision", () => File.Exists(preferences.Replace("0001.srp", "0002.srp")) &&
            Find("DesktopOrganize") is { Current.IsEnabled: true });
        Click("LocalCaptureStart");
        SelectionItemPattern? fixtureItem = null;
        Until(app, "owned fixture row", () =>
        {
            var choices = Find("LocalCaptureChoices");
            if (choices is null) return false;
            foreach (AutomationElement item in choices.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                if (!item.Current.Name.Contains(fixtureName, StringComparison.OrdinalIgnoreCase)) continue;
                for (var target = item; target is not null && !target.Equals(choices);
                    target = TreeWalker.ControlViewWalker.GetParent(target))
                    if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object row))
                    {
                        fixtureItem = (SelectionItemPattern)row;
                        return true;
                    }
            }
            return false;
        });
        fixtureItem!.Select();
        var consent = (TogglePattern)Find("ScheduleConsent")!.GetCurrentPattern(TogglePattern.Pattern);
        Require(consent.Current.ToggleState == ToggleState.Off, "Periodic capture must start off.");
        consent.Toggle();
        Until(app, "schedule opted in", () => consent.Current.ToggleState == ToggleState.On);
        Click("LocalCaptureSave");
        Until(app, "one application saved", () => Find("LocalCaptureStatus")?.Current.Name
            .Contains("Capture saved · Apps: 1 · Folders: 0") == true);
        Click("SchedulePause");
        Until(app, "paused", () => Find("SchedulePause")?.Current.Name == "Resume");
        Click("SchedulePause");
        Until(app, "resumed", () => Find("SchedulePause")?.Current.Name == "Pause");
        var records = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Desktop Test Data", "Local Captures");
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(220) && Directory.GetFiles(records, "capture-*.srse").Length == 1)
        {
            Require(!app.HasExited, "Application closed while waiting for checkpoint.");
            Thread.Sleep(1000);
        }
        Require(timer.Elapsed > TimeSpan.FromSeconds(170) &&
            Directory.GetFiles(records, "capture-*.srse").Length == 2, "Expected a three-minute checkpoint.");
        Until(app, "read back checkpoint", () => Find("ScheduleStatus")?.Current.Name.Contains("Saved") == true);
        Click("ScheduleStop");
        Until(app, "schedule stopped", () => Find("ScheduleStop") is null or { Current.IsOffscreen: true });
        Click("DesktopProtection");
        void Enable(string id)
        {
            Until(app, id, () => Find(id) is { Current.IsEnabled: true });
            var toggle = (TogglePattern)Find(id)!.GetCurrentPattern(TogglePattern.Pattern);
            Require(toggle.Current.ToggleState == ToggleState.Off, "Unexpected automatic opt-in.");
            toggle.Toggle();
            Until(app, id, () => toggle.Current.ToggleState == ToggleState.On);
        }
        Enable("ProtectionStartup");
        Enable("ProtectionUndo");
        Click("PrimaryButton");
        Until(app, "protection saved", () => Find("LocalCaptureStatus")?.Current.Name.Contains("Protection settings saved.") == true);
        int original = fixture.Id;
        Require(fixture.CloseMainWindow() && fixture.WaitForExit(15000), "Lab window still open.");
        var undoImage = Path.Combine(AppContext.BaseDirectory, "SRUndoFixture.exe");
        using var undoFixture = Process.Start(new ProcessStartInfo(undoImage) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start safety fixture.");
        Until(app, "second disposable app", () => { undoFixture.Refresh(); return undoFixture.MainWindowTitle == "Disposable lab window"; });
        void Choose(string listId)
        {
            SelectionItemPattern? row = null;
            Until(app, "select synthetic row", () =>
            {
                if (Find(listId) is not { } list) return false;
                foreach (AutomationElement item in list.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    if (!item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern)) continue;
                    row = (SelectionItemPattern)pattern;
                    return true;
                }
                return false;
            });
            row!.Select();
        }
        void NoLaunch()
        {
            Require(Process.GetProcessesByName("SRDesktopFixture").Length == 0, "Unexpected fixture launch.");
        }
        Choose("LocalCaptureHistory");
        Click("DesktopDrill");
        Until(app, "no-launch comparison", () => Find("LocalCaptureStatus")?.Current.Name.Contains(
            "Available now: 1/1. No launches. Excluded by current settings: 0.") == true);
        NoLaunch();
        Click("LocalCaptureOpenRestore");
        Choose("LocalRestoreChoices");
        void Review()
        {
            Click("LocalRestoreNext");
            Until(app, "reviewed exact fixture", () => Find("LocalRestoreExactItems")?.FindFirst(
                TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, fixturePath,
                    PropertyConditionFlags.IgnoreCase)) != null && Find("LocalRestoreConsentCheck") is { Current.IsEnabled: true });
            Require(Find("LocalRestoreOpen") is { Current.IsEnabled: false }, "Missing consent gate.");
            NoLaunch();
        }
        Review();
        Click("LocalRestoreBack");
        Until(app, "cancelled", () => Find("LocalRestoreStatus")?.Current.Name.Contains("Review cancelled") == true);
        NoLaunch();
        Review();
        var acknowledge = (TogglePattern)Find("LocalRestoreConsentCheck")!.GetCurrentPattern(TogglePattern.Pattern);
        Require(acknowledge.Current.ToggleState == ToggleState.Off, "Consent must start off.");
        acknowledge.Toggle();
        Until(app, "explicit consent", () => Find("LocalRestoreOpen") is { Current.IsEnabled: true });
        NoLaunch();
        Click("LocalRestoreOpen");
        Until(app, "request recorded", () => Find("LocalRestoreStatus")?.Current.Name.Contains("Windows acknowledged 1 requests. App windows observed: 1/1.") == true);
        Until(app, "reopened owned window", () =>
        {
            var processes = Process.GetProcessesByName("SRDesktopFixture");
            try
            {
                return processes.Length == 1 && processes[0].Id != original &&
                    string.Equals(processes[0].MainModule?.FileName, fixturePath, StringComparison.OrdinalIgnoreCase) &&
                    processes[0].MainWindowHandle != 0 && processes[0].MainWindowTitle == "Disposable lab window";
            }
            finally { foreach (var process in processes) process.Dispose(); }
        });
        using var reopened = Process.GetProcessesByName("SRDesktopFixture").Single();
        Require(string.Equals(reopened.MainModule?.FileName, fixturePath, StringComparison.OrdinalIgnoreCase) &&
            reopened.CloseMainWindow() && reopened.WaitForExit(15000), "Could not close the reopened fixture.");
        Click("LocalRestoreBack");
        Until(app, "undo checkpoint read back", () => Find("DesktopUndo") is { Current.IsEnabled: true } &&
            Directory.GetFiles(records, "capture-*.srse").Length == 3);
        Require(undoFixture.CloseMainWindow() && undoFixture.WaitForExit(15000), "Failed to close safety fixture.");
        uint before = GetClipboardSequenceNumber();
        Click("LocalDesktopSupportReport");
        Until(app, "report entry", () => Find("LocalDesktopSupportCopy") is { Current.IsEnabled: false });
        Click("LocalDesktopSupportGenerate");
        Until(app, "report preview", () => Find("LocalDesktopSupportCopy") is { Current.IsEnabled: true });
        var text = Find("LocalDesktopSupportPreview")?.Current.Name?.Replace("\r\n", "\n").TrimEnd() ?? "";
        Require(text.Contains("Build revision: " + Environment.GetEnvironmentVariable("SR_TEST_REVISION")) &&
            text.Contains("Latest capture stage (this window): save returned") &&
            text.Contains("Latest restore stage (this window): requests recorded, window seen for each direct app") &&
            text.Contains("Visible outcome (your observation): unknown") &&
            !text.Contains(fixtureName, StringComparison.OrdinalIgnoreCase) && !text.Contains("Disposable lab window") &&
            !text.Contains("://") && !text.Contains('\\') && text.Length < 1000, "Unexpected report fields.");
        Console.WriteLine("Fields verified");
        Require(before == GetClipboardSequenceNumber(), "Clipboard changed before Copy.");
        Click("LocalDesktopSupportCopy");
        Until(app, "explicit copy", () => GetClipboardSequenceNumber() != before);
        bool same = false;
        var reader = new Thread(() =>
        {
            try { same = System.Windows.Clipboard.GetText().Replace("\r\n", "\n").TrimEnd() == text; }
            catch (ExternalException) { }
        });
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();
        Require(reader.Join(5000) && same, "Clipboard does not match preview.");
        var close = root.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "CloseButton"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
        if (close is not null && close.Current.ProcessId == app.Id)
            ((InvokePattern)close.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Click("DesktopUndo");
        Until(app, "review exact safety target", () => Find("LocalRestoreChoices")?.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, undoImage, PropertyConditionFlags.IgnoreCase)) != null);
        Require(Process.GetProcessesByName("SRUndoFixture").Length == 0, "Undo review issued a launch.");
        Click("LocalRestoreBack");
    }

    internal static void VerifyHome(int pid, bool desktop = false)
    {
        if (desktop) RequireDesktopLab();
        var directory = desktop ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Desktop Test App") : HostedInstallScope.Require();
        using var process = Process.GetProcessById(pid);
        using var current = Process.GetCurrentProcess();
        Require(process.SessionId == current.SessionId &&
            string.Equals(process.MainModule?.FileName, Path.Combine(directory, desktop ? "SessionRecovery.DesktopTest.exe" : "SessionRecovery.Preview.exe"),
                StringComparison.OrdinalIgnoreCase), "Wrong launched image.");
        Until(process, "installed preview Home", () =>
        {
            process.Refresh();
            if (process.MainWindowHandle == 0) return false;
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            Require(window.Current.ProcessId == pid, "Wrong Home window.");
            AutomationElement? Find(string id) => window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            if (desktop)
                return Find("LocalCaptureStart") is { Current.IsEnabled: true } &&
                    Find("LocalDesktopSupportReport") is { Current.IsOffscreen: false };
            return Find("RecoveryHomeTitle") is { Current.IsOffscreen: false } &&
                Find("HomeSampleCount")?.Current.Name.EndsWith(": 4", StringComparison.Ordinal) == true &&
                Find("HomeOpenStudio") is { Current.IsEnabled: true };
        });
        if (desktop) ReviewReport(process);
        using var exitHandle = ObserveExit(process);
        Require(process.CloseMainWindow(), "Could not close the installed preview.");
        VerifyExit(exitHandle, 10000, "Installed preview");
    }
}
