from pathlib import Path
import re
import unittest


REPO = Path(__file__).absolute().parents[2]
SCRIPT = REPO / "native/installer/Invoke-HostedDesktopTestCompile.ps1"
WORKFLOW = REPO / ".github/workflows/native-desktop-test-compile.yml"


class DesktopTestCloudCompile(unittest.TestCase):
    def test_manual_readonly_channel_public_logs_not_binary_artifacts(self):
        self.assertTrue(WORKFLOW.is_file())
        workflow = WORKFLOW.read_text()
        self.assertIn("on:\n  workflow_dispatch:", workflow)
        for forbidden in ("pull_request", "push:", "schedule:", "upload-artifact", "download-artifact",
                          "secrets.", "contents: write", "actions: write", "gh release", "winget"):
            self.assertNotIn(forbidden, workflow)
        self.assertIn("permissions:\n  contents: read", workflow)
        self.assertIn("github.ref == 'refs/heads/main'", workflow)
        self.assertIn("github.repository == 'Bilalmesk/session-recovery'", workflow)
        self.assertIn("ref: ${{ github.sha }}", workflow)
        self.assertIn("persist-credentials: false", workflow)
        self.assertIn("runs-on: windows-2025", workflow)
        self.assertIn("EXPECTED_SOURCE_REVISION: ${{ inputs.source_revision }}", workflow)
        self.assertIn("EXPECTED_SOURCE_TREE: ${{ inputs.source_tree }}", workflow)
        self.assertNotIn('"${{ inputs.source_', workflow)
        self.assertEqual(len(re.findall(r"uses: [\w/-]+@[0-9a-f]{40}\b", workflow)), 3)

    def test_compiler_receipt_seals_actual_bundle_without_installing(self):
        self.assertTrue(SCRIPT.is_file())
        text = SCRIPT.read_text()
        self.assertIn("$env:RUNNER_ENVIRONMENT -cne 'github-hosted'", text)
        self.assertIn("$env:GITHUB_EVENT_NAME -cne 'workflow_dispatch'", text)
        self.assertIn("$env:GITHUB_SHA -cne $ExpectedRevision", text)
        self.assertIn("rev-parse 'HEAD^{tree}'", text)
        self.assertIn("status --porcelain=v1 --untracked-files=all", text)
        self.assertIn("status --porcelain=v1 --ignored=matching --untracked-files=all", text)
        self.assertIn('restore $project --locked-mode -p:SessionRecoveryDesktopTest=true', text)
        self.assertIn('/t:Publish /p:Configuration=Release /p:SessionRecoveryDesktopTest=true', text)
        self.assertIn('DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER = $expectedSdk', text)
        self.assertIn('/getProperty:NETCoreSdkVersion', text)
        self.assertIn('"/p:SourceRevisionId=$ExpectedRevision"', text)
        self.assertIn("Get-DesktopTestAssemblyStamp $desktopAssembly $ExpectedRevision", text)
        self.assertIn("inventory --publish $publish --revision $ExpectedRevision", text)
        self.assertIn("--inventory-sha256 $inventorySha", text)
        self.assertIn("Pinned Desktop Test payload changed: SessionRecovery.DesktopTest.runtimeconfig.json", text)
        self.assertIn("Get-Sha256 $setup", text)
        self.assertIn("FinishedUnchecked = 'not-run'", text)
        self.assertIn("FinishedChecked = 'not-run'", text)
        self.assertIn("QuietInstall = 'not-run'", text)
        self.assertIn("Uninstall = 'not-run'", text)
        self.assertIn("OwnerRestore = 'not-run'", text)
        self.assertIn('ProofKind = "compile-only-v1"', text)
        self.assertNotRegex(text, r"(?im)(?:\bStart-Process\b|\bInvoke-ToolProvisioning\b|&)\s+[^\n]*?\$setup\b")
        self.assertNotIn("Verify-Installer.ps1", text)

    def test_drill_compile_is_only_the_narrow_approved_pr_in_the_existing_host_gate(self):
        text = SCRIPT.read_text()
        lab = text[text.index("$labBuild ="):text.index("if (-not $IsWindows")]
        self.assertIn("$env:GITHUB_JOB -ceq 'desktop-lab' -and $env:GITHUB_EVENT_NAME -ceq 'pull_request' -and", lab)
        self.assertIn("($env:GITHUB_HEAD_REF -ceq 'dot/no-launch-drill-policy' -and $env:GITHUB_REF -ceq 'refs/pull/59/merge')) -and", lab)
        self.assertEqual(lab.count("dot/no-launch-drill-policy"), 1)
        self.assertIn("$env:GITHUB_BASE_REF -ceq 'main' -and", lab)
        self.assertIn("$env:GITHUB_WORKFLOW_REF -ieq \"Bilalmesk/session-recovery/.github/workflows/desktop-lab.yml@$env:GITHUB_REF\"", lab)
        guard = text[text.index("if (-not $IsWindows"):text.index("if ($ExpectedRevision")]
        for condition in ("-not [Environment]::Is64BitProcess -or",
                          "[Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [Runtime.InteropServices.Architecture]::X64 -or",
                          "$env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or",
                          "$env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or",
                          "(-not $integrationBuild -and -not $labBuild"):
            self.assertIn(condition, guard)

    def test_negative_compiler_control_precedes_the_only_positive_build(self):
        self.assertTrue(SCRIPT.is_file())
        text = SCRIPT.read_text()
        pin = text.index("Verify pinned Inno compiler archive")
        extract = text.index("Invoke-PinnedToolExtraction $download $tools")
        corrupt = text.index("[IO.File]::AppendAllText($controlFile")
        reject = text.index("if ($negativeExit -ne 2")
        self.assertIn("[IO.File]::WriteAllBytes($controlFile, $originalBytes)", text)
        restored = text.index("[IO.File]::WriteAllBytes($controlFile, $originalBytes)")
        positive = text.index("\n& $iscc /Qp $setupSource")
        proof = text.index("SR_DESKTOP_TEST_COMPILE_RECEIPT=")
        self.assertLess(pin, extract)
        self.assertLess(extract, corrupt)
        self.assertLess(corrupt, reject)
        self.assertLess(reject, restored)
        self.assertLess(restored, positive)
        self.assertLess(positive, proof)

    def test_supported_host_must_actually_show_visual_studio_and_msbuild_18(self):
        text = SCRIPT.read_text()
        self.assertIn("-version '[18.0,19.0)'", text)
        self.assertIn("Get-RequiredStudio18Version ([string]$instance.installationVersion)", text)
        self.assertIn("$msbuild /nologo /version", text)
        self.assertIn("Get-RequiredStudio18Version $msbuildVersionLines[0]", text)
        self.assertIn("if ($parsed.Major -ne 18)", text)
        self.assertIn("$dotnet restore $project --locked-mode", text)
        self.assertLess(text.index("Get-RequiredStudio18Version $msbuildVersionLines[0]"),
                        text.index("$dotnet restore $project --locked-mode"))
        self.assertLess(text.index("NETCoreSdkVersion"), text.index("$dotnet restore $project --locked-mode"))
        self.assertIn("RunnerImageOS = $runnerImageOs", text)
        self.assertIn("RunnerImageVersion = $runnerImageVersion", text)
        self.assertIn("VisualStudioInstanceVersion = $studioVersion.ToString()", text)
        self.assertIn("VisualStudioMsbuildVersion = $msbuildVersion.ToString()", text)
        self.assertIn("ResolvedDotnetSdk = $msbuildSdk", text)
        workflow = WORKFLOW.read_text()
        self.assertNotIn("windows-2025-vs2026", workflow)
        docs = (SCRIPT.parent / "DesktopTestCompileProof.md").read_text()
        self.assertIn("only after integration on the default `main`", docs)
        self.assertIn("not pre-merge proof", docs)
