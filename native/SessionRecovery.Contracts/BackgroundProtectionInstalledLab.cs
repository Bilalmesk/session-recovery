using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using SessionRecovery.Core;

// Opt in only on the disposable standard-user Windows lab after a fresh silent
// installation (no Studio launch). Provide the installed worker SHA256 from the
// verified installer inventory via SR_BACKGROUND_OPTOUT_LAB_SHA256. Never run on
// an existing user's profile. Leave the disposable profile to the lab's teardown.
internal static class BackgroundProtectionInstalledLab
{
    private const string MarkerPath = @"Software\Bilalmesk\Session Recovery Studio 5.3\Recovery";

    internal static void RunIfRequested(Action<bool, string> check)
    {
        string? digest = Environment.GetEnvironmentVariable("SR_BACKGROUND_OPTOUT_LAB_SHA256");
        if (digest is null) return;
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
            Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP") != "1" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Bilalmesk/session-recovery" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") != "pull_request" ||
            Environment.GetEnvironmentVariable("GITHUB_JOB") != "desktop-lab" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/pull/49/merge" ||
            Environment.GetEnvironmentVariable("GITHUB_HEAD_REF") != "dot/background-tray-pause" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF") != "Bilalmesk/session-recovery/.github/workflows/desktop-lab.yml@refs/pull/49/merge")
            throw new InvalidOperationException("Background lifecycle lab requires a disposable hosted Windows user.");
        Run(digest, check);
    }

    [SupportedOSPlatform("windows")]
    private static void Run(string digest, Action<bool, string> check)
    {
        using var self = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var user = Environment.UserName;
        var userRoot = Path.GetDirectoryName(Path.GetDirectoryName(local));
        check(self.SessionId != 0 && user.Length == 13 && user.StartsWith("srLab", StringComparison.Ordinal) &&
            user[5..].All(char.IsAsciiHexDigit) && !principal.IsInRole(WindowsBuiltInRole.Administrator) &&
            identity.Name.EndsWith("\\" + user, StringComparison.OrdinalIgnoreCase) &&
            userRoot is not null && Path.GetFileName(userRoot).StartsWith(user, StringComparison.OrdinalIgnoreCase),
            "Background lifecycle lab standard-user identity");
        using (var profile = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + identity.User!.Value))
            check(profile?.GetValue("ProfileImagePath") is string registered &&
                string.Equals(Path.GetFullPath(registered), userRoot, StringComparison.OrdinalIgnoreCase),
                "Background lifecycle lab loaded the registered disposable profile");
        string home = Path.Combine(local, "Bilalmesk", "Session Recovery Studio 5.3");
        string data = home + " Data";
        string exe = Path.Combine(home, "SessionRecovery.Protection.exe");
        LocalCapturePath.CheckOrdinaryPath(exe, false);
        LocalCapturePath.CheckOrdinaryPath(data, true);
        using (var prior = Registry.CurrentUser.OpenSubKey(MarkerPath))
            check(!Directory.Exists(data) && prior is null, "Background lifecycle lab must start without data or markers");
        foreach (string image in new[] { "SessionRecovery.DesktopTest", "SessionRecovery.Protection" })
        {
            foreach (var process in Process.GetProcessesByName(image))
                using (process) check(process.SessionId != self.SessionId, "Background lifecycle lab owns a fresh session");
        }
        using var ownedImage = File.OpenRead(exe); // Prevent replacement for the entire test.
        check(digest.Length == 64 && Convert.ToHexString(SHA256.HashData(ownedImage)).Equals(digest, StringComparison.OrdinalIgnoreCase),
            "Background lifecycle worker matches verified installer inventory");

