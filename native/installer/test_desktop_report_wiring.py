from pathlib import Path
import unittest


NATIVE = Path(__file__).absolute().parent.parent
CAPTURE = NATIVE / "SessionRecovery.Preview"


class DesktopTestReportWiring(unittest.TestCase):
    def test_capture_diagnostics_has_one_private_desktop_entry(self):
        paths = list(CAPTURE.glob("*.cs"))
        handlers = [p for p in paths if "Clipboard.SetContent" in p.read_text(encoding="utf-8-sig")]
        self.assertEqual([p.name for p in handlers], ["StudioCapture.DesktopTestReport.cs"])
        gui = handlers[0].read_text()
        self.assertTrue(gui.startswith("#if SESSION_RECOVERY_DESKTOP_TEST\n"))
        self.assertIn("DesktopTestBuild.Active", gui)
        self.assertIn("_profile == CaptureDataProfile.DesktopTest", gui)
        self.assertIn("_phase == Phase.History", gui)
        self.assertIn("_visiblePage", gui)
        self.assertIn("XamlRoot = xamlRoot", gui)
        self.assertIn("LocalDesktopSupportReport", gui)
        capture = (CAPTURE / "StudioCapture.xaml.cs").read_text()
        self.assertIn("ConfigureDesktopTestReport();", capture)
        self.assertIn("UpdateDesktopTestReport();", capture)
        self.assertIn("_visiblePage = false;", capture)
        self.assertIn("Present(Phase.History);", capture.split("internal void Leave()", 1)[1].split("internal bool", 1)[0])

    def test_clipboard_is_an_explicit_current_review_action_only(self):
        path = CAPTURE / "StudioCapture.DesktopTestReport.cs"
        self.assertTrue(path.is_file())
        gui = path.read_text()
        generated = gui.split("generate.Click +=", 1)[1].split("copy.Click +=", 1)[0]
        copied = gui.split("copy.Click +=", 1)[1].split("dialog.Closing", 1)[0]
        self.assertIn("reportReview.Generate(typeof(App).Assembly, DesktopTestReportRuntime.Current()", generated)
        self.assertIn("reportText.Text = reviewed.Text;", generated)
        self.assertNotIn("Clipboard.", generated)
        self.assertEqual(gui.count("Clipboard.SetContentWithOptions"), 1)
        self.assertIn("reportReview.TextForCopy(reviewed)", copied)
        self.assertIn("!Current()", copied)
        self.assertIn("IsAllowedInHistory = false, IsRoamable = false", copied)
        for blocked in ("Clipboard.Flush", "Clipboard.GetContent", "Clipboard.SetContent(",
                        "ex.Message", "HttpClient", "File.", "Process.", "Tag =", "TextBox"):
            self.assertNotIn(blocked, gui)
        self.assertIn("reportReview.Invalidate();", gui)
        self.assertIn("reportReview.Retire();", gui)
        self.assertIn("reportText.Text = \"\";", gui)
        self.assertIn("ReferenceEquals(_desktopSupportDialog, dialog)", gui)
