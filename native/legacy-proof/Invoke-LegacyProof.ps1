#requires -Version 7.4
param([Parameter(Mandatory)][string]$ExpectedRevision)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if(!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
   $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:GITHUB_REF -cne 'refs/heads/dot/session-recovery-legacy-proof' -or $env:GITHUB_JOB -cne 'legacy-proof' -or
   $ExpectedRevision -cne $env:GITHUB_SHA -or (git rev-parse HEAD) -cne $ExpectedRevision){throw 'Wrong disposable proof scope'}
$reviewed='12787da9da303c9af9089bd76f934a32904fa64d'
git merge-base --is-ancestor $reviewed HEAD
$changed=@(git diff --name-only $reviewed HEAD)
foreach($path in $changed){
  if($path -cne '.github/workflows/legacy-import-proof.yml' -and
     $path -cnotmatch '^native/(legacy-proof|SessionRecovery\.LegacyProbe)/'){
    throw 'Product tree differs from exact reviewed importer'
  }
}
$name='srLab'+[guid]::NewGuid().ToString('N').Substring(0,8)
$root=Join-Path $env:ProgramData $name
if(Test-Path -LiteralPath $root){throw 'Unexpected proof directory'}
$null=New-Item -ItemType Directory -Path (Join-Path $root 'results')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LegacyWorker.ps1') -Destination $root
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'CaptureOld.ps1') -Destination $root
$msi=Join-Path $root 'SessionRecovery-4.0.1.msi'
Invoke-WebRequest 'https://github.com/Bilalmesk/session-recovery/releases/download/v4.0.1/SessionRecovery-4.0.1.msi' -OutFile $msi
if((Get-FileHash -LiteralPath $msi).Hash -ine '1bc2e592b83d8ee60450b4d0bdb1db655329f4af60801acc94739c6d892852ae'){throw 'Old MSI hash mismatch'}
$smoke='native/SessionRecovery.Preview.Smoke'
dotnet restore $smoke --locked-mode
dotnet publish $smoke --no-restore -c Release -m:1 -o (Join-Path $root 'smoke')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDesktopFixture.exe')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRUndoFixture.exe')
dotnet publish native/SessionRecovery.LegacyProbe -c Release -m:1 -r win-x64 --self-contained true -o (Join-Path $root 'probe')
$password=ConvertTo-SecureString ('A7!'+[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
$user=New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
if(!(Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object {$_.SID -eq $user.SID})){
  Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
}
$worker=$null
try{
  icacls $root /grant "$($name):(OI)(CI)RX" | Out-Null
  icacls (Join-Path $root 'results') /grant "$($name):(OI)(CI)M" | Out-Null
  $credential=[PSCredential]::new("$env:COMPUTERNAME\$name",$password)
  $worker=Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @('-NoLogo','-NoProfile','-NonInteractive','-File','LegacyWorker.ps1')
  $done=$worker.WaitForExit(480000)
  $log=Join-Path $root 'results\stages.txt'
  if(!(Test-Path -LiteralPath $log)){throw 'No standard user evidence'}
  $stages=@(Get-Content -LiteralPath $log)
  $stages | ForEach-Object {if($_ -cmatch '^W03 [A-Za-z]+ [0-9]+( [0-9]+)?$' -or $_ -cmatch '^W03 (Unexpected|CaptureUnexpected|WorkerUnexpected) [A-Za-z]+( [0-9]+)?$' -or $_ -cmatch '^W03 MSIAction [A-Za-z0-9_]+$'){Write-Output $_}}
  if(!$done -or $worker.ExitCode -ne 0 -or $stages[-1] -cne 'W03 Complete 1'){throw 'Incomplete migration proof'}
  foreach($proof in @('W03 StandardUser 1','W03 OldMSIInstalled 1','W03 OldWriterFormats 3','W03 OldWriterOwnedTargets 3','W03 RealLegacyImported 3','W03 OriginalTimesAndOwnedTargets 3','W03 LegacyManifestFirst 1','W03 RepeatNoNewIds 1','W03 BothManifestsUnchanged 1')){
    if($proof -cnotin $stages){throw 'Missing required proof marker'}
  }
  Write-Output "Verified exact 4.0.1 MSI to importer core on Windows build $([Environment]::OSVersion.Version.Build), no native Setup/UI proof"
} finally {
  if($null -ne $worker -and !$worker.HasExited){Stop-Process -Id $worker.Id -Force}
  Remove-LocalUser -Name $name
}
