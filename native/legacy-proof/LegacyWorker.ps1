#requires -Version 7.4
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference=$true
$log=Join-Path $PSScriptRoot 'results\stages.txt'
function Stage([string]$value){Add-Content -LiteralPath $log -Value $value}
function Check([bool]$ok,[int]$stage){if(!$ok){throw "W08 Failure $stage"}}
function RunOwned([string]$file,[string[]]$arguments,[string]$name,[int]$limit){
    $out=Join-Path $PSScriptRoot "results\$name.txt"
    $err=Join-Path $PSScriptRoot "results\$name.err"
    $params=@{FilePath=$file; WorkingDirectory=$PSScriptRoot; PassThru=$true; RedirectStandardOutput=$out; RedirectStandardError=$err}
    if(@($arguments).Count -gt 0){$params.ArgumentList=$arguments}
    $p=Start-Process @params
    $done=$p.WaitForExit($limit)
    if(!$done){Stop-Process -Id $p.Id -Force}
    if(Test-Path -LiteralPath $out){Get-Content -LiteralPath $out | ForEach-Object {if($_ -cmatch '^W08 [A-Za-z]+ [0-9]+( [0-9]+)?$' -or $_ -cmatch '^W08 (Unexpected|WorkerUnexpected) [A-Za-z]+( [0-9]+)?$'){Stage $_}}}
    Check ($done -and $p.ExitCode -eq 0) 30
}
try{
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    Check ($identity.Name -cmatch '\\srLab[0-9a-f]{8}$' -and !$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 21
    Check ([Environment]::UserInteractive -and [Diagnostics.Process]::GetCurrentProcess().SessionId -gt 0) 22
    $sid=$identity.User.Value
    $userRoot=Get-ItemPropertyValue -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -Name ProfileImagePath
    Check ((Split-Path -Leaf $userRoot) -like "$([Environment]::UserName)*" -and (Test-Path -LiteralPath "Registry::HKEY_USERS\$sid")) 23
    $env:USERPROFILE=$env:HOME=$userRoot
    $env:USERNAME=[Environment]::UserName
    $env:APPDATA=Join-Path $userRoot 'AppData\Roaming'
    $env:LOCALAPPDATA=Join-Path $userRoot 'AppData\Local'
    Check ([Environment]::GetFolderPath('LocalApplicationData','Create') -ieq $env:LOCALAPPDATA) 24
    $env:TEMP=$env:TMP=Join-Path $env:LOCALAPPDATA 'Temp'
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    $env:SR_DISPOSABLE_DESKTOP='1'
    $env:DOTNET_ROOT=$env:DOTNET_ROOT_X64=Join-Path $env:ProgramFiles 'dotnet'
    Check (!(Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'SessionRecovery'))) 25
    Stage 'W08 StandardUser 1'
    Check (!(Test-Path -LiteralPath 'HKCU:\Software\SessionRecovery')) 26
    Check (!(Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Bilalmesk\Session Recovery Studio 5.3 Data'))) 26
    $zip=Join-Path $PSScriptRoot 'SessionRecovery-4.0.1-portable.zip'
    $expected=(([string](Get-Content -LiteralPath "$zip.sha256" -Raw)) -split '\s+')[0]
    Check ($expected -cmatch '^[A-Fa-f0-9]{64}$' -and (Get-FileHash -LiteralPath $zip).Hash -ieq $expected) 27
    $env:SR_PORTABLE_ROOT=Join-Path $env:TEMP 'owned portable fixture'
    Check (!(Test-Path -LiteralPath $env:SR_PORTABLE_ROOT)) 28
    Expand-Archive -LiteralPath $zip -DestinationPath $env:SR_PORTABLE_ROOT
    $launcher=Join-Path $env:SR_PORTABLE_ROOT 'SessionRecovery.exe'
    Check ((Get-Item -LiteralPath $launcher).VersionInfo.FileVersion -like '4.0.1*') 29
    Remove-Item Env:SESSIONRECOVERY_HOME -ErrorAction SilentlyContinue
    Stage 'W08 PackagedChecksum 1'
    RunOwned (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') @('-NoLogo','-NoProfile','-NonInteractive','-STA','-ExecutionPolicy','Bypass','-File','CaptureOld.ps1') 'capture' 600000
    Stage 'W08 Complete 1'
} catch {
    if($_.Exception.Message -cmatch '^W08 Failure [0-9]+$'){Stage $_.Exception.Message}
    else {Stage ('W08 WorkerUnexpected '+$_.Exception.GetType().Name+' '+$_.InvocationInfo.ScriptLineNumber)}
    exit 1
}
 -or $_ -cmatch '^W08 (Unexpected|CaptureUnexpected) [A-Za-z]+( [0-9]+)?$'){Stage $_}}}
    Check ($done -and $p.ExitCode -eq 0) 30
}
try{
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    Check ($identity.Name -cmatch '\\srLab[0-9a-f]{8}$' -and !$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 21
    Check ([Environment]::UserInteractive -and [Diagnostics.Process]::GetCurrentProcess().SessionId -gt 0) 22
    $sid=$identity.User.Value
    $userRoot=Get-ItemPropertyValue -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -Name ProfileImagePath
    Check ((Split-Path -Leaf $userRoot) -like "$([Environment]::UserName)*" -and (Test-Path -LiteralPath "Registry::HKEY_USERS\$sid")) 23
    $env:USERPROFILE=$env:HOME=$userRoot
    $env:USERNAME=[Environment]::UserName
    $env:APPDATA=Join-Path $userRoot 'AppData\Roaming'
    $env:LOCALAPPDATA=Join-Path $userRoot 'AppData\Local'
    Check ([Environment]::GetFolderPath('LocalApplicationData','Create') -ieq $env:LOCALAPPDATA) 24
    $env:TEMP=$env:TMP=Join-Path $env:LOCALAPPDATA 'Temp'
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    $env:SR_DISPOSABLE_DESKTOP='1'
    $env:DOTNET_ROOT=$env:DOTNET_ROOT_X64=Join-Path $env:ProgramFiles 'dotnet'
    Check (!(Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'SessionRecovery'))) 25
    Stage 'W08 StandardUser 1'
    Check (!(Test-Path -LiteralPath 'HKCU:\Software\SessionRecovery')) 26
    Check (!(Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Bilalmesk\Session Recovery Studio 5.3 Data'))) 26
    $zip=Join-Path $PSScriptRoot 'SessionRecovery-4.0.1-portable.zip'
    $expected=(([string](Get-Content -LiteralPath "$zip.sha256" -Raw)) -split '\s+')[0]
    Check ($expected -cmatch '^[A-Fa-f0-9]{64}$' -and (Get-FileHash -LiteralPath $zip).Hash -ieq $expected) 27
    $env:SR_PORTABLE_ROOT=Join-Path $env:TEMP 'owned portable fixture'
    Check (!(Test-Path -LiteralPath $env:SR_PORTABLE_ROOT)) 28
    Expand-Archive -LiteralPath $zip -DestinationPath $env:SR_PORTABLE_ROOT
    $launcher=Join-Path $env:SR_PORTABLE_ROOT 'SessionRecovery.exe'
    Check ((Get-Item -LiteralPath $launcher).VersionInfo.FileVersion -like '4.0.1*') 29
    Remove-Item Env:SESSIONRECOVERY_HOME -ErrorAction SilentlyContinue
    Stage 'W08 PackagedChecksum 1'
    RunOwned (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') @('-NoLogo','-NoProfile','-NonInteractive','-STA','-ExecutionPolicy','Bypass','-File','CaptureOld.ps1') 'capture' 600000
    Stage 'W08 Complete 1'
} catch {
    if($_.Exception.Message -cmatch '^W08 Failure [0-9]+$'){Stage $_.Exception.Message}
    else {Stage ('W08 WorkerUnexpected '+$_.Exception.GetType().Name+' '+$_.InvocationInfo.ScriptLineNumber)}
    exit 1
}
