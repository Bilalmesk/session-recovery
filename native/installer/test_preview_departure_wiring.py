"""Source integration guards for the portable preview-departure contracts.

These catch bypasses at the WinUI entry points, not native UI behavior.
"""
from pathlib import Path
import unittest
from xml.etree import ElementTree as ET

NATIVE = Path(__file__).resolve().parents[1]
PREVIEW = NATIVE / "SessionRecovery.Preview"


class PreviewDepartureWiring(unittest.TestCase):
    def test_clean_sidebar_route_requires_successful_close(self):
        source = (PREVIEW / "DesktopNavigation.cs").read_text(encoding="utf-8")
        page_branch = source.split("if(_pageResult!=null)", 1)[1].split(
            "if (!MayReviewDesktopReport", 1)[0]
        self.assertRegex(page_branch, r"if\s*\(\s*!EndPage\(\)\s*\)\s*return false;")
        self.assertLess(page_branch.index("!EndPage()"), page_branch.index("DispatcherQueue.TryEnqueue"))

    def test_route_consumed_only_after_successful_postcommit_refresh(self):
        source = (PREVIEW / "StudioCapture.Protection.cs").read_text(encoding="utf-8")
        edit = source.split("private async void EditProtection", 1)[1]
        self.assertIn("bool navigationAllowed=false;", edit)
        saved = edit.split("try { ApplySavedProtection(committed); }", 1)[1]
        failure = saved.split("if(departure.CloseFailed)", 1)[0]
        self.assertIn("return;", failure)
        self.assertNotIn("navigationAllowed=true", failure)
        # Existing visible tray/shortcut failure statuses must also survive
        # a successful write instead of being overwritten by the queued page.
        self.assertIn("navigationAllowed=!shortcutUnavailable && !trayUnavailable;", saved)
        finally_path = edit.rsplit("finally", 1)[1]
        self.assertIn("departure?.TakeDestination(navigationAllowed)", finally_path)
        self.assertNotIn("TakeDestination()", finally_path)

    def test_activation_warning_uses_committed_effective_policy_not_raw_checkboxes(self):
        edit = (PREVIEW / "StudioCapture.Protection.cs").read_text(encoding="utf-8").split(
            "private async void EditProtection", 1)[1]
        # Close-to-tray forces Tray even if the raw tray checkbox is off.
        # Check the *saved* effective policy, not controls of a closed editor.
        self.assertIn("Tray = tray.IsChecked == true || background.IsChecked==true", edit)
        self.assertLess(edit.index("WriteProtectionUnderLease(prefs,proposed"), edit.index("committed=proposed;"))
        activation = edit.split("if(committed is null) return;", 1)[1].split(
            "catch (Exception ex)", 1
        )[0]
        self.assertIn("bool shortcutUnavailable=committed.CaptureHotkey && _tray?.ShortcutActive!=true;", activation)
        self.assertIn("bool trayUnavailable=committed.Tray && _tray?.Active!=true;", activation)
        self.assertIn("Saved. Ctrl+Alt+S unavailable", activation)
        self.assertIn("Saved. Tray unavailable. Studio stays visible", activation)
        self.assertIn("navigationAllowed=!shortcutUnavailable && !trayUnavailable;", activation)
        self.assertNotIn("WriteProtectionUnderLease", activation)

    def test_saved_shortcut_warning_has_english_and_arabic(self):
        source = (PREVIEW / "StudioCapture.Protection.cs").read_text(encoding="utf-8")
        warning = source.split("Status.Text = shortcutUnavailable ?", 1)[1].split(
            "trayUnavailable ?", 1
        )[0]
        self.assertIn('L("Saved. Ctrl+Alt+S unavailable [B12]",', warning)
        self.assertIn("تم الحفظ. اختصار Ctrl+Alt+S غير متاح [B12]", warning)

    def test_editor_hint_wraps_and_uses_polite_live_region(self):
        root = ET.parse(PREVIEW / "StudioCapture.xaml").getroot()
        name = "{http://schemas.microsoft.com/winfx/2006/xaml}Name"
        hint = next(element for element in root.iter() if element.get(name) == "PageHint")
        self.assertEqual(hint.get("TextWrapping"), "Wrap")
        self.assertEqual(hint.get("AutomationProperties.LiveSetting"), "Polite")

    def test_validated_revision_precedes_startup_mutation_and_rechecks(self):
        source = (PREVIEW / "StudioCapture.Protection.cs").read_text(encoding="utf-8")
        commit = source.split("private void WriteProtectionUnderLease", 1)[1].split(
            "private void ApplySavedProtection", 1)[0]
        self.assertLess(commit.index("settings.VerifyWriteCandidate(next);"), commit.index("DesktopTray.SetSignIn(!prior)"))
        self.assertLess(commit.index("DesktopTray.SetSignIn(!prior)"), commit.index("settings.Write(next)"))
        initial = commit.split("try { DesktopTray.SetSignIn(!prior); }", 1)[1].split(
            "try { settings.Write(next); }", 1)[0]
        self.assertIn("throw new StartupChangeUnconfirmedException();", initial)
        self.assertNotIn("DesktopTray.SetSignIn(prior)", initial)
        rollback = commit.split("try { settings.Write(next); }", 1)[1]
        self.assertIn("DesktopTray.SetSignIn(prior)", rollback)
        self.assertIn("throw new StartupChangeUnconfirmedException();", rollback)
        core = (NATIVE / "SessionRecovery.Core/DesktopPreferences.cs").read_text(encoding="utf-8")
        write = core.split("public void Write(DesktopPreferences next)", 1)[1]
        self.assertIn("VerifyWriteCandidate(next);", write)

    def test_reopen_loads_current_saved_revision_before_form_and_stale_guidance(self):
        edit = (PREVIEW / "StudioCapture.Protection.cs").read_text(encoding="utf-8").split(
            "private async void EditProtection", 1)[1]
        read = edit.index("DesktopPreferenceStore.ForCurrentUser().Read()")
        assign = edit.index("_preferences=prefs;")
        form = edit.index("var policy = prefs.Protection;")
        self.assertLess(read, assign)
        self.assertLess(assign, form)
        self.assertIn("!ReferenceEquals(_preferences,previous)", edit[read:assign])
        self.assertIn("prefs.Revision<previous.Revision", edit[read:assign])
        self.assertIn("catch(StaleDesktopPreferencesException)", edit)
        self.assertIn("Discard these edits and reopen Protection", edit)
        self.assertIn("check Start at sign-in before retrying", edit)


if __name__ == "__main__":
    unittest.main()
