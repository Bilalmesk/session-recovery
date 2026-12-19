#requires -Version 7.4
param([string]$Installer,[string]$Digest,[string]$Inventory,[string]$InventoryHash)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_JOB -cne 'desktop-acceptance' -or $env:GITHUB_REF -cne 'refs/heads/acceptance/pr29-windows-20261219' -or
    $env:GITHUB_WORKFLOW_REF -ine 'Bilalmesk/session-recovery/.github/workflows/pr29-acceptance.yml@refs/heads/acceptance/pr29-windows-20261219' -or
    (& git -C (Join-Path $env:GITHUB_WORKSPACE 'acceptance') rev-parse HEAD) -cne $env:GITHUB_SHA -or
    (& git -C (Join-Path $env:GITHUB_WORKSPACE 'reviewed-source') rev-parse HEAD) -cne '8a7673efe44f8aa4415d73e5e9759e7106ddb7c4') {
    throw 'Requires the authorized acceptance-only hosted job.'
}
if ($Digest -notmatch '^[0-9a-f]{64}$' -or (Get-FileHash -LiteralPath $Installer).Hash -ine $Digest) { throw 'Installer changed.' }
$name = 'srLab' + [guid]::NewGuid().ToString('N').Substring(0,8)
$root = Join-Path $env:ProgramData $name
$results = Join-Path $root 'results'
if (Test-Path -LiteralPath $root) { throw 'Unexpected lab directory.' }
$null = New-Item -Path $results -ItemType Directory
Copy-Item -LiteralPath $Installer -Destination (Join-Path $root 'Setup.exe')
Copy-Item -LiteralPath $Inventory -Destination (Join-Path $root 'manifest.json')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'DesktopLabWorker.ps1') -Destination $root
$project = Join-Path $env:GITHUB_WORKSPACE 'reviewed-source/native/SessionRecovery.Preview.Smoke'
dotnet restore $project --locked-mode
dotnet publish $project --no-restore -c Release -m:1 -o (Join-Path $root 'smoke')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDesktopFixture.exe')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRUndoFixture.exe')
$perfProject = Join-Path $PSScriptRoot 'perf/AcceptancePerf.csproj'
dotnet publish $perfProject -c Release -m:1 -o (Join-Path $root 'perf')
$password = ConvertTo-SecureString ('A7!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
$user = New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
if (-not (Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object { $_.SID -eq $user.SID })) {
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
}
icacls $root /grant "$($name):(OI)(CI)RX" | Out-Null
icacls $results /grant "$($name):(OI)(CI)M" | Out-Null
$credential = [PSCredential]::new("$env:COMPUTERNAME\$name",$password)
$observer = 'DesktopTestStart'
$fixtureObserver = 'FixtureStart'
Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SRDesktopFixture.exe'" -SourceIdentifier $fixtureObserver | Out-Null
Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SessionRecovery.DesktopTest.exe'" -SourceIdentifier $observer | Out-Null
try {
    $worker = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @(
        '-NoLogo','-NoProfile','-NonInteractive','-File','DesktopLabWorker.ps1',$Digest,$InventoryHash)
    $exited = $worker.WaitForExit(1200000)
    $log = Join-Path $results 'stages.txt'
    if (-not (Test-Path -LiteralPath $log)) { throw "No standard-user evidence. Worker exited: $exited." }
    $stages = @(Get-Content -LiteralPath $log)
    $stages | ForEach-Object { Write-Host "Desktop lab: $_" }
    if (-not $exited -or $worker.ExitCode -ne 0 -or $stages[-1] -ne 'complete') { throw 'Incomplete lifecycle.' }
    $observedFixture = @(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
    if ($observedFixture.Count -ne 2) { throw 'Expected only the initial fixture and its single approved return.' }
    $started = @(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
    if ($started.Count -ne 4) { throw "Unexpected number of app launches: $($started.Count)." }
    if ((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest) { throw 'Changed setup.' }
    @('### Native desktop acceptance (disposable user)', '~~~text') + $stages + @('~~~') >> $env:GITHUB_STEP_SUMMARY
    Write-Host "PASS verified native acceptance lifecycle for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build). Owner restore not run."
} finally {
    Unregister-Event -SourceIdentifier $fixtureObserver
    Unregister-Event -SourceIdentifier $observer
}
