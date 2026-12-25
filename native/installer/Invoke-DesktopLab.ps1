#requires -Version 7.4
param([string]$Installer,[string]$Digest,[string]$Inventory,[string]$InventoryHash)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'pull_request' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_JOB -cne 'desktop-lab' -or $env:GITHUB_REF -cnotmatch '^refs/pull/[1-9][0-9]*/merge$' -or
    ($env:GITHUB_HEAD_REF -cnotin @('codex/native-desktop-checks','codex/desktop-checkpoints','codex/desktop-privacy','codex/desktop-observation','codex/native-protection','dot/session-recovery-layout-evidence','dot/session-recovery-thumbnail-evidence') -and
     -not ($env:GITHUB_HEAD_REF -ceq 'dot/background-tray-pause' -and $env:GITHUB_REF -ceq 'refs/pull/49/merge')) -or $env:GITHUB_BASE_REF -cne 'main' -or
    $env:GITHUB_WORKFLOW_REF -ine "Bilalmesk/session-recovery/.github/workflows/desktop-lab.yml@$env:GITHUB_REF" -or
    $env:GITHUB_SHA -cne (git rev-parse HEAD)) { throw 'Requires the exact hosted lab job.' }
if ($Digest -notmatch '^[0-9a-f]{64}$' -or (Get-FileHash -LiteralPath $Installer).Hash -ine $Digest) { throw 'Installer changed.' }
$name = 'srLab' + [guid]::NewGuid().ToString('N').Substring(0,8)
$root = Join-Path $env:ProgramData $name
$results = Join-Path $root 'results'
if (Test-Path -LiteralPath $root) { throw 'Unexpected lab directory.' }
$null = New-Item -Path $results -ItemType Directory
Copy-Item -LiteralPath $Installer -Destination (Join-Path $root 'Setup.exe')
Copy-Item -LiteralPath $Inventory -Destination (Join-Path $root 'manifest.json')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'DesktopLabWorker.ps1') -Destination $root
$scenario=(Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim()
$protectionLane=$env:GITHUB_HEAD_REF -ceq 'dot/background-tray-pause' -and $env:GITHUB_REF -ceq 'refs/pull/49/merge'
if (($scenario -ceq 'ProtectionLifecycle') -ne $protectionLane) { throw 'Unexpected background protection scenario.' }
if($protectionLane) {
    # Copy only the validated event scope; the standard user has read-only access
    # to the supervisor root after ACLs are installed below.
    $scope=@{GITHUB_ACTIONS=$env:GITHUB_ACTIONS; RUNNER_ENVIRONMENT=$env:RUNNER_ENVIRONMENT;
        GITHUB_REPOSITORY=$env:GITHUB_REPOSITORY; GITHUB_EVENT_NAME=$env:GITHUB_EVENT_NAME;
        GITHUB_JOB=$env:GITHUB_JOB; GITHUB_REF=$env:GITHUB_REF; GITHUB_HEAD_REF=$env:GITHUB_HEAD_REF;
        GITHUB_WORKFLOW_REF=$env:GITHUB_WORKFLOW_REF; revision=$env:GITHUB_SHA; setup=$Digest; inventory=$InventoryHash}
    $scope | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $root 'protection-scope.json') -Encoding ascii
    $project = Join-Path $PSScriptRoot '../SessionRecovery.Contracts'
    dotnet restore $project --locked-mode
    dotnet publish $project --no-restore -c Release -m:1 -o (Join-Path $root 'contracts')
} else {
    $project = Join-Path $PSScriptRoot '../SessionRecovery.Preview.Smoke'
    dotnet restore $project --locked-mode
    dotnet publish $project --no-restore -c Release -m:1 -o (Join-Path $root 'smoke')
    Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDesktopFixture.exe')
    Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRUndoFixture.exe')
}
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
$protectionObserver='ProtectionWorkerStart'
Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SRDesktopFixture.exe'" -SourceIdentifier $fixtureObserver | Out-Null
Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SessionRecovery.DesktopTest.exe'" -SourceIdentifier $observer | Out-Null
if($protectionLane){Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SessionRecovery.Protection.exe'" -SourceIdentifier $protectionObserver | Out-Null}
try {
    $worker = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @(
        '-NoLogo','-NoProfile','-NonInteractive','-File','DesktopLabWorker.ps1',$Digest,$InventoryHash)
    $exited = $worker.WaitForExit(840000)
    $log = Join-Path $results 'stages.txt'
    if (-not (Test-Path -LiteralPath $log)) { throw "No standard-user evidence. Worker exited: $exited." }
    $stages = @(Get-Content -LiteralPath $log)
    $stages | ForEach-Object { Write-Host "Desktop lab: $_" }
    if ($protectionLane -and $stages -ccontains 'W03 NativeIconExtracted 0') { throw 'Installed worker icon extraction failed.' }
    if ($protectionLane -and $stages -ccontains 'W03 MenuEnvironmentUnavailable 1') { throw 'Disposable test account lacks a verified owned notification area; native tray gate remains open.' }
    if (-not $exited -or $worker.ExitCode -ne 0 -or $stages[-1] -ne 'complete') { throw 'Incomplete lifecycle.' }
    if($protectionLane) {
        $started=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $fixtures=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $protection=@(Get-Event -SourceIdentifier $protectionObserver -ErrorAction SilentlyContinue)
        $probeId=[int](Get-Content -LiteralPath (Join-Path $results 'protection-contract.pid') -Raw)
        if($started.Count -ne 0 -or $fixtures.Count -ne 0 -or $protection.Count -ne 4 -or $probeId -le 0) {throw 'Unexpected independent background or Studio launch count.'}
        foreach($start in $protection){if($start.SourceEventArgs.NewEvent.ParentProcessID -ne $probeId){throw 'Unexpected background process parent.'}}
        foreach($stage in @('W03 TrayMenuPauseSaved 1','W03 TrayMenuResumeAfterRestart 1','W03 RunningOptOutCleared 1','W03 OptOutArmed 1','W03 OptOutCleared 1','W03 ForcedArmed 1','W03 ForcedMarkerRetained 1','W03 NoDesktopCapture 1','background uninstall and preference retention verified')) {
            if($stages -cnotcontains $stage){throw 'Missing exact protection lifecycle evidence.'}
        }
        foreach($stage in 'W03 NativeIconExtracted 1','W03 ShellPresent 1','W03 ShellSameSession 1','W03 ShellTokenReadable 1','W03 ShellSameUser 1','W03 TaskbarSameShell 1','W03 MenuEnvironmentUnavailable 0') {
            if($stages -cnotcontains $stage){throw 'Missing exact notification-area prerequisites.'}
        }
        foreach($phase in 'MenuArmed','MenuInitialState','MenuWindow','MenuCallback','MenuPopup','MenuAccessible','MenuShape','MenuInvoked','MenuPersisted') {
            if (@($stages -ceq "W03 $phase 1").Count -ne 2 -or $stages -ccontains "W03 $phase 0") {throw 'Incomplete native menu phase.'}
        }
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        Write-Host "Verified four independent background launches, no Studio launch and protected lifecycle for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -cin @('StudioLayout','StudioThumbnails')) {
        $started=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $expectedIds=@(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
        $fixtureStarts=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $fixtureExpected=if($scenario -ceq 'StudioLayout'){2}else{1}
        if($started.Count -ne 1 -or $expectedIds.Count -ne 1 -or $fixtureStarts.Count -ne $fixtureExpected) {
            throw 'Unexpected independent Studio or owned fixture launch count.'
        }
        $trace=$started[0].SourceEventArgs.NewEvent
        if($trace.ProcessID -ne [int]$expectedIds[0] -or $trace.ParentProcessID -ne $worker.Id) {
            throw 'Independent Studio launch did not match the standard-user worker.'
        }
        $required=if($scenario -ceq 'StudioLayout') {
            @('W02 LayoutFittedMaximized 1')
        } else {
            @('W02 ThumbnailOff 1','W02 ThumbnailExcluded 1','W02 ThumbnailManualColors 1','W02 ThumbnailPeriodic 1',
              'W02 ThumbnailToggleRetention 1','W02 ThumbnailReportPrivacy 1','W02 ThumbnailBrowserRuntimeVerified 1','W02 ThumbnailBrowser 1')
        }
        foreach($stage in $required){if($stages -cnotcontains $stage){throw 'Missing exact scenario evidence.'}}
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        Write-Host "Verified $scenario independent launches and installed lifecycle for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -ceq 'PublisherApps') {
        if (@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue).Count -ne 1 -or
            (Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest -or
            !($stages -match '^W02 PublisherVerified 2$') -or !($stages -match '^W02 PublisherRepeated 2$')) { throw 'Incomplete publisher replay.' }
        Write-Host "Verified publisher app lifecycle for SHA256=$Digest"
        return
    }
    if($scenario -ceq 'Chromium' -and $env:GITHUB_HEAD_REF -cin @('dot/session-recovery-layout-evidence','dot/session-recovery-thumbnail-evidence') -and
       $stages -cnotcontains 'W02 LayoutNormalVerified 1') { throw 'Missing exact normal layout evidence.' }
    $observedFixture = @(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
    if ($observedFixture.Count -ne 2) { throw 'Expected only the initial fixture and its single approved return.' }
    $started = @(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
    $expectedIds = @(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
    if ($started.Count -ne 3 -or $expectedIds.Count -ne 3) { throw "Unexpected number of app launches: $($started.Count)." }
    for ($index=0; $index -lt 3; $index++) {
        $trace = $started[$index].SourceEventArgs.NewEvent
        if ($trace.ProcessID -ne [int]$expectedIds[$index]) { throw "Unexpected Studio launch at index $index." }
        if ($index -gt 0 -and $trace.ParentProcessID -ne $worker.Id) { throw 'Unexpected sign-in parent.' }
    }
    Write-Host 'Matched one installer launch and two explicit sign-in starts to independent process events.'
    if ((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest) { throw 'Changed setup.' }
    Write-Host "Verified lifecycle for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build). Owner restore not run."
} finally {
    Unregister-Event -SourceIdentifier $fixtureObserver
    Unregister-Event -SourceIdentifier $observer
    if($protectionLane){Unregister-Event -SourceIdentifier $protectionObserver}
}
