"""Pin the isolated native proof without asserting a Windows result from Python."""
import pathlib
import unittest

NATIVE = pathlib.Path(__file__).resolve().parents[1]
INSTALLER = NATIVE / "installer"
SMOKE = NATIVE / "SessionRecovery.Preview.Smoke"


class PreviewDepartureNativeWiring(unittest.TestCase):
    def test_exact_pr_scope_and_two_fresh_locales(self):
        workflow = (NATIVE.parent / ".github/workflows/desktop-lab.yml").read_text()
        supervisor = (INSTALLER / "Invoke-DesktopLab.ps1").read_text()
        compiler = (INSTALLER / "Invoke-HostedDesktopTestCompile.ps1").read_text()
        self.assertIn("github.event.pull_request.head.repo.full_name == github.repository", workflow)
        self.assertIn("(github.head_ref == 'dot/preview-preference-departure' && github.event.pull_request.number == 68)", workflow)
        self.assertIn("$targets=@('StudioPreviewDepartureEn','StudioPreviewDepartureAr')", workflow)
        self.assertIn("no capture records or restore publications; no observed fixture/background process starts", workflow)
        self.assertIn("Space/Escape key messages to verified focused owned controls", workflow)
        self.assertIn("Physical-keyboard interaction", workflow)
        self.assertNotIn("zero capture/restore/fixture/background starts", workflow)
        exact = "$env:GITHUB_HEAD_REF -ceq 'dot/preview-preference-departure' -and $env:GITHUB_REF -ceq 'refs/pull/68/merge'"
        for text in (supervisor, compiler):
            self.assertIn(exact, text)
            self.assertIn("$env:RUNNER_ENVIRONMENT -cne 'github-hosted'", text)
        self.assertIn("($scenario -cin @('StudioPreviewDepartureEn','StudioPreviewDepartureAr')) -ne $previewDeparture", supervisor)
        self.assertIn("$parents -cne \"$env:EXPECTED_BASE $env:EXPECTED_HEAD\"", workflow)
        self.assertIn("$tree -cne (git rev-parse \"$env:EXPECTED_HEAD^{tree}\")", workflow)
        for branch, number in (("dot/no-launch-drill-policy", 59), ("dot/undo-receipt-binding", 66), ("dot/verified-capture-storage-evidence", 67)):
            self.assertIn(f"github.head_ref == '{branch}' && github.event.pull_request.number == {number}", workflow)

    def test_real_keyboard_scope_and_failure_routes(self):
        path = SMOKE / "HostedFinishSmoke.PreviewDeparture.cs"
        self.assertTrue(path.exists(), "Owned installed UI scenario missing")
        source = path.read_text()
        keyboard = (SMOKE / "OwnedPreviewKeyboard.cs").read_text()
        for required in ("OwnedPreviewKeyboard.PostSpace", "OwnedPreviewKeyboard.PostEscape", "HasKeyboardFocus",
                         'TogglePattern.Pattern', 'InvokePattern.Pattern', 'DesktopNav', 'StudioPageTitle', 'StudioPageHint',
                         'settings.Write', 'CreateCheckpointWriteLease().TryAcquire()', 'W02 PreviewBusy 1', 'W02 PreviewStale 1',
                         'W02 PreviewSave 1', 'W02 PreviewDiscard 1', 'W02 PreviewKeep 1',
                         'W02 PreviewNoChange 1', 'W02 PreviewReverted 1'):
            self.assertIn(required, source)
        self.assertNotIn(".Toggle()", source)
        self.assertIn("GetGUIThreadInfo", keyboard)
        self.assertIn("focusOwner != (uint)processId", keyboard)
        self.assertIn("IsChild(root, info.Focus)", keyboard)
        self.assertIn("expectedFocus.Equals(AutomationElement.FocusedElement)", keyboard)
        self.assertIn("buttons.All(button=>OwnsChoice(button!))", source)
        self.assertIn("!modal.Equals(root)", source)
        self.assertIn("StableRoute(", source)
        self.assertIn("StableEditor(", source)
        self.assertIn("0x20", keyboard)
        self.assertIn("fresh.Revision==0", source)
        self.assertIn("!fresh.Protection.Thumbnails", source)
        self.assertIn("Language=language,Protection=fresh.Protection with {Thumbnails=true}", source)
        self.assertIn("actual.Protection.ProtectAfterExit", source)
        self.assertIn("current.Edit(current.Theme,null,null) with {Palette=1}", source)
        self.assertIn("StableEditor(false,3,true,hint:busy)", source)
        self.assertIn("StableEditor(false,4,true,1,stale)", source)
        self.assertIn('StableRoute("Snapshots",2,false)', source)
        self.assertIn("VerifyRevision(4,true,1)", source)
        self.assertIn("Protected preference changed.", source)
        self.assertIn("store.List().Count==0", source)
        self.assertIn("0x1b", keyboard)
        self.assertNotIn("SendInput(", keyboard + source)

    def test_sidebar_uses_the_supported_2_7_2_selection_activation_only(self):
        source = (SMOKE / "HostedFinishSmoke.PreviewDeparture.cs").read_text()
        nav = source.split("void Nav(", 1)[1].split("bool Route(", 1)[0]
        for required in ("item==null", "Ready(item)", "item.Current.ProcessId!=app.Id", "item.Current.AutomationId!=id",
                         "GetWindowThreadProcessId(hwnd,out var owner)", "owner!=app.Id",
                         "SelectionItemPattern.Pattern", "pattern is not SelectionItemPattern selection",
                         "ById(id)?.Equals(item)==true", "selection.Select();"):
            self.assertIn(required, nav)
        self.assertNotIn("Invoke(item", nav)
        self.assertNotIn("InvokePattern.Pattern", nav)
        buttons = source.split("void Invoke(", 1)[1].split("void Nav(", 1)[0]
        self.assertIn("InvokePattern.Pattern", buttons)
        self.assertIn("invoke.Invoke();", buttons)

    def test_initial_navigation_diagnostics_remain_finite_required_and_ordered(self):
        source = (SMOKE / "HostedFinishSmoke.PreviewDeparture.cs").read_text()
        worker = (INSTALLER / "DesktopLabWorker.ps1").read_text()
        supervisor = (INSTALLER / "Invoke-DesktopLab.ps1").read_text()
        for marker in ("PreviewBaseline", "PreviewDisplayReady", "PreviewInitialSidebar", "PreviewInitialPattern",
                       "PreviewInitialActivate", "PreviewInitialEditor"):
            expected = "W02 " + marker + " 1"
            self.assertIn(expected, source)
            self.assertIn(expected, worker)
            self.assertIn(expected, supervisor)
        self.assertIn("$expectedInitialPreview -join '|'", supervisor)
        self.assertIn("$initialPreview -join '|'", supervisor)

    def test_editor_remains_the_exact_selected_protection_route(self):
        source = (SMOKE / "HostedFinishSmoke.PreviewDeparture.cs").read_text()
        self.assertIn('ById("DesktopNavProtection")', source)
        selection = source.split("bool ProtectionSelected()", 1)[1].split("void Invoke(", 1)[0]
        self.assertIn("Ready(nav)", selection)
        self.assertIn("SelectionItemPattern.Pattern", selection)
        self.assertIn("selection.Current.IsSelected", selection)
        for entry, following in (("void OpenEditor(", "AutomationElement? PromptButton("),
                                 ("void AwaitEditor(", "void VerifyRevision("),
                                 ("void StableEditor(", "void StableRoute(")):
            body = source.split(entry, 1)[1].split(following, 1)[0]
            self.assertIn("ProtectionSelected()", body)

    def test_retention_and_independently_counted_starts(self):
        worker = (INSTALLER / "DesktopLabWorker.ps1").read_text().split("if($targetScenario -cin @('StudioPreviewDepartureEn','StudioPreviewDepartureAr')) {", 1)[1].split(" -ceq 'StudioCaptureStorage') {", 1)[0]
        supervisor = (INSTALLER / "Invoke-DesktopLab.ps1").read_text().split("if($scenario -cin @('StudioPreviewDepartureEn','StudioPreviewDepartureAr')) {", 1)[1].split("if($scenario -ceq 'StudioCaptureStorage') {", 1)[0]
        for required in ("--desktop-preview-seed", "--desktop-home", "PreviewRetained 1", "PreviewNoLaunch 1",
                         "Wait-DesktopLabRemoval $app", "preview departure unchanged setup", "preview departure preference retained"):
            self.assertIn(required, worker)
        for required in ("PreviewIndependentStartsMatched 1", "$studioStarts.Count -ne 1", "$previewFixtures.Count -ne 0",
                         "$previewProtection.Count -ne 0", "$studioTrace.ParentProcessID -ne $worker.Id", "PreviewRetained 1"):
            self.assertIn(required, supervisor)
        self.assertIn('W02 PreviewSeed 1', worker)
        self.assertIn('W02 PreviewSeed 1', supervisor)
        self.assertIn('W02 PreviewBusy 1', supervisor)
        self.assertIn('W02 PreviewStale 1', supervisor)
        self.assertIn("$orderedPreview -join '|'", supervisor)
        self.assertEqual(worker.count("        PreviewNoRestore\n"), 2)


if __name__ == "__main__":
    unittest.main()
