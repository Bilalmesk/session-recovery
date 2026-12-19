#requires -Version 7.4
<#
.SYNOPSIS
  Local, disposable Windows acceptance test for Session Recovery Studio PR #29.
.DESCRIPTION
  Default is a no-write plan. -Run requires an interactive, clean, non-admin
  local srLabXXXXXXXX account on a disposable Windows x64 VM, and trusted
  installer + payload inventory hashes. Never run on a personal account.
  No release, Winget, real profile, forced process termination or cleanup.
  Every removal and potentially conflicting operation requires typed approval.
.EXAMPLE
  pwsh -NoProfile -File .\SessionRecovery-Acceptance.ps1
.EXAMPLE
  pwsh -NoProfile -File .\SessionRecovery-Acceptance.ps1 -Run -LabUser srLab12ab34cd -SourceCheckout C:\Lab\session-recovery -Installer C:\Lab\SessionRecovery-DesktopTest-Setup.exe -InstallerSha256 <sha256> -Inventory C:\Lab\payload-inventory.json -InventorySha256 <sha256>
#>
[CmdletBinding()]
param(
    [switch]$Run,
    [string]$LabUser,
    [string]$SourceCheckout,
    [string]$Installer,
    [string]$InstallerSha256,
    [string]$Inventory,
    [string]$InventorySha256,
    [string]$BraveArchive,
    [ValidateRange(5,120)][int]$StartupLimitSeconds = 20,
    [ValidateRange(100,4096)][int]$WorkingSetLimitMiB = 750,
    [ValidateRange(1,100)][int]$IdleCpuLimitPercent = 15,
    [ValidateRange(1,10)][int]$LaunchSamples = 3
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$revision = '93cc2ffccec6122066e8288d8d25221f9a6bff50'
$merged = '8a7673efe44f8aa4415d73e5e9759e7106ddb7c4'
$ciMerge = '13d863e07f2707d0c6e71ceedd700dbb4b8ed1e7'
$tree = '572e8014dfe733f25adcf344702a78967f3ea467'
$allowedRevisions = @($revision,$merged,$ciMerge)
$braveHash = '2de16e60f531ef9179bb465809e444cfc97047dd220ec19767303233d607d4d0'
$browserCases = @('brave-native','brave','chrome-native','msedge-native','chromium-native','chromium','chrome','msedge','firefox')
$stages = @('Safety and provenance','Build test harnesses','Seed synthetic retention data',
    'Silent install','Duplicate install refused','Removal before reinstall','Unchecked Finish',
    'Removal before checked Finish','Checked Finish','Studio capture, restore and privacy',
    'Native UI performance','Removal after captures','Reinstall and retained captures','Browser fixture setup') +
    @($browserCases | ForEach-Object { "Browser: $_" }) +
    @('Connector and browser isolation','Final uninstall','Final retention')
$results = [Collections.Generic.List[object]]::new()
$metrics = [Collections.Generic.List[object]]::new()
$script:root = $null
$script:runnable = $false
$script:complete = $false
$script:uninstallerDigest = $null

if (-not $Run) {
    Write-Host 'PLAN ONLY — nothing installed, executed, downloaded or changed.' -ForegroundColor Cyan
    Write-Host "PR #29 head $revision; merged $merged; reviewed tree $tree"
    Write-Host 'Use a clean, disposable Windows 10/11 x64 VM and an interactive local standard account named srLab + eight lowercase hexadecimal characters.'
    Write-Host 'Supply a verified native Setup EXE, independently recorded EXE and inventory SHA256 hashes, and a Git checkout of the reviewed tree. See accompanying guide.'
    foreach ($stage in $stages) { Write-Host "  WOULD TEST: $stage" }
    Write-Host 'All uninstall / conflicting install / connector operations require typed confirmation. No account or profile is created or removed.'
    exit 0
}

function Require([bool]$Condition,[string]$Reason) {
    if (-not $Condition) { throw [InvalidOperationException]::new($Reason) }
}
function Approve([string]$Action,[string]$Token) {
    Write-Host "" 
    Write-Host $Action -ForegroundColor Yellow
    $reply = Read-Host "Type exactly $Token to approve; anything else stops the test"
    if ($reply -cne $Token) { throw [OperationCanceledException]::new("Approval declined: $Token. No subsequent operation ran.") }
}
function Digest([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function DirectPath([string]$Path,[switch]$AllowMissing) {
    Require ([IO.Path]::IsPathFullyQualified($Path)) 'Expected absolute local path.'
    $full = [IO.Path]::GetFullPath($Path)
    Require ($full -match '^[A-Za-z]:\\') 'Only a local drive path is allowed.'
    $drive = [IO.Path]::GetPathRoot($full)
    Require ([IO.DriveInfo]::new($drive).DriveType -eq [IO.DriveType]::Fixed) 'Only a fixed disk is allowed.'
    $parts = $full.Substring($drive.Length).TrimEnd('\').Split('\',[StringSplitOptions]::RemoveEmptyEntries)
    $current = $drive
    $chain = @($drive) + @($parts | ForEach-Object { $current = Join-Path $current $_; $current })
    foreach ($part in $chain) {
        try { $item = Get-Item -LiteralPath $part -Force -ErrorAction Stop }
        catch [System.Management.Automation.ItemNotFoundException] {
            if ($AllowMissing) { break }; throw
        }
        Require (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) "Refused reparse point: $part"
    }
    return $full
}
function FreshDirectory([string]$Path) {
    $null = DirectPath $Path -AllowMissing
    Require (-not (Test-Path -LiteralPath $Path)) "Refusing existing directory: $Path"
    [void][IO.Directory]::CreateDirectory($Path)
}
function Record([string]$Name,[string]$Status,[string]$Detail,[double]$Seconds) {
    $results.Add([pscustomobject]@{ Test=$Name; Status=$Status; Seconds=[math]::Round($Seconds,2); Detail=$Detail })
    $color = switch ($Status) { 'PASS' {'Green'} 'FAIL' {'Red'} default {'Yellow'} }
    Write-Host "[$Status] $Name — $Detail" -ForegroundColor $color
}
function Step([string]$Name,[scriptblock]$Action) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "== $Name ==" -ForegroundColor Cyan
    try {
        $detail = & $Action
        Record $Name 'PASS' (($detail | Out-String).Trim()) $sw.Elapsed.TotalSeconds
    } catch [OperationCanceledException] {
        Record $Name 'SKIP' $_.Exception.Message $sw.Elapsed.TotalSeconds
        throw
    } catch {
        Record $Name 'FAIL' $_.Exception.Message $sw.Elapsed.TotalSeconds
        throw
    }
}
function Start-Owned([string]$File,[string[]]$Arguments,[string]$WorkingDirectory,[hashtable]$Env=@{},[switch]$Capture) {
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $WorkingDirectory
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    foreach ($key in $Env.Keys) { $info.Environment[$key] = [string]$Env[$key] }
    if ($Capture) { $info.RedirectStandardOutput=$true; $info.RedirectStandardError=$true }
    $p = [Diagnostics.Process]::Start($info)
    Require ($null -ne $p) 'Process did not start.'
    return $p
}
function Native([string]$File,[string[]]$Arguments,[string]$WorkingDirectory,[string]$Label,
                [int]$Timeout=300,[hashtable]$Env=@{},[switch]$AllowNonzero) {
    $p = Start-Owned $File $Arguments $WorkingDirectory $Env -Capture
    $out = $p.StandardOutput.ReadToEndAsync()
    $err = $p.StandardError.ReadToEndAsync()
    try {
        Require ($p.WaitForExit($Timeout*1000)) "$Label timed out (PID $($p.Id)). Close only the owned fixture manually; no process was killed."
        Require ([Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($out,$err),10000)) "$Label child output did not finish; no process was killed."
        $stdout = $out.GetAwaiter().GetResult()
        $stderr = $err.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $root "$Label.stdout.log"),$stdout)
        [IO.File]::WriteAllText((Join-Path $root "$Label.stderr.log"),$stderr)
        $code = $p.ExitCode
        if (-not $AllowNonzero) { Require ($code -eq 0) "$Label exited $code. See its logs." }
        return [pscustomobject]@{ Code=$code; Text=$stdout; ErrorText=$stderr }
    } finally { $p.Dispose() }
}
function GitValue([string[]]$Arguments) {
    $lines = @(& $git -C $source @Arguments)
    Require ($LASTEXITCODE -eq 0 -and $lines.Count -eq 1) 'Git inspection failed.'
    return ([string]$lines[0]).Trim()
}
function StartupValue {
    [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','Bilalmesk.SessionRecovery.Native',$null)
}
function HostValue([string]$Vendor) {
    [Microsoft.Win32.Registry]::GetValue("HKEY_CURRENT_USER\Software\$Vendor\NativeMessagingHosts\com.bilalmesk.session_recovery_studio",'',$null)
}
function NoConnector {
    foreach ($vendor in $vendors) { Require ($null -eq (HostValue $vendor)) "Unexpected native messaging registration for $vendor." }
}
function NoApp {
    Require (@(Get-Process -Name 'SessionRecovery.DesktopTest' -ErrorAction SilentlyContinue).Count -eq 0) 'A Studio process already exists. Close it yourself and stop.'
}
function NoBrowsers {
    $names = @('brave','chrome','msedge','chromium','firefox','vivaldi','opera','headless_shell')
    $until=[DateTime]::UtcNow.AddSeconds(8)
    while (@(Get-Process -Name $names -ErrorAction SilentlyContinue).Count -gt 0 -and [DateTime]::UtcNow -lt $until) {
        Start-Sleep -Milliseconds 250
    }
    Require (@(Get-Process -Name @('brave','chrome','msedge','chromium','firefox','vivaldi','opera','headless_shell') -ErrorAction SilentlyContinue).Count -eq 0) 'A browser is already running. Do not close personal browsers: use a fresh disposable VM.'
}
function DefaultProfilesAbsent {
    foreach ($folder in $browserRoots) {
        $null = DirectPath $folder -AllowMissing
        Require (-not (Test-Path -LiteralPath $folder)) "Default browser profile present: $folder. Stop without deleting it."
    }
}
function NoInstall {
    Require (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg64) -and -not (Test-Path -LiteralPath $reg32)) 'Existing Desktop Test installation or registration. Refusing to touch it.'
}
function AssertPackage {
    $null = DirectPath $app
    foreach ($name in $manifest.files.Keys) {
        $path = Join-Path $app ($name.Replace('/','\'))
        $null = DirectPath $path
        Require ((Test-Path -LiteralPath $path -PathType Leaf) -and (Digest $path) -ceq $manifest.files[$name]) "Installed payload mismatch: $name"
    }
    $dll = Join-Path $app 'SessionRecovery.DesktopTest.dll'
    $stamp = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
    Require ($stamp -cmatch ('\+' + [regex]::Escape($manifest.revision) + '$')) 'Installed assembly is not stamped with inventory revision.'
    Require (Test-Path -LiteralPath $reg64) 'Missing exact per-user x64 uninstall registration.'
    Require ((Get-ItemPropertyValue -LiteralPath $reg64 -Name 'DisplayName') -ceq 'Session Recovery Studio 3 (C#)') 'Unexpected installed product registration.'
    $registered = (Get-ItemPropertyValue -LiteralPath $reg64 -Name 'UninstallString').Trim('"')
    Require ($registered -ieq $uninstaller) 'Unexpected uninstaller identity.'
    $null = DirectPath $uninstaller
    Require (Test-Path -LiteralPath $uninstaller -PathType Leaf) 'Missing uninstaller.'
}
function CheckRetention {
    foreach ($path in $retention.Keys) {
        $null = DirectPath $path
        Require ((Test-Path -LiteralPath $path -PathType Leaf) -and (Digest $path) -ceq $retention[$path]) "Synthetic retention hash changed: $(Split-Path -Leaf $path)"
    }
}
function Seed([string]$Folder) {
    FreshDirectory $Folder
    $file = Join-Path $Folder 'acceptance-sentinel.bin'
    [IO.File]::WriteAllBytes($file,[Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
    $retention[$file] = Digest $file
}
function CheckInstallerInputs {
    Require ((Digest $setup) -ceq $InstallerSha256.ToLowerInvariant()) 'Installer digest mismatch.'
    Require ((Digest $inventoryFile) -ceq $InventorySha256.ToLowerInvariant()) 'Inventory digest mismatch.'
}
function WaitForExit([Diagnostics.Process]$Process,[int]$Seconds,[string]$Label) {
    Require ($Process.WaitForExit($Seconds*1000)) "$Label timed out (PID $($Process.Id)). No forced termination."
    return $Process.ExitCode
}
function Install([string]$Choice,[string]$Label) {
    NoInstall; NoApp; CheckInstallerInputs; CheckRetention
    $args = @('/LANG=en','/NORESTART','/SP-',('/LOG='+ (Join-Path $root "$Label.inno.log")))
    if ($Choice -eq 'silent') { $args += @('/VERYSILENT','/SUPPRESSMSGBOXES') }
    $loader = Start-Owned $setup $args $root $fixtureEnv
    try {
        if ($Choice -ne 'silent') {
            $until = [DateTime]::UtcNow.AddSeconds(40)
            do {
                Require (-not $loader.HasExited) 'Installer exited before wizard.'
                $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($loader.Id) AND Name='Setup.tmp'")
                if ($children.Count -gt 0) { break }
                Start-Sleep -Milliseconds 250
            } while ([DateTime]::UtcNow -lt $until)
            Require ($children.Count -eq 1 -and $children[0].SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId) 'Could not identify exact wizard child.'
            $null = Native $harness @('--desktop-wizard',[string]$children[0].ProcessId,$Choice) $smoke "$Label-wizard" 360 $fixtureEnv
        }
        Require ((WaitForExit $loader 180 $Label) -eq 0) "$Label returned nonzero."
    } finally { $loader.Dispose() }
    AssertPackage
    $script:uninstallerDigest = Digest $uninstaller
    CheckRetention
    Require ($null -eq (StartupValue)) 'Installer unexpectedly enabled sign-in startup.'
    if ($Choice -ne 'checked') { Start-Sleep -Seconds 4; NoApp }
}
function RemoveInstalled([string]$Label) {
    NoApp; AssertPackage; CheckRetention
    Require ($null -ne $uninstallerDigest -and (Digest $uninstaller) -ceq $uninstallerDigest) 'Uninstaller changed after our installation.'
    Approve "Uninstall ONLY this verified native test installation at $app; keep every synthetic data file. No other installation will be removed." "UNINSTALL-$Label"
    # Recheck inputs and registration immediately before executing.
    NoApp; AssertPackage; CheckRetention
    Require ((Digest $uninstaller) -ceq $uninstallerDigest) 'Uninstaller changed before launch.'
    $p = Start-Owned $uninstaller @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES',('/LOG='+(Join-Path $root "$Label.uninstall.log"))) $app
    try { Require ((WaitForExit $p 120 $Label) -eq 0) 'Uninstaller returned nonzero.' } finally { $p.Dispose() }
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    while ((Test-Path -LiteralPath $app) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 300 }
    NoInstall; CheckRetention
    Require ($null -eq (StartupValue)) 'Studio sign-in registration was not removed.'
    NoConnector
}
function OneStudio {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $apps = @(Get-Process -Name 'SessionRecovery.DesktopTest' -ErrorAction SilentlyContinue)
        if ($apps.Count) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    Require ($apps.Count -eq 1 -and $apps[0].Path -ieq $exe -and $apps[0].SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId) 'Expected exactly one verified installed Studio instance.'
    return $apps[0]
}
function RememberProtectedData {
    $captures = @(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -File -Filter 'capture-*.srse')
    Require ($captures.Count -eq 4) "Expected four protected captures, found $($captures.Count)."
    foreach ($file in $captures) {
        $null = DirectPath $file.FullName
        $stream = [IO.File]::OpenRead($file.FullName)
        try {
            $header = [byte[]]::new(4)
            Require ($stream.Length -gt 8 -and $stream.Read($header,0,4) -eq 4 -and [Text.Encoding]::ASCII.GetString($header) -ceq 'SRSE') 'Expected protected SRSE capture envelope.'
        } finally { $stream.Dispose() }
        $retention[$file.FullName] = Digest $file.FullName
    }
    foreach ($n in 1..5) {
        $file = Join-Path $data ('Preferences\preferences-{0:0000}.srp' -f $n)
        $null = DirectPath $file
        $retention[$file] = Digest $file
    }
}
function ReadyUi([Diagnostics.Process]$P) {
    $P.Refresh()
    if ($P.HasExited -or $P.MainWindowHandle -eq 0 -or -not $P.Responding) { return $false }
    $element = [System.Windows.Automation.AutomationElement]::FromHandle($P.MainWindowHandle)
    if ($element.Current.ProcessId -ne $P.Id) { return $false }
    $scope = [System.Windows.Automation.TreeScope]::Descendants
    $id = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
    $capture = $element.FindFirst($scope,[System.Windows.Automation.PropertyCondition]::new($id,'LocalCaptureStart'))
    $report = $element.FindFirst($scope,[System.Windows.Automation.PropertyCondition]::new($id,'LocalDesktopSupportReport'))
    return ($null -ne $capture -and $capture.Current.IsEnabled -and $null -ne $report -and -not $report.Current.IsOffscreen)
}

try {
    # No file or registry write before all account checks and explicit approval.
    Require ($IsWindows -and [Environment]::Is64BitProcess -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [Runtime.InteropServices.Architecture]::X64) 'Windows x64 PowerShell required.'
    Require ([Environment]::OSVersion.Version.Build -ge 17763) 'Unsupported Windows build.'
    Require ($LabUser -cmatch '^srLab[0-9a-f]{8}$') 'Create a separate standard local VM account named srLab plus 8 lowercase hex digits.'
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    Require ($identity.Name -ieq "$env:COMPUTERNAME\$LabUser" -and [Environment]::UserName -ceq $LabUser) 'You are not signed in to the specified local lab account.'
    Require (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -and [Environment]::UserInteractive -and [Diagnostics.Process]::GetCurrentProcess().SessionId -gt 0) 'Run from an interactive standard user (not administrator).'
    # A filtered administrator token is not a standard account; reject membership too.
    Require (-not (@($identity.Groups | ForEach-Object Value) -contains 'S-1-5-32-544')) 'Administrator group membership is not allowed.'
    $sid = $identity.User.Value
    $userRoot = [Environment]::GetFolderPath('UserProfile')
    $registeredProfile = [Environment]::ExpandEnvironmentVariables((Get-ItemPropertyValue -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -Name ProfileImagePath))
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $roaming = [Environment]::GetFolderPath('ApplicationData')
    Require ($userRoot -ieq $registeredProfile -and (Split-Path -Leaf $userRoot) -ieq $LabUser -and (Test-Path -LiteralPath "Registry::HKEY_USERS\$sid")) 'Lab account profile mismatch.'
    Require ($local -ieq (Join-Path $userRoot 'AppData\Local') -and $roaming -ieq (Join-Path $userRoot 'AppData\Roaming') -and $env:LOCALAPPDATA -ieq $local -and $env:APPDATA -ieq $roaming -and $env:USERPROFILE -ieq $userRoot) 'Redirected or inherited profile folders; refusing.'
    $null = DirectPath $userRoot; $null = DirectPath $local; $null = DirectPath $roaming
    $app = Join-Path $local 'Bilalmesk\Session Recovery Studio 3 App'
    $data = Join-Path $local 'Bilalmesk\Session Recovery Desktop Test Data'
    $connector = Join-Path $local 'Bilalmesk\Session Recovery Studio 3 Connector'
    $legacy = @((Join-Path $local 'SessionRecovery'),(Join-Path $local 'Bilalmesk\Session Recovery Preview Data'))
    $exe = Join-Path $app 'SessionRecovery.DesktopTest.exe'
    $uninstaller = Join-Path $app 'unins000.exe'
    $reg64 = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A5321DD9-8F5E-44CB-8260-43D875EFCD93}_is1'
    $reg32 = 'HKCU:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{A5321DD9-8F5E-44CB-8260-43D875EFCD93}_is1'
    $vendors = @('Google\Chrome','BraveSoftware\Brave-Browser','Microsoft\Edge','Chromium')
    $browserRoots = @(
        (Join-Path $local 'Google\Chrome\User Data'),(Join-Path $local 'Microsoft\Edge\User Data'),
        (Join-Path $local 'BraveSoftware\Brave-Browser\User Data'),(Join-Path $local 'Chromium\User Data'),
        (Join-Path $roaming 'Mozilla\Firefox'),(Join-Path $local 'Mozilla\Firefox'),
        (Join-Path $local 'Vivaldi\User Data'),(Join-Path $roaming 'Opera Software'))
    NoInstall; NoApp; NoBrowsers; NoConnector
    foreach ($folder in @($app,$data,$connector) + $legacy + $browserRoots) {
        $null = DirectPath $folder -AllowMissing
        Require (-not (Test-Path -LiteralPath $folder)) "Preexisting data/profile: $folder. Do not remove it; use a different disposable VM."
    }
    Require ($null -eq (StartupValue)) 'Existing Studio startup value.'
    foreach ($relative in @('Google\Chrome\Application\chrome.exe','Microsoft\Edge\Application\msedge.exe')) {
        $found = @(@($env:ProgramFiles,${env:ProgramFiles(x86)}) | Where-Object { $_ } | ForEach-Object { Join-Path $_ $relative } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
        Require ($found.Count -ge 1) "Required VM browser not installed machine-wide: $relative."
    }
    foreach ($value in @($SourceCheckout,$Installer,$Inventory,$InstallerSha256,$InventorySha256)) { Require (-not [string]::IsNullOrWhiteSpace($value)) 'Missing required input. Run without -Run for usage.' }
    Require ($InstallerSha256 -match '^[0-9a-fA-F]{64}$' -and $InventorySha256 -match '^[0-9a-fA-F]{64}$') 'Supply independently recorded 64-digit SHA256 pins.'
    $source = DirectPath ([IO.Path]::GetFullPath($SourceCheckout))
    $inputSetup = DirectPath ([IO.Path]::GetFullPath($Installer))
    $inputInventory = DirectPath ([IO.Path]::GetFullPath($Inventory))
    Require ((Split-Path -Leaf $inputSetup) -ieq 'SessionRecovery-DesktopTest-Setup.exe') 'Expected native DesktopTest Setup EXE, not the legacy MSI or Preview.'
    Require ((Test-Path -LiteralPath $inputSetup -PathType Leaf) -and (Test-Path -LiteralPath $inputInventory -PathType Leaf)) 'Missing build input.'
    Require ((Digest $inputSetup) -ceq $InstallerSha256.ToLowerInvariant() -and (Digest $inputInventory) -ceq $InventorySha256.ToLowerInvariant()) 'Input hashes mismatch.'
    $git = (Get-Command git -CommandType Application | Select-Object -First 1).Source
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $head = GitValue @('rev-parse','HEAD')
    Require ($head -cin $allowedRevisions -and (GitValue @('rev-parse','HEAD^{tree}')) -ceq $tree) 'Source checkout is not the reviewed PR29 tree.'
    $manifest = Get-Content -LiteralPath $inputInventory -Raw | ConvertFrom-Json -AsHashtable
    Require ($manifest.schema -eq 1 -and $manifest.flavor -ceq 'SessionRecovery.DesktopTest' -and $manifest.architecture -ceq 'win-x64' -and $manifest.revision -cin $allowedRevisions) 'Unexpected native payload inventory schema, flavor, architecture or revision.'
    Require ($manifest.files -is [Collections.IDictionary] -and $manifest.files.Count -ge 8 -and $manifest.files.Count -le 2048) 'Invalid inventory file list.'
    foreach ($name in $manifest.files.Keys) {
        Require ($name -is [string] -and $name -match '^[A-Za-z0-9_. ()+-]+(?:/[A-Za-z0-9_. ()+-]+)*$' -and @($name.Split('/') | Where-Object { $_ -in @('.','..') -or $_ -match '^unins[0-9]+\.' -or $_.EndsWith('.') -or $_.EndsWith(' ') }).Count -eq 0 -and $manifest.files[$name] -cmatch '^[0-9a-f]{64}$') 'Unsafe manifest entry.'
    }
    foreach ($required in @('SessionRecovery.DesktopTest.exe','SessionRecovery.DesktopTest.dll','SessionRecovery.DesktopTest.deps.json','SessionRecovery.DesktopTest.runtimeconfig.json','coreclr.dll','hostfxr.dll','hostpolicy.dll','Microsoft.UI.Xaml.dll')) { Require ($manifest.files.Contains($required)) "Missing manifest entry $required." }
    if ($BraveArchive) { $BraveArchive = DirectPath ([IO.Path]::GetFullPath($BraveArchive)); Require ((Digest $BraveArchive) -ceq $braveHash) 'Brave ZIP pin mismatch.' }
    Approve "Only continue inside a fresh DISPOSABLE VM, signed in as $LabUser. Do not use the VM for personal data. The run copies source, builds tests, creates synthetic captures, installs a verified EXE, and may download test dependencies. Further approvals precede duplicate setup, each uninstall, clipboard/fixture restore and connector pairing." "RUN-$LabUser"
    $script:root = Join-Path $local ('SR-Acceptance-' + [Guid]::NewGuid().ToString('N'))
    FreshDirectory $root
    $script:runnable = $true
    $retention = @{}
    $setup = Join-Path $root 'SessionRecovery-DesktopTest-Setup.exe'
    $inventoryFile = Join-Path $root 'payload-inventory.json'
    Step 'Safety and provenance' {
        Copy-Item -LiteralPath $inputSetup -Destination $setup
        Copy-Item -LiteralPath $inputInventory -Destination $inventoryFile
        CheckInstallerInputs
        "Standard lab account, Windows build $([Environment]::OSVersion.Version.Build); source $head; tree $tree; candidate revision $($manifest.revision)."
    }
    $src = Join-Path $root 'source'
    $smoke = Join-Path $root 'smoke'
    $harness = Join-Path $smoke 'SessionRecovery.Preview.Smoke.exe'
    $temp = Join-Path $root 'temp'
    FreshDirectory $temp
    $fixtureEnv = @{ USERPROFILE=$userRoot; HOME=$userRoot; APPDATA=$roaming; LOCALAPPDATA=$local; SR_DISPOSABLE_DESKTOP='1'; SR_TEST_REVISION=$manifest.revision.Substring(0,12); TEMP=$temp; TMP=$temp; DOTNET_CLI_TELEMETRY_OPTOUT='1'; DOTNET_NOLOGO='1' }
    Step 'Build test harnesses' {
        $zip = Join-Path $root 'reviewed-source.zip'
        $null = Native $git @('-C',$source,'archive','--format=zip',"--output=$zip",$head) $root 'source-archive' 180
        Expand-Archive -LiteralPath $zip -DestinationPath $src
        $sdk = Native $dotnet @('--version') $src 'sdk' 30 $fixtureEnv
        Require ($sdk.Text.Trim() -ceq '10.0.405') 'Install the exact .NET SDK 10.0.405 in the VM before running.'
        $project = Join-Path $src 'native\SessionRecovery.Preview.Smoke\SessionRecovery.Preview.Smoke.csproj'
        $null = Native $dotnet @('restore',$project,'--locked-mode') $src 'smoke-restore' 300 $fixtureEnv
        $null = Native $dotnet @('publish',$project,'--no-restore','-c','Release','-m:1','-o',$smoke) $src 'smoke-build' 300 $fixtureEnv
        Require (Test-Path -LiteralPath $harness -PathType Leaf) 'Smoke harness was not published.'
        Copy-Item -LiteralPath $harness -Destination (Join-Path $smoke 'SRDesktopFixture.exe')
        Copy-Item -LiteralPath $harness -Destination (Join-Path $smoke 'SRUndoFixture.exe')
        'Built checked-in desktop UI smoke from a Git archive of the reviewed tree; original checkout untouched.'
    }
    Step 'Seed synthetic retention data' {
        foreach ($folder in $legacy + @($data)) { Seed $folder }
        CheckRetention
        'Created three random, synthetic retention sentinels in previously absent lab directories.'
    }
    Step 'Silent install' { Install 'silent' 'silent'; 'Exit 0, all payload hashes and exact registration matched; no launch or sign-in task observed.' }
    Step 'Duplicate install refused' {
        NoApp; AssertPackage; CheckRetention; CheckInstallerInputs
        Approve 'Attempt a second setup against this exact fixture install; the current installer MUST refuse. This is not a supported in-place upgrade.' 'TEST-REFUSAL'
        $p = Start-Owned $setup @('/LANG=en','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',('/LOG='+(Join-Path $root 'duplicate.inno.log'))) $root
        try { $code=WaitForExit $p 120 'Duplicate install' } finally { $p.Dispose() }
        Require ($code -ne 0) 'Second installer unexpectedly succeeded.'
        AssertPackage; CheckRetention; NoApp
        Require ((Digest $uninstaller) -ceq $uninstallerDigest) 'Duplicate Setup changed the installed uninstaller.'
        Require ($null -eq (StartupValue)) 'Duplicate Setup unexpectedly enabled startup.'
        "Expected refusal (exit $code); original binary hashes and synthetic retention unchanged."
    }
    Step 'Removal before reinstall' { RemoveInstalled 'first'; 'App/registration removed; data and older-location sentinels retained.' }
    Step 'Unchecked Finish' { Install 'unchecked' 'unchecked'; 'UI harness verified Finish checkbox initially unchecked; no launch.' }
    Step 'Removal before checked Finish' { RemoveInstalled 'unchecked'; 'No installation remains; sentinels unchanged.' }
    Step 'Checked Finish' { Install 'checked' 'checked'; $p=OneStudio; $p.Dispose(); 'Verified checked Finish launched exactly one installed executable.' }
    Step 'Studio capture, restore and privacy' {
        Approve 'Run reviewed Studio UI fixture: create synthetic captures, opt in to test startup and three-minute schedule plus automatic protection, exercise exclusions, cancel/approve restore of synthetic fixture windows, and explicitly copy a synthetic diagnostic to the disposable clipboard.' 'TEST-CAPTURE'
        $p = OneStudio
        try { $null = Native $harness @('--desktop-home',[string]$p.Id) $smoke 'studio-home' 900 $fixtureEnv } finally { $p.Dispose() }
        NoApp
        RememberProtectedData
        CheckRetention
        Require ((StartupValue) -ieq ('"' + $exe + '"')) 'Expected explicit startup opt-in from the harness.'
        'Reviewed UI checks passed: app exclusion, manual checkpoint and periodic capture, pause/resume/stop, cancelled restore, confirmed fixture restore, diagnostic preview/explicit copy; 4 SRSE captures and 5 preference revisions hashed.'
    }
    Step 'Native UI performance' {
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        for ($i=1; $i -le $LaunchSamples; $i++) {
            NoApp; AssertPackage
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $p = Start-Owned $exe @() $app $fixtureEnv
            try {
                $ready = $false
                do {
                    if ($p.HasExited) { throw 'Studio exited before Capture UI became ready.' }
                    try { $ready=ReadyUi $p } catch [System.Windows.Automation.ElementNotAvailableException] {}
                    if ($ready) { break }
                    Start-Sleep -Milliseconds 100
                } while ($watch.Elapsed.TotalSeconds -lt $StartupLimitSeconds)
                $seconds=$watch.Elapsed.TotalSeconds
                $p.Refresh()
                $working=[math]::Round($p.WorkingSet64/1MB,1)
                $idleCpu = $null
                if ($ready) {
                    Start-Sleep -Seconds 2
                    $p.Refresh()
                    $startCpu=$p.TotalProcessorTime.TotalMilliseconds
                    $idleTimer=[Diagnostics.Stopwatch]::StartNew()
                    Start-Sleep -Seconds 2
                    $p.Refresh()
                    $idleCpu=[math]::Round(100*($p.TotalProcessorTime.TotalMilliseconds-$startCpu)/($idleTimer.Elapsed.TotalMilliseconds*[Environment]::ProcessorCount),2)
                }
                $metrics.Add([pscustomobject]@{ Sample=$i; Ready=$ready; StartupSeconds=[math]::Round($seconds,3); WorkingSetMiB=$working; IdleCpuPercent=$idleCpu })
                Require ($ready -and $seconds -le $StartupLimitSeconds) "Capture UI not ready within $StartupLimitSeconds seconds."
                Require ($working -le $WorkingSetLimitMiB) "Working set $working MiB exceeds $WorkingSetLimitMiB MiB budget."
                Require ($null -ne $idleCpu -and $idleCpu -le $IdleCpuLimitPercent -and $p.Responding) "Idle process CPU exceeds $IdleCpuLimitPercent% of total logical CPU capacity or app is not responding."
                Require ($p.CloseMainWindow()) 'Could not request graceful Studio exit; close manually.'
                Require ((WaitForExit $p 20 'Studio graceful exit') -eq 0) 'Studio exit was not clean.'
            } finally { $p.Dispose() }
            NoApp
        }
        CheckRetention
        "$LaunchSamples launches: Capture UI ready/working set/idle CPU within operator budgets ($StartupLimitSeconds s, $WorkingSetLimitMiB MiB, $IdleCpuLimitPercent% total CPU). First and later launches reported separately; not an FPS benchmark."
    }
    Step 'Removal after captures' { RemoveInstalled 'captured'; 'Protected captures/preferences and sentinels retained byte-for-byte.' }
    Step 'Reinstall and retained captures' { Install 'silent' 'retained'; CheckRetention; 'Fresh reinstall accepted without touching captured data; this is the supported replacement path, not an in-place version migration.' }
    $browserDir = Join-Path $src 'checks\browser'
    $playwright = Join-Path $browserDir 'bin\Release\net10.0\playwright.ps1'
    $browserCache = Join-Path $root 'playwright-cache'
    $browserEnv = $fixtureEnv.Clone()
    $browserEnv['PLAYWRIGHT_BROWSERS_PATH'] = $browserCache
    Step 'Browser fixture setup' {
        NoApp; NoBrowsers; NoConnector; DefaultProfilesAbsent
        Approve 'Build exact PR browser fixture and download isolated Playwright binaries plus pinned Brave ZIP if not supplied. Then run nine synthetic browser cases; live Brave will register and disconnect ONLY the disposable account native-messaging host. The checked-in fixture requires GITHUB_ACTIONS=true; set it only for these isolated child invocations, not the shell.' 'TEST-BROWSERS'
        $null = Native $dotnet @('build','-c','Release') $browserDir 'browser-build' 300 $browserEnv
        Require (Test-Path -LiteralPath $playwright -PathType Leaf) 'Missing Playwright driver.'
        $pwsh = Join-Path $PSHOME 'pwsh.exe'
        $null = Native $pwsh @('-NoProfile','-File',$playwright,'install','chromium','firefox') $browserDir 'playwright-install' 900 $browserEnv
        $archive = Join-Path $root 'BraveTest.zip'
        if ($BraveArchive) { Copy-Item -LiteralPath $BraveArchive -Destination $archive }
        else { Invoke-WebRequest -Uri 'https://github.com/brave/brave-browser/releases/download/v1.101.67/brave-v1.101.67-win32-x64.zip' -OutFile $archive -TimeoutSec 180 }
        Require ((Digest $archive) -ceq $braveHash) 'Untrusted Brave archive. Not expanded.'
        $braveFolder = Join-Path $root 'BraveTest'
        Expand-Archive -LiteralPath $archive -DestinationPath $braveFolder
        $binaries = @(Get-ChildItem -LiteralPath $braveFolder -Filter brave.exe -Recurse -File)
        Require ($binaries.Count -eq 1) 'Expected one pinned Brave binary.'
        $browserEnv['BRAVE_TEST_BINARY'] = $binaries[0].FullName
        $browserEnv['GITHUB_ACTIONS'] = 'true'
        'Exact CI browser setup, isolated cache/temp, pinned Brave v1.101.67, no personal browser data.'
    }
    foreach ($case in $browserCases) {
        Step "Browser: $case" {
            NoApp; NoBrowsers; NoConnector; DefaultProfilesAbsent
            $r = Native $dotnet @('run','-c','Release','--no-build','--',$case) $browserDir "browser-$case" 180 $browserEnv
            Require ($r.Text -match 'Observed both restored pages across [1-9][0-9]* window groups using native requests and Playwright navigation\.') 'Missing restore verification marker.'
            if ($case.EndsWith('-native')) { Require ($r.Text -match 'Observed two open tabs and exclusion with no connector\.') 'Missing native live/exclusion evidence.' }
            if ($case -eq 'brave') { Require ($r.Text -match 'Observed live Brave capture and site exclusion before browser exit\.') 'Missing live Brave exclusion evidence.' }
            if ($case -eq 'brave' -or $case.EndsWith('-native')) { Require ($r.Text -match 'Protected snapshot saved and read back\.') 'Missing protected round-trip evidence.' }
            NoConnector; NoBrowsers; DefaultProfilesAbsent
            "Exit 0; checked native restoration requests, two fixture pages, window groups$(if ($case -eq 'brave' -or $case.EndsWith('-native')) { ', live capture/site exclusion and protected snapshot' })."
        }
    }
    Step 'Connector and browser isolation' {
        NoConnector; NoBrowsers
        Require (-not (Test-Path -LiteralPath (Join-Path $connector 'studio3.json'))) 'Connector is still active.'
        DefaultProfilesAbsent
        CheckRetention
        'No active connector registration, no default browser profiles, fixture data unchanged. Disabled connector manifest and test browser profiles may remain in the lab.'
    }
    Step 'Final uninstall' { RemoveInstalled 'final'; 'Verified removal of native app/registration and owned sign-in/connector entries.' }
    Step 'Final retention' { NoInstall; NoApp; NoConnector; CheckRetention; "All $($retention.Count) synthetic sentinel/capture/preference hashes still match; no cleanup performed." }
    $script:complete = $true
} catch [OperationCanceledException] {
    Write-Warning $_.Exception.Message
} catch {
    Write-Host "STOPPED: $($_.Exception.Message)" -ForegroundColor Red
    if (-not @($results | Where-Object Status -eq 'FAIL').Count) {
        $failedStage = if (-not $runnable) { 'Safety and provenance' } else { 'Unexpected harness error' }
        Record $failedStage 'FAIL' $_.Exception.Message 0
    }
} finally {
    foreach ($item in $stages) {
        if (-not @($results | Where-Object Test -eq $item).Count) { Record $item 'SKIP' 'Not reached; no action taken.' 0 }
    }
    $failed=@($results | Where-Object Status -eq 'FAIL').Count
    $passed=@($results | Where-Object Status -eq 'PASS').Count
    $skipped=@($results | Where-Object Status -eq 'SKIP').Count
    $exitCode=if ($failed -gt 0) { 1 } elseif ($complete -and $skipped -eq 0) { 0 } else { 2 }
    Write-Host "RESULT: $passed PASS | $failed FAIL | $skipped SKIP | exit $exitCode"
    if ($runnable) {
        $report = [ordered]@{
            utc=[DateTime]::UtcNow.ToString('o'); pr=29; reviewedHead=$revision; mergedCommit=$merged; reviewedTree=$tree
            sourceCheckoutRevision=$head; candidateRevision=$manifest.revision
            setupSha256=$InstallerSha256.ToLowerInvariant(); inventorySha256=$InventorySha256.ToLowerInvariant()
            windowsBuild=[Environment]::OSVersion.Version.Build; ciBrowserRun=50486634462; ciLifecycleRun=50486634459
            pass=$passed; fail=$failed; skip=$skipped; exitCode=$exitCode
            startupLimitSeconds=$StartupLimitSeconds; workingSetLimitMiB=$WorkingSetLimitMiB; idleCpuLimitPercent=$IdleCpuLimitPercent
            measurements=@($metrics.ToArray()); tests=@($results.ToArray())
        }
        $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $root 'acceptance-report.json') -Encoding utf8
        $results.ToArray() | Export-Csv -LiteralPath (Join-Path $root 'acceptance-results.csv') -NoTypeInformation -Encoding utf8
        Write-Host "Reports/logs retained at $root"
        Write-Host 'No automatic cleanup. If interrupted or failed, inspect this disposable VM; never force-delete an installation or profile.'
    }
}
exit $exitCode
