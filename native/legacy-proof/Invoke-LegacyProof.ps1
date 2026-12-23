#requires -Version 7.4
param([Parameter(Mandatory)][string]$ExpectedRevision)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if(!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
   $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:GITHUB_REF -cne 'refs/heads/dot/session-recovery-legacy-portable-proof' -or $env:GITHUB_JOB -cne 'legacy-proof' -or
   $ExpectedRevision -cne $env:GITHUB_SHA -or (git rev-parse HEAD) -cne $ExpectedRevision){throw 'Wrong disposable proof scope'}
$reviewed='4e468e8feee3a9b6d224b74c39d20f2cf033c649'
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
# BUILD FROM EXACT v4.0.1 source; this is not the old release asset.
$old='b4fb7e4be4018389e5ed0174831fc64894f48d0e'
if ((git rev-parse 'v4.0.1^{commit}') -cne $old){throw 'Old release tag moved'}
$sourceRoot=Join-Path $root 'portable-source'
$null=New-Item -ItemType Directory -Path $sourceRoot
# git archive may apply CRLF conversion on Windows. Read Git blobs directly
# through native redirected output, then prove exact bytes before executing.
$git=(Get-Command git.exe).Source
foreach($line in @(git ls-tree -r $old -- src assets/SessionRecovery.ico installer/Build-Launcher.ps1 README.md)){
    if($line -cnotmatch '^100[0-9]{3} blob ([0-9a-f]{40})\t([A-Za-z0-9/_.-]+)$'){throw 'Unexpected old payload entry'}
    $blob=$Matches[1];$relative=$Matches[2]
    $dest=Join-Path $sourceRoot $relative
    $null=New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest)
    $p=Start-Process -FilePath $git -ArgumentList @('cat-file','blob',$blob) -RedirectStandardOutput $dest -NoNewWindow -Wait -PassThru
    if($p.ExitCode -ne 0 -or (git hash-object --no-filters $dest) -cne $blob){throw 'Old source bytes differ'}
}
# Use Builder's reviewed packaging script only; the entire writer/launcher
# payload comes from the prior release source. Never call Build-MSI or msiexec.
Copy-Item -LiteralPath 'installer/Build-Portable.ps1' -Destination (Join-Path $sourceRoot 'installer\Build-Portable.ps1')
$ps51=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
& $ps51 -NoProfile -NonInteractive -File (Join-Path $sourceRoot 'installer\Build-Launcher.ps1') -Force -Version '4.0.1'
if($LASTEXITCODE -ne 0){throw 'Old portable launcher build failed'}
& $ps51 -NoProfile -NonInteractive -File (Join-Path $sourceRoot 'installer\Build-Portable.ps1') -Version '4.0.1'
if($LASTEXITCODE -ne 0){throw 'Old source portable packaging failed'}
foreach($assetName in @('SessionRecovery-4.0.1-portable.zip','SessionRecovery-4.0.1-portable.zip.sha256')){
    Copy-Item -LiteralPath (Join-Path $sourceRoot "dist\$assetName") -Destination $root
}
(Get-FileHash -LiteralPath (Join-Path $sourceRoot 'src\SessionRecovery.psm1')).Hash | Set-Content -LiteralPath (Join-Path $root 'old-module.sha256') -Encoding ascii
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
  foreach($proof in @('W03 StandardUser 1','W03 OldPortableSourceBuilt 1','W03 OldPortableLauncher 3','W03 OldWriterFormats 3','W03 OldWriterOwnedTargets 3','W03 RealLegacyImported 3','W03 OriginalTimesAndOwnedTargets 3','W03 LegacyManifestFirst 1','W03 RepeatNoNewIds 1','W03 BothManifestsUnchanged 1')){
    if($proof -cnotin $stages){throw 'Missing required proof marker'}
  }
  Write-Output "Verified source-built 4.0.1 portable launcher to importer core (NOT shipped artifact or installed MSI) on Windows build $([Environment]::OSVersion.Version.Build), no native Setup/UI proof"
} finally {
  if($null -ne $worker -and !$worker.HasExited){Stop-Process -Id $worker.Id -Force}
  Remove-LocalUser -Name $name
}
