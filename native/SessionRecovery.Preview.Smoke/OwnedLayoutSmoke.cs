using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;

internal static class OwnedLayoutSmoke
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Monitor
    {
        public int Size;
        public Rect Bounds;
        public Rect Work;
        public int Flags;
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref Monitor info);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static void Verify(string executable, string directory)
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Bilalmesk/session-recovery" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") != "pull_request" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/pull/11/merge" ||
            Environment.GetEnvironmentVariable("GITHUB_RUN_ATTEMPT") != "1" ||
            Environment.GetEnvironmentVariable("GITHUB_HEAD_REF") != "bilalmesk/native-preview-ci")
            throw new InvalidOperationException("The product own-window test requires the approved disposable Windows runner.");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string publisher = Path.Combine(local, "Bilalmesk");
        string profile = Path.Combine(publisher, "Session Recovery Preview Data");
        string legacy = Path.Combine(local, "SessionRecovery");
        string installed = Path.Combine(publisher, "Session Recovery Preview");
        if (WasFound(profile) || WasFound(legacy) || WasFound(installed))
            throw new InvalidOperationException("The owned-window fixture requires a fresh account with no product data or installation.");
        string folder = Path.Combine(profile, "Own Window Layout");

        VerifyWindow(executable, directory, folder, arabic: false, initialReceipts: 0);
        VerifyWindow(executable, directory, folder, arabic: true, initialReceipts: 1);
        if (WasFound(legacy) || WasFound(installed) || Directory.GetFileSystemEntries(profile).Length != 1 ||
            Directory.GetFiles(folder, "move-*.srse").Length != 2)
            throw new InvalidOperationException("The test wrote outside the expected separate preview store.");
        // The newly created fictional data is on the disposable runner. No
        // delete/reset of an existing product or preview profile is attempted.
    }

    private static bool WasFound(string path) => Directory.Exists(path) || File.Exists(path);

    private static void VerifyWindow(string executable, string directory, string store, bool arabic, int initialReceipts)
    {
        string L(string en, string ar) => arabic ? ar : en;
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = directory };
        info.ArgumentList.Add(arabic ? "--preview-ar" : "--preview-en");
        if (arabic) info.ArgumentList.Add("--preview-compact");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No fresh preview fixture.");
        try
        {
            void Wait(string phase, Func<bool> ready)
            {
                long start = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(15))
                {
                    if (process.HasExited) throw new InvalidOperationException("Preview exited during " + phase);
                    try { if (ready()) return; }
                    catch (ElementNotAvailableException) { }
                    Thread.Sleep(40);
                }
                throw new TimeoutException("Owned window layout: " + phase);
            }

            Wait("exact default Home HWND", () => { process.Refresh(); return process.MainWindowHandle != 0; });
            nint hwnd = process.MainWindowHandle;
            var root = AutomationElement.FromHandle(hwnd);
            if (root.Current.ProcessId != process.Id || GetWindowThreadProcessId(hwnd, out uint owner) == 0 || owner != process.Id)
                throw new InvalidOperationException("Unknown app HWND; no input.");
            static Condition Id(string id) => new PropertyCondition(AutomationElement.AutomationIdProperty, id);
            AutomationElement? Find(string id) => root.FindFirst(TreeScope.Descendants, Id(id));
            Rect Measure()
            {
                if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != process.Id ||
                    !GetWindowRect(hwnd, out var rect)) throw new InvalidOperationException("No exact owned bounds.");
                return rect;
            }
            void ChangeOwned(Rect rect)
            {
                if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != process.Id ||
                    !SetWindowPos(hwnd, 0, rect.Left, rect.Top, rect.Width, rect.Height, 0x0004 | 0x0010))
                    throw new InvalidOperationException("Refusing change outside the owned synthetic window.");
                Wait("synthetic placement changed", () => Near(Measure(), rect));
            }
            void OpenOwnLayout()
            {
                Wait("Home own-window command is actionable", () => Find("HomeOwnedLayout") is { Current.IsEnabled: true });
                // Do not scroll to make the primary own-layout affordance
                // pass: both default/compact locales must show it above the sample card.
                try
                {
                    Wait("own-layout button and title visible before scrolling", () =>
                        Find("HomeOwnedLayout") is { Current.IsOffscreen: false } &&
                        Find("HomeOwnedLayoutTitle") is { Current.IsOffscreen: false });
                    Wait("mirrored Home own-layout column order", () =>
                    {
                        var a = Find("HomeOwnedLayout")?.Current.BoundingRectangle;
                        var t = Find("HomeOwnedLayoutTitle")?.Current.BoundingRectangle;
                        return a is { IsEmpty: false } action && t is { IsEmpty: false } title &&
                            (arabic ? action.Left < title.Left : action.Left > title.Left);
                    });
                }
                catch (TimeoutException error)
                {
                    var action = Find("HomeOwnedLayout");
                    var title = Find("HomeOwnedLayoutTitle");
                    bool actionVisible = action?.Current.IsOffscreen == false;
                    bool titleVisible = title?.Current.IsOffscreen == false;
                    bool usableBounds = action?.Current.BoundingRectangle.IsEmpty == false &&
                        title?.Current.BoundingRectangle.IsEmpty == false;
                    throw new TimeoutException($"{error.Message}. Fixture UIA: actionVisible={actionVisible}, " +
                        $"titleVisible={titleVisible}, usableBounds={usableBounds}; compact={arabic}.", error);
                }
                var entry = Find("HomeOwnedLayout") ?? throw new InvalidOperationException("Missing Home window-layout command.");
                Invoke(entry);
                Wait("owned window-layout dialog", () => Find("OwnLayoutDialog") is { Current.IsOffscreen: false });
            }
            void Button(string id, string name)
            {
                Wait("dialog command " + id, () =>
                    Find(id)?.FindFirst(TreeScope.Descendants,
                        new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.NameProperty, name))) is { Current.IsEnabled: true });
                var dialog = Find(id) ?? throw new InvalidOperationException("Missing designated layout dialog.");
                var button = dialog.FindFirst(TreeScope.Descendants,
                    new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.NameProperty, name)));
                Invoke(button ?? throw new InvalidOperationException("Missing designated layout dialog command."));
            }
            void Review()
            {
                OpenOwnLayout();
                Button("OwnLayoutDialog", L("Review saved layout", "مراجعة التخطيط المحفوظ"));
                Wait("explicit placement review, before move", () =>
                    Find("OwnLayoutReviewDialog") is { Current.IsOffscreen: false });
            }
            int Receipts() => Directory.Exists(store) ? Directory.GetFiles(store, "move-*.srse").Length : 0;
            void WaitForHomeFocus() => Wait("focus back on the exact Home command", () =>
                Find("HomeOwnedLayout") is { Current.HasKeyboardFocus: true, Current.IsOffscreen: false });
            var size = new Monitor { Size = Marshal.SizeOf<Monitor>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref size))
                throw new InvalidOperationException("No work area for the owned window.");
            uint dpi = GetDpiForWindow(hwnd);
            int minW = (int)Math.Ceiling(480.0 * dpi / 96);
            int minH = (int)Math.Ceiling(320.0 * dpi / 96);
            int width = Math.Min(size.Work.Width - 120, Math.Max(850, minW + 90));
            int height = Math.Min(size.Work.Height - 110, Math.Max(550, minH + 80));
            if (width < minW + 45 || height < minH + 45)
                throw new InvalidOperationException("Disposable desktop does not have a suitable work area.");
            Rect Box(int x, int y, int w, int h) => new()
                { Left = size.Work.Left + x, Top = size.Work.Top + y,
                  Right = size.Work.Left + x + w, Bottom = size.Work.Top + y + h };
            Rect saved = Box(30, 28, width, height);
            Rect different = Box(80, 55, width - 30, height - 30);
            Rect changedReview = Box(98, 69, width - 52, height - 42);
            ChangeOwned(saved);

            OpenOwnLayout();
            Button("OwnLayoutDialog", L("Close", "إغلاق"));
            WaitForHomeFocus();
            if (initialReceipts == 0 && Directory.Exists(store))
                throw new InvalidOperationException("Just opening and closing the layout dialog wrote a profile.");
            OpenOwnLayout();
            Button("OwnLayoutDialog", initialReceipts == 0 ? L("Save current layout", "حفظ التخطيط الحالي")
                : L("Replace saved layout", "استبدال التخطيط المحفوظ"));
            Button("OwnLayoutNotice", L("Done", "تم"));
            WaitForHomeFocus();
            string capture = Path.Combine(store, "saved-layout.srse");
            string identity = Path.Combine(store, "identity.srse");
            if (!IsSealed(capture) || !IsSealed(identity) || Receipts() != initialReceipts)
                throw new InvalidOperationException("The app did not save a protected layout and only that layout.");
            string hash = Hash(capture);
            string idHash = Hash(identity);

            ChangeOwned(different);
            Review();
            Button("OwnLayoutReviewDialog", L("Cancel", "إلغاء"));
            WaitForHomeFocus();
            if (!Near(Measure(), different) || Receipts() != initialReceipts)
                throw new InvalidOperationException("Cancelling review changed placement or persisted a receipt.");

            Review();
            ChangeOwned(changedReview);
            Button("OwnLayoutReviewDialog", L("Move this window", "نقل هذه النافذة"));
            Wait("stale review rejected without moving", () =>
                Find("OwnLayoutNotice")?.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, L(
                        "The window or saved layout changed. Review it again. Nothing moved.",
                        "تغيّرت النافذة أو تغيّر التخطيط المحفوظ. راجعه مجددًا. لم يُنقل شيء."))) is not null);
            Button("OwnLayoutNotice", L("Done", "تم"));
            WaitForHomeFocus();
            if (!Near(Measure(), changedReview) || Receipts() != initialReceipts)
                throw new InvalidOperationException("Stale geometry requested or applied a move.");

            Review();
            Button("OwnLayoutReviewDialog", L("Move this window", "نقل هذه النافذة"));
            Wait("actual owned geometry returned to capture with a verified receipt", () =>
                Near(Measure(), saved) && Find("OwnLayoutReceiptDialog")?.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, L(
                        "Verified: this preview window matches the saved layout.",
                        "تم التحقق: تطابق نافذة المعاينة التخطيط المحفوظ."))) is not null);
            Invoke(Find("OwnLayoutReviewUndo") ?? throw new InvalidOperationException("No previous-layout review present."));
            Wait("previous position shown without moving it", () =>
                Find("OwnLayoutReceiptDialog")?.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                    .Cast<AutomationElement>().Any(x => x.Current.Name.StartsWith(L("Before this move:", "قبل هذا النقل:"), StringComparison.Ordinal)
                    && x.Current.IsOffscreen == false) == true && Near(Measure(), saved));
            Button("OwnLayoutReceiptDialog", L("Done", "تم"));
            WaitForHomeFocus();
            if (!Near(Measure(), saved) || Receipts() != initialReceipts + 1 ||
                !Directory.GetFiles(store, "move-*.srse").All(IsSealed) || Hash(capture) != hash || Hash(identity) != idHash)
                throw new InvalidOperationException("Receipt review changed the window or its protected capture.");

            Console.WriteLine("PASS native owned preview HWND save, cancel, stale-position rejection, verified move, receipt and read-only Undo review (" +
                L("en", "ar compact") + ").");
        }
        finally
        {
            if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
                throw new InvalidOperationException("The exact test preview window did not close cleanly. No process was force-stopped.");
        }
    }

    private static bool Near(Rect a, Rect b) => Math.Abs(a.Left-b.Left)<=3 && Math.Abs(a.Top-b.Top)<=3 &&
        Math.Abs(a.Width-b.Width)<=3 && Math.Abs(a.Height-b.Height)<=3;

    private static void Invoke(AutomationElement element) =>
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    private static bool IsSealed(string path) => File.Exists(path) && File.ReadAllBytes(path).AsSpan().StartsWith("SRSE\r\n\u001a\n"u8);
}
