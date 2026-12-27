"""Scope and evidence wiring for the installed, synthetic startup-offer lab."""
from pathlib import Path
import unittest

NATIVE = Path(__file__).resolve().parents[1]
LAB = NATIVE / "installer"
SMOKE = NATIVE / "SessionRecovery.Preview.Smoke"
CONTRACTS = NATIVE / "SessionRecovery.Contracts"

class StartupOfferNativeWiring(unittest.TestCase):
    def test_exact_branch_scope_and_manual_interruption(self):
        workflow = (NATIVE.parent / ".github/workflows/desktop-lab.yml").read_text()
        compiler = (LAB / "Invoke-HostedDesktopTestCompile.ps1").read_text()
        supervisor = (LAB / "Invoke-DesktopLab.ps1").read_text()
        worker = (LAB / "DesktopLabWorker.ps1").read_text()
        exact = "$env:GITHUB_HEAD_REF -ceq 'dot/verified-prelogon-recovery-offer' -and $env:GITHUB_REF -ceq 'refs/pull/70/merge'"
        self.assertIn("(github.head_ref == 'dot/verified-prelogon-recovery-offer' && github.event.pull_request.number == 70)", workflow)
        for text in (compiler, supervisor):
            self.assertIn(exact, text)
        self.assertIn("$signin=Start-Process -FilePath $exe -ArgumentList '--sign-in' -PassThru", worker)
        self.assertIn("$retry=Start-Process -FilePath $exe -PassThru", worker)
        self.assertNotIn("$retry=Start-Process -FilePath $exe -ArgumentList '--sign-in'", worker)
        self.assertIn("StudioStartupOfferReviewEn", workflow)
        self.assertIn("StudioStartupOfferDamagedAr", workflow)

    def test_actual_own_token_admission_and_supported_seed(self):
        probe = (SMOKE / "StartupOfferLab.cs").read_text()
        seed = (CONTRACTS / "StartupOfferSeed.cs").read_text()
        contract_project = (CONTRACTS / "SessionRecovery.Contracts.csproj").read_text()
        for symbol in ("OpenProcessToken", "GetTokenInformation", "LsaGetLogonSessionData", "LsaFreeReturnBuffer",
                       "CurrentUserLogonTime.Read", "SameAs", "SecurityIdentifier", "process.SessionId",
                       "Environment.UserInteractive", "WindowsBuiltInRole.Administrator"):
            self.assertIn(symbol, probe)
        for prohibited in ("LsaEnumerateLogonSessions", "WTSQuerySessionInformation", "SetSystemTime", "Impersonate"):
            self.assertNotIn(prohibited, probe + seed)
        for required in ("OpenProfile(CaptureDataProfile.DesktopTest)", "CreateCheckpointWriteLease().TryAcquire()",
                         "store.Save", "store.ImportKit", "addRules:false", "logon.AddSeconds(-2)",
                         "logon.AddTicks(1)", "now.AddHours(-2)", "Imported", "LocalCaptureStatus.Unavailable"):
            self.assertIn(required, seed)
        self.assertIn('StartupOfferLab.cs', contract_project)
        self.assertIn('StartupOfferSeed.Run()', (CONTRACTS / "Program.cs").read_text())
        self.assertLess(seed.index("StartupOfferLab.OwnLogon(ref gate)"), seed.index("Directory.CreateDirectory"))
        self.assertIn("StartupLogonAdmission 0", seed)
        self.assertIn("var verified=CurrentUserLogonTime.Read(DateTimeOffset.UtcNow);", probe)
        for check in ("Check(verified.HasValue);","Check(verified==result.At);","Check(type is 2 or 10 or 11 or 12);","Check(session==process.SessionId);"):
            self.assertIn(check, probe)
        self.assertIn("own.User.Equals(new SecurityIdentifier(bytes,0))", probe)

    def test_live_prompt_binding_mutations_and_no_launch(self):
        smoke = (SMOKE / "HostedFinishSmoke.StartupOffer.cs").read_text()
        for required in ("RecoveryOffer", "Prompt(", "PrimaryButton", "CloseButton", "File.Replace",
                         "MoveHistoryItem", "SelectionItemPattern.Pattern", "LocalRestoreChoices",
                         "LocalRestoreConsentCheck", "ToggleState.Off", "LocalRestoreOpen",
                         "CloseMainWindow", "SameAs", "StartupOfferLab.NoRestore", "StartupOfferLab.Markers",
                         "StartupReviewed 1", "StartupRejected 1", "StartupOwnerClosed 1"):
            self.assertIn(required, smoke)
        self.assertNotIn("consent.Toggle(", smoke)
        self.assertNotIn("SendInput(", smoke)
        self.assertLess(smoke.index("Prompt("), smoke.index("File.Replace"))
        self.assertIn("No verified previous workspace is available. Choose a capture manually. [D04]", smoke)
        self.assertIn("StartupOfferLab.SameAs(seed.Logon,StartupOfferLab.Observe(app))", smoke)
        self.assertIn('Find(window!,"LocalRestoreOpen",false) is {Current.IsEnabled:false}', smoke)
        self.assertIn("ended.Studio==(acknowledged?0:seed.Prior)", smoke)
        self.assertIn("ended.Reviewed==beforeClose.Reviewed", smoke)
        self.assertIn("store.MoveHistoryItem(exact.Id,exact.Digest,false)", smoke)

    def test_bounded_retention_and_independently_observed_starts(self):
        worker = (LAB / "DesktopLabWorker.ps1").read_text()
        supervisor = (LAB / "Invoke-DesktopLab.ps1").read_text()
        for required in ("--desktop-startup-seed", "--desktop-startup-offer", "StartupRetained 1",
                         "Wait-DesktopLabRemoval $app", "startup offer unchanged setup",
                         "startup offer capture retained", "startup offer preference retained"):
            self.assertIn(required, worker)
        for required in ("StartupIndependentStartsMatched 1", "$studioStarts.Count -ne 1",
                         "$startupFixtures.Count -ne 0", "$startupProtection.Count -ne 0",
                         "$studioTrace.ParentProcessID -ne $worker.Id", "StartupRetained 1"):
            self.assertIn(required, supervisor)
        self.assertIn("never an actual OS sign-in", (NATIVE.parent / ".github/workflows/desktop-lab.yml").read_text())
        self.assertIn("if($startupOffer){300000}else{840000}", supervisor)
        self.assertIn("($actual -join '|') -cne ($required -join '|')", supervisor)
        self.assertIn("startup offer marker retained through uninstall", worker)
        self.assertIn("StartupLogonAdmission 0", worker)

if __name__ == "__main__":
    unittest.main()
