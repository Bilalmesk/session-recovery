"""Guard the isolated PR-49 proof without modifying the existing lab suites."""
import pathlib
import unittest

NATIVE = pathlib.Path(__file__).resolve().parents[1]
INSTALLER = NATIVE / "installer"


class ProtectionLifecycleWiring(unittest.TestCase):
    def test_pr_number_and_same_repository_guard_every_hosted_entry(self):
        workflow = (NATIVE.parent / ".github/workflows/desktop-lab.yml").read_text(encoding="utf-8")
        self.assertIn("github.event.pull_request.head.repo.full_name == github.repository", workflow)
        self.assertIn("(github.head_ref == 'dot/background-tray-pause' && github.event.pull_request.number == 49)", workflow)
        self.assertIn("$parents -cne \"$env:EXPECTED_BASE $env:EXPECTED_HEAD\"", workflow)
        self.assertIn("$tree -cne (git rev-parse \"$env:EXPECTED_HEAD^{tree}\")", workflow)
        for name in ("Invoke-DesktopLab.ps1", "Invoke-HostedDesktopTestCompile.ps1"):
            text = (INSTALLER / name).read_text(encoding="utf-8")
            self.assertIn("($env:GITHUB_HEAD_REF -ceq 'dot/background-tray-pause' -and $env:GITHUB_REF -ceq 'refs/pull/49/merge')", text)
            self.assertIn("$env:RUNNER_ENVIRONMENT -cne 'github-hosted'", text)
        self.assertIn("$targets=@('ProtectionLifecycle')", workflow)
        self.assertIn("$targets=@('Chromium','StudioLayout','StudioThumbnails')", workflow)
        self.assertIn("$targets=@('PublisherApps','Chrome','Brave','Chromium')", workflow)

    def test_distinct_native_evidence_and_retention_are_required(self):
        worker = (INSTALLER / "DesktopLabWorker.ps1").read_text(encoding="utf-8")
        supervisor = (INSTALLER / "Invoke-DesktopLab.ps1").read_text(encoding="utf-8")
        source = (NATIVE / "SessionRecovery.Contracts/BackgroundProtectionInstalledLab.cs").read_text(encoding="utf-8")
        self.assertIn("(($scenario -ceq 'ProtectionLifecycle') -ne $protectionLane)", supervisor)
        self.assertIn("$files['SessionRecovery.Protection.exe']", worker)
        self.assertIn("$scope.revision -ceq $inventoryRecord.revision", worker)
        self.assertIn("'protection-scope.json'", supervisor)
        self.assertIn('Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/pull/49/merge"', source)
        self.assertIn("$done -and $contract.ExitCode -eq 0", worker)
        self.assertIn("$started.Count -ne 0 -or $fixtures.Count -ne 0 -or $protection.Count -ne 4", supervisor)
        self.assertIn("ParentProcessID -ne $probeId", supervisor)
        self.assertIn("(Digest $file) -eq $hashes[$file]", worker)
        for evidence in ("TrayMenuPauseSaved", "TrayMenuResumeAfterRestart", "RunningOptOutCleared", "OptOutArmed", "OptOutCleared", "ForcedArmed", "ForcedMarkerRetained", "NoDesktopCapture"):
            self.assertIn(f"W03 {evidence} 1", source)
            self.assertIn(f"W03 {evidence} 1", supervisor)
        self.assertIn("background uninstall and preference retention verified", supervisor)
        self.assertIn("worker.ExitCode == 0 && Marker() == 0", source)
        self.assertIn("worker.WaitForExit(10000) && Marker() == before", source)

    def test_native_menu_diagnostics_are_bounded_and_distinguish_readiness(self):
        worker = (INSTALLER / "DesktopLabWorker.ps1").read_text(encoding="utf-8")
        source = (NATIVE / "SessionRecovery.Contracts/OwnedProtectionTrayMenu.cs").read_text(encoding="utf-8")
        lab = (NATIVE / "SessionRecovery.Contracts/BackgroundProtectionInstalledLab.cs").read_text(encoding="utf-8")
        for phase in ("MenuWindow", "MenuIconRect", "MenuFallbackVisible", "MenuCallback", "MenuPopup", "MenuAccessible", "MenuShape", "MenuInvoked"):
            self.assertIn(f'"{phase}"', source)
            self.assertIn(f"'{phase}'", worker)
        for phase in ("MenuArmed", "MenuInitialState", "MenuPersisted"):
            self.assertIn(f'"{phase}"', lab)
            self.assertIn(f"'{phase}'", worker)
        self.assertIn("Shell_NotifyIconGetRect", source)
        self.assertLess(source.index("ObserveNotificationIcon(owner"), source.index("PostMessageW(owner"))
        self.assertIn("if ($line -cin $allowedProtectionEvidence)", worker)
        self.assertNotIn("Get-Content -LiteralPath $errors", worker)

    def test_native_environment_preflight_is_read_only_and_never_substitutes_a_pass(self):
        worker = (INSTALLER / "DesktopLabWorker.ps1").read_text(encoding="utf-8")
        source = (NATIVE / "SessionRecovery.Contracts/OwnedProtectionTrayMenu.cs").read_text(encoding="utf-8")
        lab = (NATIVE / "SessionRecovery.Contracts/BackgroundProtectionInstalledLab.cs").read_text(encoding="utf-8")
        for phase in ("NativeIconExtracted", "ShellPresent", "ShellSameSession", "ShellTokenReadable", "ShellSameUser", "TaskbarSameShell", "MenuEnvironmentUnavailable"):
            self.assertIn(f'"{phase}"', source)
            self.assertIn(f"'{phase}'", worker)
        self.assertIn("ExtractIconW(0, image, 0)", source)
        self.assertIn("DestroyIcon(icon)", source)
        self.assertIn("GetShellWindow()", source)
        self.assertIn("ProcessIdToSessionId", source)
        self.assertIn("OpenProcessToken(process, 8", source)
        self.assertIn("currentSid.Equals(shellSid)", source)
        self.assertNotIn("CreateProcess", source)
        self.assertNotIn("Process.Start", source)
        self.assertLess(lab.index("Exercise(interrupted: true);"), lab.index("OwnedProtectionTrayMenu.RequireEnvironment(exe);"))
        self.assertLess(lab.index("OwnedProtectionTrayMenu.RequireEnvironment(exe);"), lab.index("SelectInWorker(resume: false);"))
        self.assertIn('throw new IOException("Owned notification-area environment unavailable.")', source)

    def test_authorization_refresh_precedes_every_capture_suppression(self):
        host = (NATIVE / "SessionRecovery.Preview/ProtectionHost.cs").read_text(encoding="utf-8")
        loop = host.split("await Task.Delay(1500,cancel.Token);", 1)[1]
        review = loop.index("policyMonitor.AllowsCapture(")
        self.assertNotIn("continue;", loop[:review])
        self.assertLess(review, loop.index("if(!allowed) continue;"))
        self.assertLess(review, loop.index("now<next"))
        self.assertIn("p.PauseIdle && DesktopTray.Idle", host)
        self.assertIn("p.PauseFullscreen && DesktopTray.Fullscreen()", host)

    def test_both_background_sources_use_leased_authorization(self):
        host = (NATIVE / "SessionRecovery.Preview/ProtectionHost.cs").read_text(encoding="utf-8")
        core = (NATIVE / "SessionRecovery.Core/DesktopProtection.cs").read_text(encoding="utf-8")
        self.assertIn("ProtectWorkspaceAsync(false,CancellationToken.None,true,background:true)", host)
        self.assertIn("ProtectWorkspaceAsync(false,cancel.Token,background:true)", host)
        start = core.index("BeginProtection(\n")
        acquire = core.index("writers.TryAcquire(token)", start)
        read = core.index("settings.Read()", acquire)
        guard = core.index("!policy.ProtectAfterExit", read)
        self.assertLess(acquire, read)
        self.assertLess(read, guard)
        self.assertIn("using var held = permission.Lease;", core)


if __name__ == "__main__":
    unittest.main()
