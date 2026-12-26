"""Scope and evidence contracts for the isolated PR66 native proof, not a Windows pass."""
from pathlib import Path
import unittest

NATIVE = Path(__file__).resolve().parents[1]
def read(name):
    return (NATIVE / name).read_text(encoding="utf-8")

class UndoReceiptWiring(unittest.TestCase):
    def test_exact_scope_without_external_fixtures(self):
        flow = (NATIVE.parent / ".github/workflows/desktop-lab.yml").read_text()
        supervisor = read("installer/Invoke-DesktopLab.ps1")
        compiler = read("installer/Invoke-HostedDesktopTestCompile.ps1")
        pair = "github.head_ref == 'dot/undo-receipt-binding' && github.event.pull_request.number == 66"
        self.assertIn(pair, flow.split("runs-on: windows-2025")[0])
        self.assertIn("github.event.pull_request.head.repo.full_name == github.repository", flow)
        self.assertIn("github.head_ref != 'dot/no-launch-drill-policy' && github.head_ref != 'dot/undo-receipt-binding'", flow)
        self.assertIn("$targets=@('StudioUndoReceipt')", flow)
        exact = "$env:GITHUB_HEAD_REF -ceq 'dot/undo-receipt-binding' -and $env:GITHUB_REF -ceq 'refs/pull/66/merge'"
        self.assertIn(exact, supervisor)
        self.assertIn(exact, compiler)
        self.assertIn("if(($scenario -ceq 'StudioUndoReceipt') -ne $undo)", supervisor)

    def test_real_ui_and_ordering_evidence(self):
        self.assertTrue((NATIVE / "SessionRecovery.Preview.Smoke/HostedFinishSmoke.UndoReceipt.cs").is_file())
        proof = read("SessionRecovery.Preview.Smoke/HostedFinishSmoke.UndoReceipt.cs")
        self.assertIn("UndoReceiptBinding(app,root,Find,Click)", read("SessionRecovery.Preview.Smoke/HostedFinishSmoke.Review.cs"))
        self.assertIn("RequireDesktopLab();", proof)
        self.assertIn("SRDesktopFixture.exe, 15", proof)
        self.assertIn("Wait 15 s", proof)
        self.assertIn("settings.Write(current.Edit", proof)
        self.assertIn("store.CreateCheckpointWriteLease().TryAcquire()", proof)
        self.assertLess(proof.index('click("LocalRestoreOpen")'), proof.index("settings.Write(current.Edit"))
        pointer_write = proof.index("settings.Write(current.Edit")
        self.assertLess(pointer_write, proof.index("W02 UndoPointerReplaced 1"))
        self.assertLess(proof.index("NoDispatch();", proof.index("var current=settings.Read();")), pointer_write)
        self.assertLess(pointer_write, proof.index("NoDispatch();", pointer_write))
        self.assertIn("changed.Revision==3 && changed.UndoKey==replacementKey", proof)
        self.assertIn("race.ElapsedMilliseconds<10000", proof)
        self.assertIn("DesktopPreferences.Key(checkpoint.Id,checkpoint.SourceSha256)==checkpointKey", proof)
        self.assertIn("outcome.Undo==checkpointKey", proof)
        self.assertIn("Review this undo checkpoint", proof)
        self.assertIn('OneChoice("LocalRestoreChoices") && HasPath("LocalRestoreChoices",safetyPath)', proof)
        self.assertIn('!HasPath("LocalRestoreChoices",sourcePath)', proof)
        self.assertIn("finalEvidence.SetEquals(evidence.Keys)", proof)
        self.assertIn("Current.ToggleState==ToggleState.Off", proof)
        self.assertEqual(proof.count('click("LocalRestoreOpen")'), 1)
        self.assertIn("NoDispatch();", proof)
        self.assertIn("Digest(path)==exact", proof)

    def test_worker_and_supervisor_require_complete_retained_proof(self):
        supervisor = read("installer/Invoke-DesktopLab.ps1")
        worker = read("installer/DesktopLabWorker.ps1")
        self.assertIn("-ceq 'StudioUndoReceipt') {", worker)
        scenario = worker.split("-ceq 'StudioUndoReceipt') {", 1)[1].split("Stage 'complete'", 1)[0]
        self.assertIn("$env:SR_LAB_UNDO_RECEIPT='1'", scenario)
        self.assertIn("Check (Wait-DesktopLabRemoval $app)", scenario)
        self.assertIn("Check ((Digest $file) -eq $retained[$file])", scenario)
        self.assertIn("!$appExists -and !$exeExists -and !$registrationExists", scenario)
        for mark in ["UndoDelay", "UndoPointerReplaced", "UndoReceiptExact", "UndoReviewConsent", "UndoNoExtra", "UndoRetained"]:
            self.assertIn(f"W02 {mark} 1", supervisor)
        self.assertIn("$undoFixtureEvents.Count -ne 3", supervisor)
        self.assertIn("$actual.ParentProcessID -ne $expected.Parent", supervisor)
        self.assertIn("$actual.ProcessName -cne $expected.Name", supervisor)

if __name__ == "__main__":
    unittest.main()
