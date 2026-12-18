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
    $app = Join-Path $local 'Bilalmesk\Session Recovery Desktop Test App'
    $data = Join-Path $local 'Bilalmesk\Session Recovery Desktop Test Data'
    $exe = Join-Path $app 'SessionRecovery.DesktopTest.exe'
    $reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{873A72F5-7B45-4129-B040-EF8D41952091}_is1'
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
    foreach ($choice in @('silent','unchecked','checked')) {
        Stage "$choice start"
        Check ((Digest $setup) -eq $Expected) 'installer digest'
        Check (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg)) 'preexisting install'
        Check (@(RunningApps).Count -eq 0) 'preexisting process'
        $options = @('/LANG=en','/NORESTART','/SP-')
        if ($choice -eq 'silent') { $options += @('/VERYSILENT','/SUPPRESSMSGBOXES') }
        $loader = Start-Process -FilePath $setup -ArgumentList $options -PassThru
        if ($choice -ne 'silent') {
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
            & $harness --desktop-wizard $wizardId $choice 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+
        }
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'setup exit'
        Stage "$choice installed"
        foreach ($item in $files.GetEnumerator()) {
            Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'installed digest'
        }
        Check-Retention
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
            & $harness --desktop-home $appId 2>&1 | Out-Null
            Stage 'diagnostic preview and explicit copy verified'
            Stage 'checked capture UI verified and closed'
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
        Stage "$choice removal and retention verified"
    }
    Stage 'complete'
} catch {
    Stage ("FAIL worker line " + $_.InvocationInfo.ScriptLineNumber + " " + $_.Exception.GetType().Name)
    exit 1
}
) { Stage $_ } }
        }
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'setup exit'
        Stage "$choice installed"
        foreach ($item in $files.GetEnumerator()) {
            Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'installed digest'
        }
        Check-Retention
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
            & $harness --desktop-home $appId 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+
            Stage 'diagnostic preview and explicit copy verified'
            Stage 'checked capture UI verified and closed'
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
        Stage "$choice removal and retention verified"
    }
    Stage 'complete'
} catch {
    Stage ("FAIL worker line " + $_.InvocationInfo.ScriptLineNumber + " " + $_.Exception.GetType().Name)
    exit 1
}
) { Stage $_ } }
            Stage 'diagnostic preview and explicit copy verified'
            Stage 'checked capture UI verified and closed'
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
        Stage "$choice removal and retention verified"
    }
    Stage 'complete'
} catch {
    Stage ("FAIL worker line " + $_.InvocationInfo.ScriptLineNumber + " " + $_.Exception.GetType().Name)
    exit 1
}