        void SetOptIn(bool enabled, bool? paused = true)
        {
            using var held = LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest).CreateCheckpointWriteLease().TryAcquire()
                ?? throw new IOException("Background lifecycle preferences are busy.");
            var writer = DesktopPreferenceStore.ForCurrentUser();
            var current = writer.Read();
            writer.Write(current.Edit(current.Theme, null, null) with { Protection = current.Protection with {
                Enabled = true, ProtectAfterExit = enabled, PauseUntil = paused is null ? current.Protection.PauseUntil :
                    paused.Value ? DateTimeOffset.MaxValue : null, Minutes = 240, Changes = false,
                HibernateGuard = false, CrashPrompt = true } });
        }
        long Marker()
        {
            using var state = Registry.CurrentUser.OpenSubKey(MarkerPath);
            return state?.GetValue("Protection") is long timestamp ? timestamp : -1;
        }
        void Exercise(bool interrupted)
        {
            SetOptIn(true);
            using var worker = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = home })
                ?? throw new InvalidOperationException("Background worker did not start.");
            bool OwnsWorker() => !worker.HasExited && worker.SessionId == self.SessionId &&
                string.Equals(worker.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase);
            try
            {
                var wait = Stopwatch.StartNew();
                while (wait.Elapsed < TimeSpan.FromSeconds(25) && Marker() <= 0 && !worker.HasExited)
                    Thread.Sleep(100);
                long before = Marker();
                check(OwnsWorker() && before > 0, "Paused background worker has armed the recovery marker");
                Console.WriteLine(interrupted ? "W03 ForcedArmed 1" : "W03 OptOutArmed 1");
                if (interrupted)
                {
                    worker.Kill(); // Only our own disposable, verified process; no Stop event signal.
                    check(worker.WaitForExit(10000) && Marker() == before,
                        "Interrupted worker preserves its recovery evidence");
                    Console.WriteLine("W03 ForcedMarkerRetained 1");
                }
                else
                {
                    SetOptIn(false); // Different preference handle; never signal Stop or open Studio.
                    check(worker.WaitForExit(65000) && worker.ExitCode == 0 && Marker() == 0,
                        "Preference-driven worker exit clears its recovery marker before Studio is opened");
                    Console.WriteLine("W03 OptOutCleared 1");
                }
            }
            finally
            {
                if (OwnsWorker()) { worker.Kill(); worker.WaitForExit(10000); }
            }
            check(!Directory.EnumerateFiles(Path.Combine(data, "Local Captures"), "capture-*.srse").Any(),
                "The paused lifecycle lab did not capture any desktop content");
        }
        static bool Wait(Func<bool> ready, TimeSpan timeout)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < timeout)
            {
                if (ready()) return true;
                Thread.Sleep(100);
            }
            return false;
        }
        void SelectInWorker(bool resume)
        {
            // The second launch inherits the actual pause written by the first menu.
            if (!resume) SetOptIn(true, paused: false);
            long previous = Marker();
            using var worker = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = home })
                ?? throw new IOException("Background worker did not start.");
            bool Owned() => !worker.HasExited && worker.SessionId == self.SessionId &&
                string.Equals(worker.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase);
            try
            {
                check(OwnedProtectionTrayMenu.Evidence("MenuArmed",
                    Wait(() => worker.HasExited || Marker() is var next && next > 0 && next != previous, TimeSpan.FromSeconds(25)) && Owned()),
                    "Installed menu worker armed in the disposable session");
                bool Paused() => DesktopPreferenceStore.ForCurrentUser().Read().Protection.Paused(DateTimeOffset.UtcNow);
                check(OwnedProtectionTrayMenu.Evidence("MenuInitialState", Paused() == resume), "Restarted worker inherits the actual saved menu action");
                OwnedProtectionTrayMenu.Select(worker, exe, resume);
                check(OwnedProtectionTrayMenu.Evidence("MenuPersisted",
                    Wait(() => worker.HasExited || Paused() != resume, TimeSpan.FromSeconds(8)) && Owned() && Paused() != resume),
                    "Exact installed tray action changed the protected on-disk preference");
                if (!resume)
                {
                    Console.WriteLine("W03 TrayMenuPauseSaved 1");
                    var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
                    using var stop = EventWaitHandle.OpenExisting(@"Local\SessionRecovery.Studio53.StopProtection", scope);
                    check(stop.Set(), "Gracefully retire the first owned menu worker");
                }
                else
                {
                    Console.WriteLine("W03 TrayMenuResumeAfterRestart 1");
                    // No capture is due for four hours. With the old paused-only
                    // poll, this unpaused worker would never see opt-out in time.
                    SetOptIn(false, paused: null);
                }
                check(worker.WaitForExit(65000) && worker.ExitCode == 0 && Marker() == 0,
                    "Background menu worker retired and cleared its marker");
                if (resume) Console.WriteLine("W03 RunningOptOutCleared 1");
            }
            finally { if (Owned()) { worker.Kill(); worker.WaitForExit(10000); } }
        }
        Exercise(interrupted: false);
        Exercise(interrupted: true);
        // These original even-without-a-shell proofs remain valid, but never
        // present a missing same-user shell or failed icon as a tray pass.
        OwnedProtectionTrayMenu.RequireEnvironment(exe);
        SelectInWorker(resume: false);
        SelectInWorker(resume: true);
        check(!Directory.EnumerateFiles(Path.Combine(data, "Local Captures"), "capture-*.srse").Any(),
            "No desktop capture during the installed menu tests");
        Console.WriteLine("W03 NoDesktopCapture 1");
    }
}
