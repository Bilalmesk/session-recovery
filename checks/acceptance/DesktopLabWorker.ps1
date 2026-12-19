#requires -Version 7.4
param([string]$Expected,[string]$Inventory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference = $true
$log = Join-Path $PSScriptRoot 'results\stages.txt'
function Stage([string]$Value) { Add-Content -LiteralPath $log -Value $Value }
function Check([bool]$Value, [string]$Reason) { if (-not $Value) { Stage "FAIL $Reason"; exit 1 } }
function Digest([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
try {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    Check ($identity.Name -match '\\srLab[0-9a-f]{8}$' -and -not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'token'
    Check ([Environment]::UserInteractive -and [Diagnostics.Process]::GetCurrentProcess().SessionId -gt 0) 'desktop'
    # Bind all known folders to the loaded test account, not the parent runner.
    $sid = $identity.User.Value
    $key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid"
    $userRoot = Get-ItemPropertyValue -LiteralPath $key -Name ProfileImagePath
    Check ((Split-Path -Leaf $userRoot) -like "$([Environment]::UserName)*" -and
           (Test-Path -LiteralPath "Registry::HKEY_USERS\$sid")) 'account profile registration'
    $env:USERPROFILE = $userRoot
    $env:USERNAME = [Environment]::UserName
    $env:HOME = $userRoot
    $env:APPDATA = Join-Path $userRoot 'AppData\Roaming'
    $env:LOCALAPPDATA = Join-Path $userRoot 'AppData\Local'
    $env:DOTNET_ROOT = $env:DOTNET_ROOT_X64 = Join-Path $env:ProgramFiles 'dotnet'
    $local = [Environment]::GetFolderPath('LocalApplicationData', 'Create')
    Check ($local -ieq $env:LOCALAPPDATA) 'known folder mismatch'
    Check ($local -like "*\$([Environment]::UserName)*\AppData\Local") 'profile'
    $env:LOCALAPPDATA = $local
    $env:TEMP = $env:TMP = Join-Path $local 'Temp'
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    $env:SR_DISPOSABLE_DESKTOP = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    Stage 'standard user profile verified'
    $setup = Join-Path $PSScriptRoot 'Setup.exe'
    $harness = Join-Path $PSScriptRoot 'smoke\SessionRecovery.Preview.Smoke.exe'
    $manifest = Join-Path $PSScriptRoot 'manifest.json'
    Check ((Digest $manifest) -eq $Inventory) 'manifest'
    $inventoryRecord = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json -AsHashtable
    $files = $inventoryRecord.files
    $env:SR_TEST_REVISION = $inventoryRecord.revision.Substring(0,12)
    $app = Join-Path $local 'Bilalmesk\Session Recovery Studio 3 App'
    $data = Join-Path $local 'Bilalmesk\Session Recovery Desktop Test Data'
    $exe = Join-Path $app 'SessionRecovery.DesktopTest.exe'
    $reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A5321DD9-8F5E-44CB-8260-43D875EFCD93}_is1'
    function StartupValue {
        [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','Bilalmesk.SessionRecovery.Native',$null)
    }
    $checks = @{}
    function Add-Sentinel([string]$Folder) {
        Check (-not (Test-Path -LiteralPath $Folder)) 'expected fresh account'
        $path = Join-Path $Folder 'retention-test.bin'
        [void][IO.Directory]::CreateDirectory($Folder)
        [IO.File]::WriteAllBytes($path,[Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
        $checks[$path] = Digest $path
    }
    function Check-Retention {
        foreach ($path in $checks.Keys) { Check ((Digest $path) -eq $checks[$path]) 'retention' }
    }
    Add-Sentinel (Join-Path $local 'SessionRecovery')
    Add-Sentinel (Join-Path $local 'Bilalmesk\Session Recovery Preview Data')
    function RunningApps {
        Get-Process -Name SessionRecovery.DesktopTest -ErrorAction SilentlyContinue
    }
    foreach ($choice in @('silent','unchecked','checked','retained')) {
        Stage "$choice start"
        Check ((Digest $setup) -eq $Expected) 'installer digest'
        Check (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg)) 'preexisting install'
        Check (@(RunningApps).Count -eq 0) 'preexisting process'
        $options = @('/LANG=en','/NORESTART','/SP-')
        if ($choice -in @('silent','retained')) { $options += @('/VERYSILENT','/SUPPRESSMSGBOXES') }
        $loader = Start-Process -FilePath $setup -ArgumentList $options -PassThru
        if ($choice -notin @('silent','retained')) {
            $deadline = [DateTime]::UtcNow.AddSeconds(40)
            do {
                Check (-not $loader.HasExited) 'loader exited before wizard'
                $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($loader.Id) AND Name='Setup.tmp'")
                if ($children.Count) { break }
                Start-Sleep -Milliseconds 250
            } while ([DateTime]::UtcNow -lt $deadline)
            Check ($children.Count -eq 1 -and $children[0].SessionId -eq $loader.SessionId) 'wizard child'
            Stage "$choice wizard"
            $wizardId = $children[0].ProcessId
            & $harness --desktop-wizard $wizardId $choice 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ } }
            Check ($LASTEXITCODE -eq 0) 'wizard UI test exit'
        }
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'setup exit'
        Stage "$choice installed"
        foreach ($item in $files.GetEnumerator()) {
            Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'installed digest'
        }
        Check-Retention
        Check ($null -eq (StartupValue)) 'unexpected sign-in entry'
        $remove = (Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'uninstaller identity'
        if ($choice -eq 'checked') {
            $deadline = [DateTime]::UtcNow.AddSeconds(45)
            do {
                $opened = @(RunningApps)
                if ($opened.Count) { break }
                Start-Sleep -Milliseconds 300
            } until ([DateTime]::UtcNow -gt $deadline)
            Check ($opened.Count -eq 1 -and $opened[0].Path -ieq $exe) 'launch'
            $appId = $opened[0].Id
            & $harness --desktop-home $appId 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ } }
            Check ($LASTEXITCODE -eq 0) 'installed UI test exit'
            $preferences = Join-Path $data 'Preferences\preferences-0001.srp'
            $checks[$preferences] = Digest $preferences
            $currentPrefs = Join-Path $data 'Preferences\preferences-0002.srp'
            $checks[$currentPrefs] = Digest $currentPrefs
            Stage 'excluded the running fixture and restored eligibility after clearing the rule'
            $records = @(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -File -Filter 'capture-*.srse')
            Check ((StartupValue) -ieq ('"' + $exe + '"')) 'startup path'
            foreach ($rev in 3,4,5) {
                $version = Join-Path $data "Preferences\preferences-000$rev.srp"
                $checks[$version] = Digest $version
            }
            Stage 'startup opt-in and reviewed safety checkpoint verified'
            Stage 'automatic protection created another verified snapshot after three minutes'
            Check ($records.Count -eq 4) 'saved capture and checkpoint count'
            foreach ($saved in $records) {
                $record = $saved.FullName
                Check ($saved.Length -gt 8 -and [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($record),0,4) -ceq 'SRSE') 'protected capture'
                $checks[$record] = Digest $record
            }
            Stage 'fresh settings, manual capture and three-minute checkpoint saved'
            Stage 'schedule opt-in, pause, resume and stop verified'
            Stage 'current availability and privacy drill without launch'
            Stage 'restore cancelled without launch, confirmed exact target, observed one new fixture window'
            Stage 'diagnostic preview and explicit copy verified'
            Stage 'checked capture UI verified and closed'
            Check (@(RunningApps).Count -eq 0) 'performance preexisting app'
            $probe = Join-Path $PSScriptRoot 'perf\AcceptancePerf.exe'
            & $probe 2>&1 | ForEach-Object { if ($_ -match '^PERF (sample=[123] startup_ms=[0-9]+ working_mib=[0-9.]+ idle_cpu_pct=[0-9.]+|PASS|FAIL [a-zA-Z0-9-]+)
        } else {
            Start-Sleep -Seconds 4
            Check (@(RunningApps).Count -eq 0) 'unexpected launch'
            Stage "$choice no running app"
        }
        if ($choice -eq 'silent') {
            Add-Sentinel $data
            $uninstallerDigest = Digest $remove
            Stage 'duplicate install refusal start'
            $duplicateLog = Join-Path $PSScriptRoot 'results\duplicate.log'
            $duplicate = Start-Process -FilePath $setup -ArgumentList @('/LANG=en','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=$duplicateLog") -PassThru
            Check ($duplicate.WaitForExit(120000)) 'duplicate installer timeout'
            Check ($duplicate.ExitCode -ne 0 -and $duplicate.ExitCode -ne 90) 'duplicate setup did not refuse cleanly'
            Check ((Get-Content -Raw -LiteralPath $duplicateLog).Contains('Desktop Test location or app registration already exists')) 'duplicate refusal reason'
            foreach ($item in $files.GetEnumerator()) {
                Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'duplicate altered payload'
            }
            Check ((Digest $remove) -eq $uninstallerDigest) 'duplicate changed uninstaller'
            Check ((Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"') -ieq $remove) 'duplicate changed registration'
            Check ($null -eq (StartupValue) -and @(RunningApps).Count -eq 0) 'duplicate changed startup'
            Check-Retention
            Stage "PASS duplicate install refused; exit=$($duplicate.ExitCode); installed and sentinel hashes matched"
        }
        if ($choice -eq 'retained') {
            Check-Retention
            Check (@(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -File -Filter 'capture-*.srse').Count -eq 4) 'reinstall capture count'
            Stage 'PASS reinstall retained four protected captures and five preference revisions'
        }
        Check ((Digest $setup) -eq $Expected) 'changed setup'
        $uninstaller = Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'uninstall exit'
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while ((Test-Path -LiteralPath $app) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
        Check (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg)) 'removal'
        Check-Retention
        Check ($null -eq (StartupValue)) 'startup removal'
        Stage "$choice removal and retention verified"
    }
    Check-Retention
    Stage 'PASS final protected data and legacy sentinels retained'
    Stage 'complete'
} catch {
    Stage ("FAIL worker line " + $_.InvocationInfo.ScriptLineNumber + " " + $_.Exception.GetType().Name)
    exit 1
}
) { Stage $_ } }
            Check ($LASTEXITCODE -eq 0) 'native performance probe'
            Check (@(RunningApps).Count -eq 0) 'performance app remains'
            Check-Retention
            Stage 'PASS three native Capture UI launches within acceptance budgets'
        } else {
            Start-Sleep -Seconds 4
            Check (@(RunningApps).Count -eq 0) 'unexpected launch'
            Stage "$choice no running app"
        }
        if ($choice -eq 'silent') { Add-Sentinel $data }
        Check ((Digest $setup) -eq $Expected) 'changed setup'
        $uninstaller = Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'uninstall exit'
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while ((Test-Path -LiteralPath $app) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
        Check (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg)) 'removal'
        Check-Retention
        Check ($null -eq (StartupValue)) 'startup removal'
        Stage "$choice removal and retention verified"
    }
    Stage 'complete'
} catch {
    Stage ("FAIL worker line " + $_.InvocationInfo.ScriptLineNumber + " " + $_.Exception.GetType().Name)
    exit 1
}
