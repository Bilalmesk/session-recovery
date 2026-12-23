#requires -Version 7.4
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference=$true
$log=Join-Path $PSScriptRoot 'results\stages.txt'
function Stage([string]$value){Add-Content -LiteralPath $log -Value $value}
function Check([bool]$ok,[int]$stage){if(!$ok){throw "W03 Failure $stage"}}
function RunOwned([string]$file,[string[]]$arguments,[string]$name,[int]$limit){
    $out=Join-Path $PSScriptRoot "results\$name.txt"
    $err=Join-Path $PSScriptRoot "results\$name.err"
    $params=@{FilePath=$file; WorkingDirectory=$PSScriptRoot; PassThru=$true; RedirectStandardOutput=$out; RedirectStandardError=$err}
    if(@($arguments).Count -gt 0){$params.ArgumentList=$arguments}
    $p=Start-Process @params
    $done=$p.WaitForExit($limit)
    if(!$done){Stop-Process -Id $p.Id -Force}
    if(Test-Path -LiteralPath $out){Get-Content -LiteralPath $out | ForEach-Object {if($_ -cmatch '^W03 [A-Za-z]+ [0-9]+$' -or $_ -cmatch '^W03 (Unexpected|CaptureUnexpected) [A-Za-z]+$'){Stage $_}}}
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
    Stage 'W03 StandardUser 1'
    # Read-only policy evidence. Never change MSI policy or elevate this user.
    foreach($hive in @('HKLM','HKCU')){
        $value=Get-ItemPropertyValue -LiteralPath "${hive}:\Software\Policies\Microsoft\Windows\Installer" -Name DisableMSI -ErrorAction SilentlyContinue
        if($null -eq $value){Stage "W03 ${hive}MSIPolicyAbsent 1"}
        elseif([string]$value -cmatch '^[0-9]{1,4}$'){Stage "W03 ${hive}MSIPolicy $value"}
    }
    $msi=Join-Path $PSScriptRoot 'SessionRecovery-4.0.1.msi'
    Check ((Get-FileHash -LiteralPath $msi).Hash -ieq '1bc2e592b83d8ee60450b4d0bdb1db655329f4af60801acc94739c6d892852ae') 26
    # Copy the verified MSI to the disposable user's own temporary folder;
    # MSI service access to the parent lab directory is no longer a variable.
    $userMsi=Join-Path $env:TEMP 'SessionRecovery-4.0.1.msi'
    Copy-Item -LiteralPath $msi -Destination $userMsi
    Check ((Get-FileHash -LiteralPath $userMsi).Hash -ieq '1bc2e592b83d8ee60450b4d0bdb1db655329f4af60801acc94739c6d892852ae') 26
    $verboseLog=Join-Path $PSScriptRoot 'results\old-msi.log'
    $installer=Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList @('/i',('"' + $userMsi + '"'),'/qn','/norestart','/l*v',('"' + $verboseLog + '"')) -PassThru
    $installed=$installer.WaitForExit(120000)
    if(!$installed){Stage 'W03 OldMSITimeout 1'; Stop-Process -Id $installer.Id -Force}
    else {Stage "W03 OldMSIExit $($installer.ExitCode)"}
    if(Test-Path -LiteralPath $verboseLog){
        # Expose fixed numeric MSI error codes and action names only, never
        # the verbose log's registry data, file paths or arbitrary strings.
        Get-Content -LiteralPath $verboseLog | ForEach-Object {
            if($_ -match '\bError ([0-9]{4})\.'){ Stage "W03 OldMSIError $($Matches[1])" }
            if($_ -match 'Action ended [0-9:]+: ([A-Za-z0-9_]+)\. Return value 3\.'){
                Stage "W03 MSIAction $($Matches[1])"
            }
        }
    }
    Check ($installed -and $installer.ExitCode -eq 0) 27
    Stage 'W03 OldMSIInstalled 1'
    RunOwned (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File','CaptureOld.ps1') 'capture' 180000
    RunOwned -file (Join-Path $PSScriptRoot 'probe\SessionRecovery.LegacyProbe.exe') -arguments @() -name 'import' -limit 120000
    Stage 'W03 Complete 1'
} catch {
    if($_.Exception.Message -cmatch '^W03 Failure [0-9]+$'){Stage $_.Exception.Message}
    else {Stage ('W03 WorkerUnexpected '+$_.Exception.GetType().Name+' '+$_.InvocationInfo.ScriptLineNumber)}
    exit 1
}
