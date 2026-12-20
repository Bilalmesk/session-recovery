#requires -Version 7.4
param([string]$Installer,[string]$Digest,[string]$Inventory,[string]$InventoryHash)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'pull_request' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_JOB -cne 'desktop-lab' -or $env:GITHUB_REF -cnotmatch '^refs/pull/[1-9][0-9]*/merge$' -or
    $env:GITHUB_HEAD_REF -cnotin @('codex/native-desktop-checks','codex/desktop-checkpoints','codex/desktop-privacy','codex/desktop-observation','codex/native-protection') -or $env:GITHUB_BASE_REF -cne 'main' -or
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
$project = Join-Path $PSScriptRoot '../SessionRecovery.Preview.Smoke'
dotnet restore $project --locked-mode
dotnet publish $project --no-restore -c Release -m:1 -o (Join-Path $root 'smoke')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDesktopFixture.exe')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRUndoFixture.exe')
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
    $exited = $worker.WaitForExit(840000)
    $log = Join-Path $results 'stages.txt'
    if (-not (Test-Path -LiteralPath $log)) { throw "No standard-user evidence. Worker exited: $exited." }
    $stages = @(Get-Content -LiteralPath $log)
    $stages | ForEach-Object { Write-Host "Desktop lab: $_" }
    if (-not $exited -or $worker.ExitCode -ne 0 -or $stages[-1] -ne 'complete') { throw 'Incomplete lifecycle.' }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'PublisherApps') {
        if (@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue).Count -ne 1 -or
            (Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest -or
            !($stages -match '^W02 PublisherVerified [23]) { throw 'Incomplete publisher replay.' }
        Write-Host "Verified publisher app lifecycle for SHA256=$Digest"
        return
    }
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
}
) -or !($stages -match '^W02 PublisherRepeated [23]) { throw 'Incomplete publisher replay.' }
        Write-Host "Verified publisher app lifecycle for SHA256=$Digest"
        return
    }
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
}
)) { throw 'Incomplete publisher replay.' }
        Write-Host "Verified publisher app lifecycle for SHA256=$Digest"
        return
    }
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
}
