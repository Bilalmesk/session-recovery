"""Scope and fail-closed receipt tests for the read-only ARM runner probe."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

NATIVE = Path(__file__).resolve().parents[1]
LAB = NATIVE / "installer"
CONTRACTS = NATIVE / "SessionRecovery.Contracts"

class ArmOwnLogonWiring(unittest.TestCase):
    def test_controller_only_and_actual_reader_not_replacement(self):
        workflow = (NATIVE.parent / ".github/workflows/windows11-arm-client-lab.yml").read_text()
        script = (LAB / "Invoke-SiblingWindowLab.ps1").read_text()
        self.assertTrue((CONTRACTS / "WindowsArmLogonCapability.cs").is_file(), "missing own-runner read-only probe")
        probe = (CONTRACTS / "WindowsArmLogonCapability.cs").read_text()
        program = (CONTRACTS / "Program.cs").read_text()
        self.assertIn("github.head_ref == 'dot/windows11-arm-client-lab'", workflow)
        self.assertIn("runs-on: windows-11-arm", workflow)
        self.assertIn("Invoke-SiblingWindowLab.ps1", workflow)
        controller = script[script.index("if($ExpectedSid -or"):script.index("$name='srSibling'")]
        self.assertIn("if($clientLab)", controller)
        self.assertIn("Windows 11 client evidence requires a workstation", controller)
        self.assertIn("--windows-arm-own-logon-capability", controller)
        self.assertIn("--no-build --no-restore", controller)
        self.assertIn("Confirm-ArmOwnLogonReceipt", controller)
        self.assertIn("throw 'Native own-runner logon capability not established.'", controller)
        self.assertLess(script.index("--windows-arm-own-logon-capability"), script.index("New-LocalUser"))
        self.assertNotIn("--windows-arm-own-logon-capability", script[:script.index("if($ExpectedSid -or")])
        self.assertIn("dot/windows11-arm-client-lab", probe)
        for required in ("github-hosted", "windows11-arm-client", "windows11-arm-client-lab.yml",
                         "GITHUB_SHA", "GITHUB_BASE_REF", "RUNNER_OS", "RUNNER_ARCH",
                         "RuntimeInformation.OSArchitecture==Architecture.Arm64",
                         "RuntimeInformation.ProcessArchitecture==Architecture.Arm64",
                         "Environment.UserInteractive", "process.SessionId>0", "IntPtr.Size==8",
                         "StartupOfferLab.OwnLogon(ref gate)", "WindowsIdentity.GetCurrent()"):
            self.assertIn(required, probe)
        self.assertIn('args is ["--windows-arm-own-logon-capability"]', program)
        self.assertIn("WindowsArmLogonCapability.CheckRouteContracts(Check)", program)
        for prohibited in ("Process.Start(", "Registry.", "File.", "Directory.", "LocalCaptureStore.",
                           "Environment.GetFolderPath", "LsaEnumerateLogonSessions", "Impersonate", "SetSystemTime"):
            self.assertNotIn(prohibited, probe)
        for secret in ("identity.Name", "identity.User.Value", "process.SessionId.ToString",
                       "result.At", "DateTimeOffset", "ex.Message", "ToFileTime"):
            self.assertNotIn(secret, probe)
        # The original sibling proof has not been turned into a skipped success.
        self.assertIn("Verified ${tag}: $count/4", script)
        self.assertIn("Native Windows 11 ARM64 process evidence missing.", script)

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 needed for actual parser controls")
    def test_exact_closed_vocabulary_and_no_false_success(self):
        runner = r"""
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$t=$null;$e=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($args[0],[ref]$t,[ref]$e)
if($e.Count){throw 'controller does not parse'}
$fn=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Confirm-ArmOwnLogonReceipt'},$true))
if($fn.Count -ne 1){throw 'missing exact parser'}
. ([scriptblock]::Create($fn[0].Extent.Text))
function Write-Host([string]$Object){$script:seen.Add($Object)}
function Run([object[]]$lines,[int]$exit,[bool]$yes,[string[]]$expected){
  $script:seen=[Collections.Generic.List[string]]::new()
  $ok=Confirm-ArmOwnLogonReceipt $lines $exit
  $wanted=@($expected | ForEach-Object {"ARM own-logon: $_"})
  if($ok -isnot [bool] -or $ok -ne $yes -or ($script:seen -join '|') -cne ($wanted -join '|')){
    throw 'Bad receipt acceptance/disclosure'
  }
}
$good=@('W03 ArmRunnerScope 1','W03 ArmRunnerAdminToken 0','W03 ArmRunnerOwnLogon 1','W03 ArmRunnerComplete 1')
$admin=@($good[0],'W03 ArmRunnerAdminToken 1',$good[2],$good[3])
Run $good 0 $true $good
Run $admin 0 $true $admin
Run $good 1 $false $good
Run @() 0 $false @()
Run @($good[0],$good[2],$good[1],$good[3]) 0 $false @($good[0],$good[2],$good[1],$good[3])
Run ($good+@($good[3])) 0 $false ($good+@($good[3]))
Run @($good[0],$good[1],$good[3]) 0 $false @($good[0],$good[1],$good[3])
Run @('W03 ArmRunnerScope 0') 0 $false @('W03 ArmRunnerScope 0')
Run @('W03 ArmRunnerScope 0') 1 $false @('W03 ArmRunnerScope 0')
foreach($gate in @('Process','TokenOpen','TokenOwner','TokenStatsRead','TokenStatsSize','TokenPrimary','TokenAuthId',
  'TokenSessionRead','TokenSession','LsaQuery','LsaBuffer','LsaSize','LsaId','LsaType','LsaSession',
  'LsaSid','LsaSidSize','LsaOwner','LsaTime','ReaderAvailable','ReaderAgrees')){
  $bad=@($good[0],$good[1],"W03 ArmRunnerFailure${gate} 0",'W03 ArmRunnerOwnLogon 0')
  Run $bad 1 $false $bad
  Run $bad 0 $false $bad
}
foreach($untrusted in @('raw personal detail','W03 ArmRunnerAdminToken 2','W03 ArmRunnerFailureLsaSession 0: 99',
    "W03 ArmRunnerScope 1`n",'w03 ArmRunnerScope 1','W03 ArmRunnerFailureFreshness 0')){
  Run ($good+@($untrusted)) 0 $false $good
}
$err=[Management.Automation.ErrorRecord]::new([Exception]::new('private fixture detail'),'e',
 [Management.Automation.ErrorCategory]::NotSpecified,$null)
Run ($good+@($err)) 0 $false $good
"""
        with tempfile.TemporaryDirectory() as td:
            test = Path(td) / "parser.ps1"
            test.write_text(runner, encoding="utf-8")
            subprocess.run(["pwsh", "-NoProfile", "-File", str(test), str(LAB / "Invoke-SiblingWindowLab.ps1")],
                           check=True)
