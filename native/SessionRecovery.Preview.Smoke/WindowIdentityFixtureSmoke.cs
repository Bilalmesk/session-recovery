using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using SessionRecovery.Core;

// Proves per-window identity and unsaved-work evidence on Windows, including the case the
// feature is built around: a window that never answers must not hold the capture, must not
// vanish from it, and must not be reported as clean.
//
// Four host processes each own one window, from four copies of this executable so every
// window is a separate capture target: one app window that marks its own name, one app
// window with no marker, one plain window that offers nothing but a caption, and one
// window whose thread never pumps a message.
internal static class WindowIdentityFixtureSmoke
{
    private const string Prefix = "Window Identity Fixture";
    private const string IdPrefix = "WindowIdentityFixture";

    internal static void Host(string kind)
    {
        if (kind is "dirty" or "clean")
        {
            var thread = new Thread(() =>
            {
                _ = new Application();
                var window = new Window
                {
                    Title = kind == "dirty" ? Prefix + " - notes.txt*" : Prefix + " - notes.txt",
                    Width = 420, Height = 240
                };
                AutomationProperties.SetAutomationId(window, IdPrefix + kind);
                window.Show();
                System.Windows.Threading.Dispatcher.Run();
            }) { IsBackground = false, Name = "Session Recovery identity fixture" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return;
        }
        RawHost(kind == "blocked" ? Prefix + " - wedged" : Prefix + " - caption only", pump: kind != "blocked");
    }

    internal static void Verify()
    {
        string self = Environment.ProcessPath ?? throw new InvalidOperationException("This fixture needs its own executable path.");
        string source = Path.GetDirectoryName(self)!;
        string name = Path.GetFileName(self);
        // This runner is disposable, and an earlier step can leave a copy of this executable
        // running with a window. Those would count as capture targets here, so clear them
        // before the fixture's own hosts start.
        foreach (var leftover in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(self)))
        {
            if (leftover.Id == Environment.ProcessId) continue;
            try { leftover.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            leftover.Dispose();
        }

        string root = Path.Combine(Path.GetTempPath(), "sr-window-identity");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        var hosts = new List<Process>();
        try
        {
            foreach (string kind in new[] { "dirty", "clean", "title", "blocked" })
            {
                string folder = Path.Combine(root, kind);
                Directory.CreateDirectory(folder);
                // A separate path per window, so each one is its own capture target rather
                // than being merged with the others by path.
                foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
                var start = new ProcessStartInfo(Path.Combine(folder, name)) { UseShellExecute = false };
                start.ArgumentList.Add("--window-identity-host");
                start.ArgumentList.Add(kind);
                var host = Process.Start(start) ?? throw new InvalidOperationException($"The {kind} host did not start.");
                hosts.Add(host);
                Wait(host, $"the {kind} window", () => Find(host.Id, Prefix) != 0);
            }

            var service = LocalCaptureService.OpenProfile(CaptureDataProfile.DesktopTest);
            var clock = Stopwatch.StartNew();
            var draft = service.DiscoverAsync(CancellationToken.None).GetAwaiter().GetResult();
            clock.Stop();
            if (clock.Elapsed > TimeSpan.FromSeconds(25))
                throw new InvalidOperationException($"The capture took {clock.Elapsed.TotalSeconds:0.0}s with one wedged window present.");

            var rows = draft.Items.Where(item => item.Window is { } evidence &&
                evidence.App.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (rows.Length != 4)
                throw new InvalidOperationException($"Expected four fixture windows in the capture, found {rows.Length} of {draft.Items.Count} rows.");
            Console.WriteLine("PASS a wedged window costs the capture a bounded wait and the other windows still land.");

            var marked = rows.Where(row => row.Window!.Document == WindowDocumentState.Dirty).ToArray();
            if (marked.Length != 1 || marked[0].Window!.Identity != WindowIdentitySource.Automation ||
                !marked[0].Window!.Basis.Contains("app's own window name", StringComparison.Ordinal))
                throw new InvalidOperationException("The app that marks its own window name was not recorded as dirty by the app's own claim.");
            Console.WriteLine("PASS an app that marks its own window name is recorded as dirty, and the basis names the app's claim.");

            var quiet = rows.Where(row => row.Window!.Document == WindowDocumentState.CleanNoSignal &&
                row.Window!.Identity == WindowIdentitySource.Automation).ToArray();
            if (quiet.Length != 1 || !quiet[0].Window!.Basis.Contains("no signal, not saved", StringComparison.Ordinal))
                throw new InvalidOperationException("A readable app window with no marker was not recorded as no signal rather than saved.");
            Console.WriteLine("PASS a readable app window with no marker is recorded as no signal, not as saved.");

            // The wedged window is also title-only, but it is reported as unknown; this row
            // is the readable window that offers nothing but its caption.
            var caption = rows.Where(row => row.Window!.Identity == WindowIdentitySource.Title &&
                row.Window!.Document != WindowDocumentState.Unreadable).ToArray();
            if (caption.Length != 1 || caption[0].Window!.AutomationId is not null ||
                !caption[0].Detail.Contains("restoring it is a guess", StringComparison.Ordinal))
                throw new InvalidOperationException("A window with no app identity did not record that a restore of it would be a guess.");
            if (rows.Any(row => row.Summary.Contains("Title only", StringComparison.Ordinal)))
                throw new InvalidOperationException("A review row carried how the window was measured instead of only whether the work is safe.");
            Console.WriteLine("PASS a caption-only window keeps the measurement off the row and says in its detail that restoring it is a guess.");

            var wedged = rows.Where(row => row.Window!.Document == WindowDocumentState.Unreadable).ToArray();
            if (wedged.Length != 1 || !wedged[0].Window!.Basis.Contains("did not answer within", StringComparison.Ordinal) ||
                !wedged[0].Summary.Contains("Unsaved state unknown", StringComparison.Ordinal))
                throw new InvalidOperationException("The window that never answered was not recorded as unknown rather than clean.");
            Console.WriteLine("PASS a window that never answers is recorded as unknown, not clean, and stays in the capture.");
        }
        finally
        {
            foreach (var host in hosts)
            {
                try { if (!host.HasExited) host.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                host.Dispose();
            }
        }
    }

    private static void Wait(Process process, string what, Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (process.HasExited) throw new InvalidOperationException($"The process for {what} exited before it appeared.");
            if (ready()) return;
            Thread.Sleep(200);
        }
        throw new InvalidOperationException($"{what} did not appear.");
    }

    private static nint Find(int processId, string prefix)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            if (GetWindowThreadProcessId(window, out uint owner) == 0 || owner != (uint)processId ||
                !IsWindowVisible(window) || GetWindowTextLengthW(window) == 0) return true;
            var text = new System.Text.StringBuilder(512);
            if (GetWindowTextW(window, text, text.Capacity) > 0 &&
                text.ToString().StartsWith(prefix, StringComparison.Ordinal)) { found = window; return false; }
            return true;
        }, 0);
        return found;
    }

    private static void RawHost(string title, bool pump)
    {
        keepAlive = (window, message, w, l) => DefWindowProcW(window, message, w, l);
        nint instance = GetModuleHandleW(null);
        var windowClass = new WindowClass
        {
            size = (uint)Marshal.SizeOf<WindowClass>(), procedure = Marshal.GetFunctionPointerForDelegate(keepAlive), instance = instance,
            className = "SessionRecoveryWindowIdentityFixture"
        };
        if (RegisterClassExW(ref windowClass) == 0) throw new InvalidOperationException("The fixture window class could not be registered.");
        nint window = CreateWindowExW(0, windowClass.className, title, 0x00CF0000u /* WS_OVERLAPPEDWINDOW */,
            40, 40, 420, 240, 0, 0, instance, 0);
        if (window == 0) throw new InvalidOperationException("The fixture window could not be created.");
        ShowWindow(window, 5 /* SW_SHOW */);
        if (!pump)
        {
            // Visible, and deliberately never pumps: this is the wedged app the capture has
            // to survive. It is not slow, it simply never answers.
            new ManualResetEventSlim(false).Wait();
            return;
        }
        while (GetMessageW(out Message message, 0, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
    }

    private delegate nint WindowProcedure(nint window, uint message, nint w, nint l);
    private static WindowProcedure? keepAlive;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint size, style;
        public nint procedure;
        public int classExtra, windowExtra;
        public nint instance, icon, cursor, background;
        public string? menu;
        public string className;
        public nint smallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint window;
        public uint id;
        public nint w, l;
        public uint time;
        public int x, y;
    }

    private delegate bool WindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, System.Text.StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint extended, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProcW(nint window, uint message, nint w, nint l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? module);
}
