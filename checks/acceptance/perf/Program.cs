using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Windows.Automation;

static void Require(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
}
try
{
    using var identity = WindowsIdentity.GetCurrent();
    var principal = new WindowsPrincipal(identity);
    using var self = Process.GetCurrentProcess();
    Require(OperatingSystem.IsWindows() && Environment.UserInteractive && self.SessionId > 0 &&
        Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP") == "1" &&
        System.Text.RegularExpressions.Regex.IsMatch(Environment.UserName, "^srLab[0-9a-f]{8}$") &&
        !principal.IsInRole(WindowsBuiltInRole.Administrator), "account");
    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Bilalmesk", "Session Recovery Studio 3 App");
    var exe = Path.Combine(directory, "SessionRecovery.DesktopTest.exe");
    Require(File.Exists(exe), "missing-exe");
    for (int sample = 1; sample <= 3; sample++)
    {
        Require(Process.GetProcessesByName("SessionRecovery.DesktopTest").Length == 0, "existing-app");
        var timer = Stopwatch.StartNew();
        using var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = directory })
            ?? throw new InvalidOperationException("start");
        Require(process.SessionId == self.SessionId &&
            string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase), "owner");
        bool ready = false;
        while (timer.Elapsed.TotalSeconds <= 20)
        {
            process.Refresh();
            Require(!process.HasExited, "exited");
            if (process.MainWindowHandle != 0 && process.Responding)
                try
                {
                    var root = AutomationElement.FromHandle(process.MainWindowHandle);
                    Require(root.Current.ProcessId == process.Id, "wrong-window");
                    AutomationElement? Find(string id) => root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                    ready = Find("LocalCaptureStart") is { Current.IsEnabled: true } &&
                            Find("LocalDesktopSupportReport") is { Current.IsOffscreen: false };
                    if (ready) break;
                }
                catch (ElementNotAvailableException) { }
            Thread.Sleep(100);
        }
        var startup = timer.ElapsedMilliseconds;
        Require(ready && startup <= 20000, "startup-budget");
        Thread.Sleep(2000);
        process.Refresh();
        Require(!process.HasExited, "exited-idle");
        var working = process.WorkingSet64 / 1048576.0;
        var cpuBefore = process.TotalProcessorTime.TotalMilliseconds;
        var idle = Stopwatch.StartNew();
        Thread.Sleep(2000);
        process.Refresh();
        Require(!process.HasExited && process.Responding, "not-responding");
        var cpu = Math.Max(0, (process.TotalProcessorTime.TotalMilliseconds-cpuBefore)*100/
            (idle.Elapsed.TotalMilliseconds*Environment.ProcessorCount));
        Console.WriteLine(FormattableString.Invariant($"PERF sample={sample} startup_ms={startup} working_mib={working:F1} idle_cpu_pct={cpu:F2}"));
        Require(working <= 750, "working-set-budget");
        Require(cpu <= 15, "idle-cpu-budget");
        Require(process.CloseMainWindow() && process.WaitForExit(20000) && process.ExitCode == 0, "graceful-exit");
    }
    Console.WriteLine("PERF PASS");
    return 0;
}
catch (Exception ex)
{
    // No captions, clipboard contents, paths or user data in logs.
    var safe = ex is InvalidOperationException && System.Text.RegularExpressions.Regex.IsMatch(ex.Message, "^[a-z0-9-]+$") ?
        ex.Message : ex.GetType().Name;
    Console.WriteLine("PERF FAIL " + safe);
    return 1;
}
