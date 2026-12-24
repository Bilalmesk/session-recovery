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

    def test_action_row_wraps_and_the_rail_keeps_body_contrast(self):
        # The action row reaches the pane edge at 1024 wide. It must wrap rather than
        # scroll a button out of sight, and the rail icons must not read as disabled.
        protection = text(APP, "StudioCapture.Protection.cs")
        self.assertIn("new WrapRow", protection)
        self.assertNotIn("ScrollViewer { Content=_utilities", protection)
        wrap = text(APP, "StudioCapture.Wrap.cs")
        self.assertIn("MeasureOverride", wrap)
        self.assertIn("ArrangeOverride", wrap)
        self.assertIn("Visibility.Collapsed", wrap)
        navigation = text(APP, "DesktopNavigation.cs")
        # The design wants a dark rail in every theme. A theme-dictionary lookup taken
        # here followed the session theme rather than the app's, so the rail carries its
        # own pair and only high contrast hands the choice back to Windows.
        self.assertIn('0x0B,0x11,0x19', navigation)
        self.assertIn('0xF4,0xF5,0xFF', navigation)
        self.assertIn('AccessibilitySettings().HighContrast', navigation)
        self.assertGreaterEqual(navigation.count('onRail'), 3)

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


if __name__ == "__main__":
    unittest.main()
