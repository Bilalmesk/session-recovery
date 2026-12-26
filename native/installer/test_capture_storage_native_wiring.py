"""Wiring and boundaries for the focused native storage proof, not Windows evidence."""
from pathlib import Path
import unittest

NATIVE = Path(__file__).resolve().parents[1]


def read(path):
    return (NATIVE / path).read_text(encoding="utf-8")


class NativeCaptureStorageWiring(unittest.TestCase):
    def test_scope_preserves_other_labs(self):
        flow = (NATIVE.parent / ".github/workflows/desktop-lab.yml").read_text()
        supervisor = read("installer/Invoke-DesktopLab.ps1")
        compiler = read("installer/Invoke-HostedDesktopTestCompile.ps1")
        pair = "github.head_ref == 'dot/verified-capture-storage-evidence' && github.event.pull_request.number == 67"
        self.assertIn(pair, flow.split("runs-on: windows-2025")[0])
        self.assertIn("github.event.pull_request.head.repo.full_name == github.repository", flow)
        self.assertIn("github.head_ref != 'dot/undo-receipt-binding' && github.head_ref != 'dot/verified-capture-storage-evidence'", flow)
        self.assertIn("$targets=@('StudioCaptureStorage')", flow)
        exact = "$env:GITHUB_HEAD_REF -ceq 'dot/verified-capture-storage-evidence' -and $env:GITHUB_REF -ceq 'refs/pull/67/merge'"
        self.assertIn(exact, supervisor)
        self.assertIn(exact, compiler)
        self.assertIn("if(($scenario -ceq 'StudioCaptureStorage') -ne $storage)", supervisor)

    def test_actual_archive_and_independent_metric(self):
        path = "SessionRecovery.Preview.Smoke/HostedFinishSmoke.Storage.cs"
        self.assertTrue((NATIVE / path).is_file())
        source = read(path)
        self.assertIn("CaptureStorageParity(app,root,Find,Click)", read("SessionRecovery.Preview.Smoke/HostedFinishSmoke.Review.cs"))
        for evidence in ("RequireDesktopLab();", "store.MoveHistoryItem(first.Id,first.SourceSha256,false)",
                         "new FileInfo(activePath).Length", "drive.AvailableFreeSpace",
                         "Math.Min(before,after)", "Math.Max(before,after)", "quantity.Step",
                         "Readable active captures:", "Free space on profile drive:",
                         "Logical file lengths; excludes archive, unreadable captures and other profile data.",
                         "Storage · 1 unreadable · 0 partial files", "Digest(archivePath)==firstHash",
                         "FileMode.CreateNew", "scoreElement.Current.BoundingRectangle",
                         "RangeValuePattern", "NoPublication()", "Digest(ownedPath)==exact"):
            self.assertIn(evidence, source)
        self.assertNotIn("File.Move(", source)
        self.assertNotIn('click("LocalRestoreOpen")', source)
        self.assertEqual(source.count("Process.Start("), 1)
        self.assertLess(source.index("store.MoveHistoryItem"), source.index("var second=Capture("))

    def test_worker_supervisor_preserve_exact_receipts(self):
        supervisor = read("installer/Invoke-DesktopLab.ps1")
        worker = read("installer/DesktopLabWorker.ps1")
        self.assertIn("-ceq 'StudioCaptureStorage') {", worker)
        scenario = worker.split("-ceq 'StudioCaptureStorage') {",1)[1].split("Stage 'complete'",1)[0]
        self.assertIn("$env:SR_LAB_CAPTURE_STORAGE='1'", scenario)
        self.assertIn("Check (Wait-DesktopLabRemoval $app)", scenario)
        self.assertIn("Check ((Digest $file) -eq $retained[$file])", scenario)
        self.assertIn("!$appExists -and !$exeExists -and !$registrationExists", scenario)
        self.assertIn("$storageFixtureEvents.Count -ne 1", supervisor)
        self.assertIn("if($storage) { $fixtureQuery", supervisor)
        self.assertIn("$fixtureTrace.ParentProcessID -ne $harnessPid", supervisor)
        for name in ("StorageFirstMetric", "StorageArchiveExcluded", "StorageFreeMeasured",
                     "StorageScore", "StorageDiagnostics", "StorageNoLaunch", "StorageRetained"):
            self.assertIn(f"W02 {name} 1", supervisor)


if __name__ == "__main__":
    unittest.main()
