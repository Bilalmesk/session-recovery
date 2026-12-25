#requires -Version 7.4
param([Parameter(Mandatory)][string]$ExpectedRevision)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if(!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
   $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:GITHUB_REF -cne 'refs/heads/dot/session-recovery-package-speed-proof' -or $env:GITHUB_JOB -cne 'legacy-proof' -or
   $ExpectedRevision -cne $env:GITHUB_SHA -or (git rev-parse HEAD) -cne $ExpectedRevision){throw 'Wrong disposable proof scope'}
$reviewed='8999d17e4b652c577192a1f48cc4f419707dc042'
git merge-base --is-ancestor $reviewed HEAD
foreach($path in @(git diff --name-only $reviewed HEAD)){
  if($path -cne '.github/workflows/legacy-import-proof.yml' -and $path -cnotmatch '^native/(legacy-proof|SessionRecovery\.LegacyProbe)/'){throw 'Product tree differs from reviewed importer'}
}
$name='srLab'+[guid]::NewGuid().ToString('N').Substring(0,8)
$root=Join-Path $env:ProgramData $name
if(Test-Path -LiteralPath $root){throw 'Unexpected proof directory'}
$null=New-Item -ItemType Directory -Path (Join-Path $root 'results')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LegacyWorker.ps1') -Destination $root
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'CaptureOld.ps1') -Destination $root
$artifact=Join-Path $env:RUNNER_TEMP 'sr-exact-artifact'
foreach($assetName in @('SessionRecovery-4.0.1-portable.zip','SessionRecovery-4.0.1-portable.zip.sha256')){
    $matches=@(Get-ChildItem -LiteralPath $artifact -Recurse -File -Filter $assetName)
    if($matches.Count -ne 1 -or $matches[0].Name -cne $assetName){throw 'Missing exact packaged file'}
    Copy-Item -LiteralPath $matches[0].FullName -Destination $root
}
# The port artifact is from 659e841; only workflow/notes/parity docs differ from
# the reviewed current source. Refuse any code delta, and never rebuild the port.
$portRevision='659e841132e0a831d2c84993fcbe1c1e6885b775'
# PR workflow checked out synthetic merge a9c3904; both its tree and the
# artifact head tree are identical c5a84399. README records GITHUB_SHA.
if ((git rev-parse "$portRevision^{tree}") -cne 'c5a84399aeeeca75f1531967c0a36b1ed058426d'){throw 'Native artifact source tree drift'}
foreach($path in @(git diff --name-only $portRevision $reviewed)){
    if($path -cnotin @('native/PARITY.md')){throw 'Native artifact product code differs'}
}
$portArtifact=Join-Path $env:RUNNER_TEMP 'sr-port-artifact'
foreach($assetName in @('SessionRecovery-Port-5.3.0.0-win-x64.zip','SessionRecovery-Port-5.3.0.0-win-x64.zip.sha256')){
    $matches=@(Get-ChildItem -LiteralPath $portArtifact -Recurse -File -Filter $assetName)
    if($matches.Count -ne 1 -or $matches[0].Name -cne $assetName){throw 'Missing exact native packaged file'}
    Copy-Item -LiteralPath $matches[0].FullName -Destination $root
}
$smoke='native/SessionRecovery.Preview.Smoke'
dotnet restore $smoke --locked-mode
dotnet publish $smoke --no-restore -c Release -m:1 -o (Join-Path $root 'smoke')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDesktopFixture.exe')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRUndoFixture.exe')

dotnet publish native/SessionRecovery.LegacyProbe -c Release -m:1 -r win-x64 --self-contained true -o (Join-Path $root 'probe')
$password=ConvertTo-SecureString ('A7!'+[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
$user=New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
if(!(Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object {$_.SID -eq $user.SID})){Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user}
$worker=$null
try{
  icacls $root /grant "$($name):(OI)(CI)RX" | Out-Null
  icacls (Join-Path $root 'results') /grant "$($name):(OI)(CI)M" | Out-Null
  $credential=[PSCredential]::new("$env:COMPUTERNAME\$name",$password)
  $worker=Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @('-NoLogo','-NoProfile','-NonInteractive','-File','LegacyWorker.ps1')
  $done=$worker.WaitForExit(720000)
  $log=Join-Path $root 'results\stages.txt'
  if(!(Test-Path -LiteralPath $log)){throw 'No standard user evidence'}
  $stages=@(Get-Content -LiteralPath $log)
  $stages | ForEach-Object {if($_ -cmatch '^W08 [A-Za-z]+ [0-9]+( [0-9]+)?$' -or $_ -cmatch '^W08 (Unexpected|WorkerUnexpected) [A-Za-z]+( [0-9]+)?$'){Write-Output $_}}
  if(!$done -or $worker.ExitCode -ne 0 -or $stages[-1] -cne 'W08 Complete 1'){throw 'Incomplete packaged migration proof'}
  foreach($proof in @('W08 StandardUser 1','W08 PackagedChecksum 1','W08 NativePackagedChecksum 1','W08 ExactNativeCaptures 4','W08 PerformanceVerified 4')){
    if($proof -cnotin $stages){throw 'Missing required proof marker'}
  }
  foreach($metric in @('OldLaunch','OldCapture','NativeLaunch','NativeDiscover','NativeSave','NativeTotal')){
    $times=@()
    foreach($sample in 1..4){
      $matches=@($stages | Where-Object {$_ -cmatch "^W08 $metric $sample [0-9]+$"})
      if($matches.Count -ne 1){throw 'Missing or duplicate timed sample'}
      $value=[long](($matches[0] -split ' ')[3])
      if($value -le 0){throw 'Invalid zero timing'}
      $times+=$value
    }
    $warm=@($times[1..3] | Sort-Object)
    Write-Output "W08 $metric milliseconds fresh=$($times[0]) warmMedian=$($warm[1]) warmRange=$($warm[0])..$($warm[2])"
  }
  Write-Output "Same host Windows build $([Environment]::OSVersion.Version.Build); 1 fresh-profile and 3 warm-launch samples per exact CI ZIP; polling granularity 200ms, no cold-machine or installed MSI claim."
} finally {
  if($null -ne $worker -and !$worker.HasExited){Stop-Process -Id $worker.Id -Force}
  Remove-LocalUser -Name $name
}
