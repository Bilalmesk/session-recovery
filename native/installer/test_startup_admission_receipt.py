"""Startup admission diagnostics: correlate fixed stage names with their real checks;
exercise the actual worker's receipt filter without running the desktop worker."""
from pathlib import Path
import re
import shutil
import subprocess
import unittest

LAB = Path(__file__).resolve().parent
NATIVE = LAB.parent
# Not an alternate admission oracle: each entry identifies the next OS operation/check.
BOUNDARIES = {
    "Process": "WindowsIdentity.GetCurrent()",
    "TokenOpen": "OpenProcessToken(",
    "TokenOwner": "own.User.Equals(identity.User)",
    "TokenStatsRead": "GetTokenInformation(token,10",
    "TokenStatsSize": "used==56",
    "TokenPrimary": "Marshal.ReadInt32(info,24)==1",
    "TokenAuthId": "id.Low!=0 || id.High!=0",
    "TokenSessionRead": "GetTokenInformation(token,12",
    "TokenSession": "Marshal.ReadInt32(info)==process.SessionId",
    "LsaQuery": "LsaGetLogonSessionData(",
    "LsaBuffer": "data!=0",
    "LsaSize": "size is >=88 and <=4096",
    "LsaId": "Marshal.ReadInt32(data,8)==id.High",
    "LsaType": "type is 2 or 10 or 11 or 12",
    "LsaSession": "session==process.SessionId",
    "LsaSid": "IsValidSid(sid)",
    "LsaSidSize": "GetLengthSid(sid)",
    "LsaOwner": "own.User.Equals(new SecurityIdentifier(bytes,0))",
    "LsaTime": "at>DateTimeOffset.UnixEpoch && at<=DateTimeOffset.UtcNow",
    "ReaderAvailable": "CurrentUserLogonTime.Read(DateTimeOffset.UtcNow)",
    "ReaderAgrees": "verified==result.At",
    "Freshness": "now-logon<TimeSpan.FromMinutes(30)",
}

class StartupAdmissionReceipt(unittest.TestCase):
    def test_every_native_guard_is_in_its_own_named_interval(self):
        probe = (NATIVE / "SessionRecovery.Preview.Smoke/StartupOfferLab.cs").read_text()
        seed = (NATIVE / "SessionRecovery.Contracts/StartupOfferSeed.cs").read_text()
        probe = probe[probe.index("private static Logon Observe("):]
        probe = probe[:probe.index("internal sealed record Row")] + seed[seed.index("logonProof=StartupOfferLab.OwnLogon("):seed.index("catch(Exception)")]
        pairs = re.split(r"gate=(?:StartupOfferLab\.)?Gate\.(\w+);", probe)
        stages = dict(zip(pairs[1::2], pairs[2::2]))
        self.assertEqual(list(BOUNDARIES), pairs[1::2])
        for stage, expression in BOUNDARIES.items():
            with self.subTest(stage=stage):
                self.assertIn(expression, stages[stage])
        self.assertIn('Console.WriteLine($"W02 StartupLogonFailure{gate} 0");', seed)
        self.assertLess(seed.index("StartupLogonAdmission 1"), seed.index("OpenProfile("))

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 needed for worker receipt behavior")
    def test_native_receipt_filter_and_success_contract(self):
        # Extract only the stateless parser; never run account, setup or desktop operations.
        script = r"""
$ErrorActionPreference='Stop'
$t=$null; $e=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($args[0],[ref]$t,[ref]$e)
if($e.Count){throw 'worker does not parse'}
$fn=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Confirm-StartupSeedReceipt'},$true))
if($fn.Count -ne 1){throw 'missing parser'}
. ([scriptblock]::Create($fn[0].Extent.Text))
function Stage([string]$s){$seen.Add($s)}
function Run([object[]]$lines,[int]$code,[bool]$yes,[string[]]$expected){
    $seen=[Collections.Generic.List[string]]::new()
    $ok=Confirm-StartupSeedReceipt $lines $code
    if($ok -ne $yes -or ($seen -join '|') -cne ($expected -join '|')){throw "wrong admission or disclosure"}
}
$good=@('W02 StartupScope 1','W02 StartupLogonAdmission 1','W02 StartupEventsBounded 1','W02 StartupSeed 1')
$tail=@('W02 StartupLogonAdmission 0','W02 StartupSeed 0')
Run $good 0 $true $good
Run $good 1 $false $good
foreach($stage in $args[1].Split(',')){
    $line="W02 StartupLogonFailure$stage 0"
    $failed=@($good[0],$line)+$tail
    Run $failed 1 $false $failed
    Run ($good+@($line)) 0 $false ($good+@($line))
}
foreach($untrusted in @('unknown detail','W02 StartupLogonFailureAlice 0','W02 StartupLogonFailureLsaSid 0: private',
    "W02 StartupLogonFailureLsaSid 0`n",'w02 StartupScope 1',($good -join '|'))){
    Run ($good+@($untrusted)) 0 $false $good
}
Run @($good[0],$good[2],$good[1],$good[3]) 0 $false @($good[0],$good[2],$good[1],$good[3])
Run ($good+@($good[3])) 0 $false ($good+@($good[3]))
Run @() 0 $false @()
"""
        import tempfile
        with tempfile.TemporaryDirectory() as td:
            runner = Path(td) / "check.ps1"
            runner.write_text(script)
            subprocess.run(["pwsh","-NoProfile","-File",str(runner),str(LAB/"DesktopLabWorker.ps1"),",".join(BOUNDARIES)],check=True)

if __name__ == "__main__":
    unittest.main()
