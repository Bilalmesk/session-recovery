using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SessionRecovery.Core;

// Proves the desktop-to-checkpoint signal on Windows, and proves its rate.
//
// A window whose title churns a thousand times without changing what it says about unsaved
// work must not produce a thousand checkpoints - that would be a worse product than the
// timer it replaces. A real clean-to-dirty transition must produce exactly one, and the
// same transition must not repeat.
internal static class CheckpointSignalFixtureSmoke
{
    private const string Prefix = "Checkpoint Signal Fixture";
    private const string Profile = "Session Recovery Studio 5.3 Data";

    internal static void Host()
    {
        keepAlive = (window, message, w, l) => DefWindowProcW(window, message, w, l);
        nint instance = GetModuleHandleW(null);
        var windowClass = new WindowClass
        {
            size = (uint)Marshal.SizeOf<WindowClass>(), procedure = Marshal.GetFunctionPointerForDelegate(keepAlive), instance = instance,
            className = "SessionRecoveryCheckpointSignalFixture"
        };
        if (RegisterClassExW(ref windowClass) == 0) throw new InvalidOperationException("The fixture window class could not be registered.");
        nint window = CreateWindowExW(0, windowClass.className, Prefix + " - doc.txt", 0x00CF0000u,
            60, 60, 420, 240, 0, 0, instance, 0);
        if (window == 0) throw new InvalidOperationException("The fixture window could not be created.");
        ShowWindow(window, 5);
        while (GetMessageW(out Message message, 0, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
    }

    internal static void Verify()
    {
        string self = Environment.ProcessPath ?? throw new InvalidOperationException("This fixture needs its own executable path.");
        // An earlier step can leave a copy of this executable running with a window, which
        // would count as a capture target here. This runner is disposable; clear them.
        foreach (var leftover in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(self)))
        {
            if (leftover.Id == Environment.ProcessId) continue;
            try { leftover.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            leftover.Dispose();
        }

        string folder = Path.Combine(Path.GetTempPath(), "sr-checkpoint-signal");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(self)!, "*", SearchOption.TopDirectoryOnly))
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);

        // The runner is disposable: start from no captures so a count is a count.
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bilalmesk", Profile, "Local Captures");
        if (Directory.Exists(root))
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.Delete(file);
        Directory.CreateDirectory(root);
        var store = LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);

        var start = new ProcessStartInfo(Path.Combine(folder, Path.GetFileName(self))) { UseShellExecute = false };
        start.ArgumentList.Add("--checkpoint-signal-host");
        using var host = Process.Start(start) ?? throw new InvalidOperationException("The fixture host did not start.");
        nint window = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && window == 0)
        {
            if (host.HasExited) throw new InvalidOperationException("The fixture host exited before its window appeared.");
            window = Find(host.Id);
            Thread.Sleep(150);
        }
        if (window == 0) throw new InvalidOperationException("The fixture window did not appear.");

        var service = LocalCaptureService.OpenProfile(CaptureDataProfile.DesktopTest);
        var draft = service.DiscoverAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (draft.Items.Count == 0) throw new InvalidOperationException("This runner has no eligible capture targets.");
        using var cancel = new CancellationTokenSource();
        var coordinator = service.StartReviewedSchedule(draft, Enumerable.Range(0, draft.Items.Count).ToArray(), 60);
        // Count the signals as well as the captures: a rate test that only counts captures
        // cannot tell a hook that filtered correctly from a hook that never fired.
        int emitted = 0;
        using var watch = DocumentWatch.Attach((signal, window) => { Interlocked.Increment(ref emitted); coordinator.Observe(signal, window); });
        Console.WriteLine($"Hook installed: {watch.Installed}.");
        var driver = Task.Run(async () =>
        {
            try { while (await coordinator.WaitUntilDueAsync(cancel.Token)) await Task.Run(() => coordinator.WakeAsync(cancel.Token), cancel.Token); }
            catch (OperationCanceledException) { }
        });
        try
        {
            Thread.Sleep(4000);
            int before = Count(store);
            Console.WriteLine($"Baseline after the window appeared: {before} capture(s).");

            // The runner does not deliver real window events to this process - the fixture
            // proved that by changing the title and watching its own window procedure never
            // run - so the event is injected through the same callback the hook calls. That
            // proves everything below the OS, and nothing about the OS.
            for (int i = 0; i < 1000; i++)
            {
                _ = SetWindowTextW(window, $"{Prefix} - doc.txt ({i})");
                watch.Feed(0x800C /* EVENT_OBJECT_NAMECHANGE */, window);
            }
            Thread.Sleep(6000);
            int churned = Count(store);
            var status = coordinator.GetStatus();
            Console.WriteLine($"Signals: {emitted}. Callbacks: {watch.Callbacks}. Coordinator: mode {status.Mode}, last result {status.LastResult}, last reason {status.LastReason?.ToString() ?? "none"}.");
            if (watch.Callbacks < 1000)
                throw new InvalidOperationException($"The injected events did not reach the callback: {watch.Callbacks} of 1000.");
            if (emitted > 2)
                throw new InvalidOperationException($"A thousand meaningless title changes produced {emitted} signals.");
            if (churned > before + 1)
                throw new InvalidOperationException($"A thousand meaningless title changes produced {churned - before} checkpoint(s).");
            Console.WriteLine("PASS a thousand title changes that change nothing about unsaved work produce no checkpoints.");

            // The coordinator paces a title checkpoint two minutes after the previous
            // checkpoint of any kind, so wait that out: otherwise this would measure the
            // cooldown rather than the transition.
            Thread.Sleep(125000);

            // The transition the feature exists for.
            _ = SetWindowTextW(window, Prefix + " - doc.txt*");
            watch.Feed(0x800C, window);
            int dirty = WaitFor(store, churned, TimeSpan.FromSeconds(45));
            if (dirty != churned + 1)
                throw new InvalidOperationException($"A clean-to-dirty transition produced {dirty - churned} checkpoint(s).");
            Console.WriteLine("PASS a document going from clean to dirty produces exactly one checkpoint.");

            Thread.Sleep(8000);
            int settled = Count(store);
            if (settled != dirty)
                throw new InvalidOperationException($"The same transition repeated {settled - dirty} more time(s).");
            Console.WriteLine("PASS the same transition does not produce a second checkpoint.");
        }
        finally
        {
            cancel.Cancel();
            _ = driver.Wait(TimeSpan.FromSeconds(5));
            coordinator.Stop();
        }
    }

    private static int Count(LocalCaptureStore store) => store.List(CancellationToken.None).Count;

    private static int WaitFor(LocalCaptureStore store, int from, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < within)
        {
            if (Count(store) > from) return Count(store);
            Thread.Sleep(250);
        }
        return Count(store);
    }

    private static nint Find(int processId)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            if (GetWindowThreadProcessId(window, out uint owner) == 0 || owner != (uint)processId || !IsWindowVisible(window)) return true;
            var text = new System.Text.StringBuilder(512);
            if (GetWindowTextW(window, text, text.Capacity) > 0 && text.ToString().StartsWith(Prefix, StringComparison.Ordinal))
            { found = window; return false; }
            return true;
        }, 0);
        return found;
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, System.Text.StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint window, string text);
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
