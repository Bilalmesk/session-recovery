"""Source contracts for the private desktop-test flavor; no Windows build is implied."""
from pathlib import Path
import unittest
import xml.etree.ElementTree as xml


NATIVE = Path(__file__).resolve().parents[1]
APP = NATIVE / "SessionRecovery.Preview"
CORE = NATIVE / "SessionRecovery.Core"


def text(directory, name):
    return (directory / name).read_text(encoding="utf-8")


class DesktopTestWiring(unittest.TestCase):
    def test_flavor_uses_distinct_executable_and_manifest(self):
        flavor = xml.parse(APP / "SessionRecovery.Preview.csproj").getroot().find(
            "./PropertyGroup[@Condition=\"'$(SessionRecoveryDesktopTest)' == 'true'\"]"
        )
        self.assertIsNotNone(flavor)
        self.assertEqual(flavor.findtext("AssemblyName"), "SessionRecovery.DesktopTest")
        manifest = xml.parse(APP / flavor.findtext("ApplicationManifest")).getroot()
        identity = manifest.find("{urn:schemas-microsoft-com:asm.v1}assemblyIdentity")
        self.assertEqual(identity.attrib["name"], "SessionRecovery.DesktopTest")
        self.assertIn("asInvoker", text(APP, flavor.findtext("ApplicationManifest")))
        self.assertIn('PreviewExe "SessionRecovery.Preview.exe"', text(NATIVE / "installer", "Setup.iss"))

    def test_test_flavor_does_not_load_samples_or_open_external_snapshots(self):
        presentation = xml.parse(NATIVE / "SessionRecovery.Presentation" /
                                 "SessionRecovery.Presentation.csproj").getroot()
        samples = presentation.find("./ItemGroup/None[@Update='Samples/session-*.json']")
        self.assertIn("'$(SessionRecoveryDesktopTest)' != 'true'", samples.attrib["Condition"])
        shell = text(APP, "TimelineWindow.xaml.cs")
        self.assertRegex(shell, r"if \(DesktopTestBuild.Active\)\s+await OpenCaptureAsync\(\);\s+else\s+await LoadAsync\(\);")
        self.assertIn("if (DesktopTestBuild.Active) return;", shell)
        self.assertIn("!DesktopTestBuild.Active &&", text(APP, "TimelineWindow.SelectedFile.cs"))
        self.assertIn("DesktopTestEntry.AcceptsArguments", text(APP, "App.xaml.cs"))

    def test_manual_capture_history_review_and_receipts_follow_one_profile(self):
        entry = text(APP, "TimelineWindow.Capture.cs")
        page = text(APP, "StudioCapture.xaml.cs")
        restore = text(APP, "StudioCaptureRestore.xaml.cs")
        self.assertIn("new StudioCapture(_culture, DesktopTestBuild.Profile)", entry)
        self.assertIn("LocalCaptureService.OpenProfile(profile)", page)
        self.assertIn("LocalCaptureService.OpenForReview(profile)", page)
        self.assertIn("await view.EnterAsync(_culture,_profile,id,digest,token)", text(APP, "StudioCapture.Pages.cs"))
        self.assertIn("new(LocalCaptureStore.OpenProfile(profile),WindowsLocalCapture.ScanForReview", text(CORE, "WindowsLocalCapture.cs"))
        self.assertIn("LocalCaptureStore.OpenProfile(profile).List", page)
        self.assertIn("RestoreSurface.EnterAsync(_culture, _profile", page)
        self.assertIn("LocalCaptureStore.OpenProfile(profile).Read", restore)
        self.assertIn("ApprovedRestore.OpenProfile(profile).Review", restore)
        approved = text(CORE, "ApprovedRestore.cs")
        self.assertIn("LocalCaptureStore.OpenProtected(paths.Captures, profile)", approved)
        self.assertIn("new RestoreRequestJournal(paths.RestoreRequests)", approved)


    def test_mixed_drill_uses_narrow_hosted_scope_and_independent_evidence(self):
        supervisor = text(NATIVE / "installer", "Invoke-DesktopLab.ps1")
        worker = text(NATIVE / "installer", "DesktopLabWorker.ps1")
        workflow = text(NATIVE.parent / ".github" / "workflows", "desktop-lab.yml")
        harness = NATIVE / "SessionRecovery.Preview.Smoke"
        self.assertIn("github.head_ref == 'dot/no-launch-drill-policy' && github.event.pull_request.number == 59", workflow)
        self.assertIn("$env:GITHUB_REF -ceq 'refs/pull/59/merge'", supervisor)
        self.assertIn("if(($scenario -ceq 'StudioDrill') -ne $drill)", supervisor)
        fixture = text(harness, "HostedFinishSmoke.Drill.cs")
        self.assertIn("$targets=@('StudioDrill')", workflow)
        self.assertIn("$fixtureStarts.Count -ne 3", supervisor)
        self.assertIn("$startedFixture.ParentProcessID -ne $harnessPids[0]", supervisor)
        self.assertIn("if($fixturePids.Count -ne 0 -or $names.Count -ne 0)", supervisor)
        self.assertIn("MixedDrillParity(app,Find,Click)", text(harness, "HostedFinishSmoke.Review.cs"))
        self.assertIn("$env:SR_LAB_DRILL='1'", worker)
        self.assertIn("RequireDesktopLab();", fixture)
        self.assertIn("fixture.SessionId==app.SessionId", fixture)
        self.assertIn("Digest(path)==exact", fixture)
        self.assertIn("capture.Targets.Select(t=>t.Path).ToHashSet", fixture)
        self.assertIn("Local checks passed: 1/3.", fixture)
        self.assertIn("Blocked by restore path rules: 1. Not verified locally: 1.", fixture)
        self.assertIn("Newest readable capture · local checks passed 1/3", fixture)
        self.assertIn("Current.ToggleState==ToggleState.Off", fixture)
        self.assertNotIn('click("LocalRestoreOpen")', fixture)
        self.assertIn("Digest(record)==before", fixture)
        for mark in ["DrillCounts", "DrillDiagnostics", "DrillUntouched", "DrillConsent"]:
            self.assertIn(f"W02 {mark} 1", fixture)
            self.assertIn(f"W02 {mark} 1", supervisor)

    def test_drill_cleanup_diagnostics_keep_all_failure_gates(self):
        worker = text(NATIVE / "installer", "DesktopLabWorker.ps1")
        supervisor = text(NATIVE / "installer", "Invoke-DesktopLab.ps1")
        drill_worker = worker.split("-ceq 'StudioDrill') {", 1)[1].split("-ceq 'StudioLayout') {", 1)[0]
        cleanup = "Check ($captureExists -and $captureHashReadable -and $captureHashMatches -and !$appExists -and !$exeExists -and !$registrationExists)"
        for marker, variable in (("DrillCaptureExists", "captureExists"),
                                 ("DrillCaptureHashReadable", "captureHashReadable"),
                                 ("DrillCaptureHashMatches", "captureHashMatches"),
                                 ("DrillAppExists", "appExists"),
                                 ("DrillExeExists", "exeExists"),
                                 ("DrillRegistrationExists", "registrationExists")):
            self.assertLess(drill_worker.index(f'Stage "W02 {marker} $([int]${variable})"'), drill_worker.index(cleanup))
        self.assertLess(drill_worker.index(cleanup), drill_worker.index("Stage 'complete'"))
        wait = "$removedByDeadline=Wait-DesktopLabRemoval $app"
        deadline = "Check $removedByDeadline 'drill application removal deadline'"
        self.assertIn("Check (Wait-DesktopLabRemoval $app) 'removal deadline'", worker)
        self.assertLess(drill_worker.index("'drill uninstall'"), drill_worker.index(wait))
        self.assertLess(drill_worker.index(wait), drill_worker.index('Stage "W02 DrillAppExists'))
        self.assertLess(drill_worker.index('Stage "W02 DrillRegistrationExists'), drill_worker.index(deadline))
        self.assertLess(drill_worker.index(deadline), drill_worker.index(cleanup))
        self.assertIn("if ((& $ElapsedMilliseconds) -gt 30000) { return $false }", worker)
        self.assertIn("return ((& $ElapsedMilliseconds) -le 30000)", worker)
        self.assertIn("$remaining=30000-(& $ElapsedMilliseconds)", worker)
        self.assertIn("if ($remaining -le 0) { return $false }", worker)
        self.assertIn("$null=& $Pause ([Math]::Min(250,$remaining))", worker)
        self.assertIn("$lifecycleComplete=$exited -and $worker.ExitCode -eq 0 -and $stages[-1] -eq 'complete'", supervisor)
        self.assertIn("if(!$exited -or (!$drill -and !$lifecycleComplete)) { throw 'Incomplete lifecycle.' }", supervisor)
        drill = supervisor.split("if($scenario -ceq 'StudioDrill') {", 1)[1].split("if($scenario -cin @('StudioLayout','StudioThumbnails'))", 1)[0]
        match = drill.index("W02 DrillIndependentStartsMatched 1")
        self.assertLess(drill.index("if($fixturePids.Count -ne 0 -or $names.Count -ne 0)"), match)
        self.assertLess(match, drill.index("if(!$lifecycleComplete){throw 'Incomplete lifecycle.'}"))
        self.assertLess(drill.index("if(!$lifecycleComplete){throw 'Incomplete lifecycle.'}"),
                        drill.index("Verified installed mixed drill"))

    def test_isolated_parity_scenarios_require_independent_launches_and_evidence(self):
        supervisor = text(NATIVE / "installer", "Invoke-DesktopLab.ps1")
        self.assertIn("if($scenario -cin @('StudioLayout','StudioThumbnails'))", supervisor)
        self.assertIn("$started.Count -ne 1 -or $expectedIds.Count -ne 1", supervisor)
        self.assertIn("$trace.ParentProcessID -ne $worker.Id", supervisor)
        self.assertIn("$fixtureStarts.Count -ne $fixtureExpected", supervisor)
        self.assertIn("$stages -cnotcontains $stage", supervisor)
        self.assertIn("W02 LayoutFittedMaximized 1", supervisor)
        self.assertIn("W02 LayoutNormalVerified 1", supervisor)
        workflow = text(NATIVE.parent / ".github" / "workflows", "desktop-lab.yml")
        self.assertIn("$targets=@('Chromium','StudioLayout','StudioThumbnails')", workflow)
        self.assertEqual(workflow.count(". ./native/installer/Invoke-HostedDesktopTestCompile.ps1"), 1)
        self.assertIn("-Installer $setup -Digest $receipt.SetupSha256", workflow)
        for proof in ["ThumbnailOff", "ThumbnailExcluded", "ThumbnailManualColors",
                      "ThumbnailPeriodic", "ThumbnailToggleRetention",
                      "ThumbnailReportPrivacy", "ThumbnailBrowser"]:
            self.assertIn(f"W02 {proof} 1", supervisor)
        # The full existing lifecycle still independently requires its three launches.
        self.assertIn("$started.Count -ne 3 -or $expectedIds.Count -ne 3", supervisor)


if __name__ == "__main__":
    unittest.main()
