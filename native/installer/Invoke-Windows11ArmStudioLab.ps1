#requires -Version 7.4
[CmdletBinding()]
param([switch]$Worker,[string]$ExpectedSid,[string]$ExpectedImageHash)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true

# Do not make this an installed app test or a general-purpose command runner.
if (-not $IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'ARM64' -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'Arm64' -or
    $env:GITHUB_REPOSITORY -cne 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -cne 'pull_request' -or $env:GITHUB_JOB -cne 'windows11-arm-studio' -or
    $env:GITHUB_HEAD_REF -cne 'dot/windows11-arm-studio-lab' -or $env:GITHUB_BASE_REF -cne 'main' -or
    $env:GITHUB_REF -cnotmatch '^refs/pull/[1-9][0-9]*/merge$' -or
    $env:GITHUB_WORKFLOW_REF -cne "Bilalmesk/session-recovery/.github/workflows/windows11-arm-studio-lab.yml@$env:GITHUB_REF" -or
    $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$') { throw 'Only the hosted Windows 11 ARM Studio launch lab is allowed.' }
$os=Get-CimInstance Win32_OperatingSystem
if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or $os.Caption -notmatch '\bWindows 11\b') {
    throw 'Windows 11 workstation required.'
}
if (-not [Environment]::UserInteractive -or [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
    throw 'Interactive desktop required.'
}
Add-Type @'
using System;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
[EventSource(Name="SessionRecovery-Preview")]
public sealed class StudioSourceIdentity : EventSource {}
public static class StudioMachine {
    [DllImport("kernel32.dll", SetLastError=true)]
    public static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);
    [DllImport("advapi32.dll", SetLastError=true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    public static bool SameSid(IntPtr process,string expected) {
        if (!OpenProcessToken(process,0x8,out var token)) return false;
        using (token) using (var identity=new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User?.Value==expected;
    }
    public static bool OwnVisibleWindow(IntPtr window,uint expected) {
        return window!=IntPtr.Zero && IsWindow(window) && IsWindowVisible(window) &&
            GetWindow(window,4)==IntPtr.Zero &&
            GetWindowThreadProcessId(window,out uint pid)!=0 && pid==expected;
    }
    public static bool CloseOwnedWindow(IntPtr window,uint expected) {
        return OwnVisibleWindow(window,expected) && PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero);
    }
}
'@
function Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function NativeImage([string]$Path) {
    $stream=[IO.File]::OpenRead($Path)
    try {
        $read=[IO.BinaryReader]::new($stream)
        if($read.ReadUInt16() -ne 0x5a4d){throw 'Expected PE image.'}
        $stream.Position=60
        $offset=$read.ReadInt32()
        if($offset -lt 64 -or $offset -gt ($stream.Length-6)){throw 'Invalid PE offset.'}
        $stream.Position=$offset
        if($read.ReadUInt32() -ne 0x4550 -or $read.ReadUInt16() -ne 0xaa64){throw 'Expected native ARM64 PE apphost.'}
    } finally { $stream.Dispose() }
}
function NativeProcess([Diagnostics.Process]$Process) {
    [uint16]$processMachine=0
    [uint16]$nativeMachine=0
    if (-not [StudioMachine]::IsWow64Process2($Process.Handle,[ref]$processMachine,[ref]$nativeMachine) -or
        $processMachine -ne 0 -or $nativeMachine -ne 0xaa64) { throw 'Studio did not run as native ARM64.' }
}

function AssertShellMarkers($Events,[guid]$Provider,[int]$ChildId,[DateTimeOffset]$Start,[DateTimeOffset]$End) {
    $owned=@($Events | Where-Object {$_.ProviderId -eq $Provider -and $_.ProcessId -eq $ChildId})
    $begun=@($owned|Where-Object {$_.Id -eq 1 -and $_.TimeCreated.ToUniversalTime() -ge $Start.UtcDateTime -and $_.TimeCreated.ToUniversalTime() -le $End.UtcDateTime})
    $loaded=@($owned|Where-Object {$_.Id -eq 2 -and $_.TimeCreated.ToUniversalTime() -ge $Start.UtcDateTime -and $_.TimeCreated.ToUniversalTime() -le $Start.AddSeconds(50).UtcDateTime -and $_.TimeCreated.ToUniversalTime() -le $End.UtcDateTime})
    if($begun.Count -ne 1 -or $loaded.Count -ne 1 -or $loaded[0].TimeCreated -lt $begun[0].TimeCreated){
        throw 'Exact native Studio PID did not emit the expected Started and ShellLoaded markers in time.'
    }
}

if ($Worker) {
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    $name=[Environment]::UserName
    if ($name -cnotmatch '^srArmStudio[0-9a-f]{8}$' -or $identity.User.Value -cne $ExpectedSid -or
        $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
        $PSScriptRoot -ine (Join-Path $env:ProgramData $name)) { throw 'Synthetic standard account required.' }
    $key="HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$ExpectedSid"
    $userRoot=Get-ItemPropertyValue -LiteralPath $key -Name ProfileImagePath
    if ((Split-Path -Leaf $userRoot) -notlike "$name*" -or -not (Test-Path -LiteralPath "Registry::HKEY_USERS\$ExpectedSid")) {
        throw 'Profile identity not verified.'
    }
    $env:USERPROFILE=$env:HOME=$userRoot
    $env:USERNAME=$name
    $env:LOCALAPPDATA=Join-Path $userRoot 'AppData\Local'
    $env:APPDATA=Join-Path $userRoot 'AppData\Roaming'
    $env:TEMP=$env:TMP=Join-Path $env:LOCALAPPDATA 'Temp'
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    if([Environment]::GetFolderPath('LocalApplicationData','Create') -ine $env:LOCALAPPDATA -or
        (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Bilalmesk')) -or
        (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'SessionRecovery'))) { throw 'Expected empty synthetic data profile.' }
    $exe=Join-Path $PSScriptRoot 'payload\SessionRecovery.DesktopTest.exe'
    if ($ExpectedImageHash -cnotmatch '^[0-9a-f]{64}$' -or (Sha $exe) -cne $ExpectedImageHash) {
        throw 'Exact ARM64 launch image changed.'
    }
    NativeImage $exe
    $child=$null
    $verified=$false
    try {
        $started=[DateTimeOffset]::UtcNow
        $child=Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -PassThru
        NativeProcess $child
        if($child.MainModule.FileName -ine $exe -or $child.SessionId -ne [Diagnostics.Process]::GetCurrentProcess().SessionId -or
            -not [StudioMachine]::SameSid($child.Handle,$ExpectedSid)){
            throw 'Unexpected launched Studio process.'
        }
        $verified=$true
        $window=[IntPtr]::Zero
        while ([DateTimeOffset]::UtcNow -lt $started.AddSeconds(45)) {
            $child.Refresh()
            if($child.HasExited) { throw 'Studio exited before presenting its window.' }
            $candidate=$child.MainWindowHandle
            if([StudioMachine]::OwnVisibleWindow($candidate,[uint32]$child.Id)) { $window=$candidate;break }
            Start-Sleep -Milliseconds 250
        }
        if($window -eq [IntPtr]::Zero) { throw 'Studio window launch timed out.' }
        Start-Sleep -Seconds 3
        $child.Refresh()
        if($child.HasExited -or -not [StudioMachine]::SameSid($child.Handle,$ExpectedSid) -or
            -not [StudioMachine]::CloseOwnedWindow($window,[uint32]$child.Id) -or
            -not $child.WaitForExit(20000) -or $child.ExitCode -ne 0) {
            throw 'Studio did not close cleanly.'
        }
        $receipt=[ordered]@{pid=$child.Id;startedTicks=$started.UtcTicks;closedTicks=[DateTimeOffset]::UtcNow.UtcTicks;image=$ExpectedImageHash;native='ARM64'}
        $receipt | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\receipt.json')
    } finally {
        # Stop only the exact process owned and verified by this synthetic worker.
        if($null -ne $child) {
            if($verified -and -not $child.HasExited) { $child.Kill();[void]$child.WaitForExit(5000) }
            $child.Dispose()
        }
    }
    exit 0
}

if($ExpectedSid -or $ExpectedImageHash -or $env:GITHUB_SHA -cne (git rev-parse HEAD) -or
    @(git status --porcelain --untracked-files=all).Count -ne 0) { throw 'Unexpected source or controller invocation.' }
$tree=git rev-parse 'HEAD^{tree}'
$dotnet=Join-Path $env:DOTNET_ROOT_ARM64 'dotnet.exe'
$version=(& $dotnet --version).Trim()
$info=(& $dotnet --info) -join "`n"
if($version -cne '10.0.405' -or $info -cnotmatch '(?m)^\s*RID:\s+win-arm64\s*$' -or
    $info -cnotmatch '(?m)^\s*Architecture:\s+arm64\s*$') { throw 'Unexpected native .NET SDK.' }
$env:DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR=$env:DOTNET_ROOT_ARM64
$env:DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR=Join-Path $env:DOTNET_ROOT_ARM64 'sdk\10.0.405\Sdks'
$env:DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER='10.0.405'

$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$instance=@(((& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -version '[18.0,19.0)' -format json) -join "`n")|ConvertFrom-Json)
if($instance.Count -ne 1 -or -not $instance[0].isComplete){throw 'Expected Visual Studio 18.x build host.'}
$msbuild=Join-Path $instance[0].installationPath 'MSBuild\Current\Bin\arm64\MSBuild.exe'
if(-not (Test-Path -LiteralPath $msbuild -PathType Leaf)){throw 'Native ARM64 Visual Studio MSBuild missing.'}

# Retarget only a detached build checkout. A locked restore must accept the
# exact reviewed x64 graph with a single RID key transformed, or the test stops.
$scratch=Join-Path $env:RUNNER_TEMP ('sr-arm-studio-'+[Guid]::NewGuid().ToString('N'))
git worktree add --detach $scratch $env:GITHUB_SHA
$relativeProject='native/SessionRecovery.Preview/SessionRecovery.Preview.csproj'
$relativeLock='native/SessionRecovery.Preview/packages.lock.json'
$project=Join-Path $scratch $relativeProject
$lock=Join-Path $scratch $relativeLock
$oldProject=[IO.File]::ReadAllText($project)
$oldLock=[IO.File]::ReadAllText($lock)
if([regex]::Matches($oldProject,'<RuntimeIdentifier>win-x64</RuntimeIdentifier>').Count -ne 1 -or
    [regex]::Matches($oldProject,'<PlatformTarget>x64</PlatformTarget>').Count -ne 1 -or
    [regex]::Matches($oldLock,'"net10\.0-windows10\.0\.19041/win-x64":').Count -ne 1 -or
    $oldLock.Contains('win-arm64')) { throw 'Unexpected reviewed project or RID lock structure.' }
[IO.File]::WriteAllText($project, $oldProject.Replace('<RuntimeIdentifier>win-x64</RuntimeIdentifier>','<RuntimeIdentifier>win-arm64</RuntimeIdentifier>').Replace('<PlatformTarget>x64</PlatformTarget>','<PlatformTarget>ARM64</PlatformTarget>'))
[IO.File]::WriteAllText($lock,$oldLock.Replace('"net10.0-windows10.0.19041/win-x64":','"net10.0-windows10.0.19041/win-arm64":'))
$expectedLock=Sha $lock
$expectedProject=Sha $project
$name='srArmStudio'+[Guid]::NewGuid().ToString('N').Substring(0,8)
$root=Join-Path $env:ProgramData $name
$results=Join-Path $root 'results'
if(Test-Path -LiteralPath $root){throw 'Unexpected lab root.'}
[void][IO.Directory]::CreateDirectory($results)
$payload=Join-Path $root 'payload'
$sdk=& $msbuild $project /nologo /getProperty:NETCoreSdkVersion /p:SessionRecoveryDesktopTest=true /p:Platform=ARM64
if($sdk -cne '10.0.405'){throw 'Visual Studio resolved another SDK.'}
& $dotnet restore $project --locked-mode -p:SessionRecoveryDesktopTest=true -p:Platform=ARM64
& $msbuild $project /nologo /m:1 /nr:false /v:minimal /t:Publish /p:Configuration=Release /p:SessionRecoveryDesktopTest=true /p:Platform=ARM64 /p:ContinuousIntegrationBuild=true /p:IncludeSourceRevisionInInformationalVersion=true "/p:SourceRevisionId=$env:GITHUB_SHA" "/p:PublishDir=$payload"
if((Sha $project) -cne $expectedProject -or (Sha $lock) -cne $expectedLock -or
    @((git -C $scratch diff --name-only)).Count -ne 2 -or
    ((git -C $scratch diff --name-only|Sort-Object)-join ',') -cne ((@($relativeProject,$relativeLock)|Sort-Object)-join ',') -or
    @(git -C $scratch ls-files --others --exclude-standard).Count -ne 0 -or (git rev-parse 'HEAD^{tree}') -cne $tree) {
    throw 'Unexpected build source change.'
}
$exe=Join-Path $payload 'SessionRecovery.DesktopTest.exe'
NativeImage $exe
foreach($file in @('SessionRecovery.DesktopTest.dll','SessionRecovery.DesktopTest.deps.json','SessionRecovery.DesktopTest.runtimeconfig.json',
    'coreclr.dll','hostfxr.dll','hostpolicy.dll','Microsoft.UI.Xaml.dll')){
    if((Get-Item -LiteralPath (Join-Path $payload $file)).Length -le 0){throw 'Incomplete standalone payload.'}
}
if(@(Get-ChildItem -LiteralPath $payload -File | Where-Object {
    $_.Name -in @('resources.pri','SessionRecovery.DesktopTest.pri') -and $_.Length -gt 0
}).Count -eq 0){throw 'Missing Studio resource index.'}
$assembly=Join-Path $payload 'SessionRecovery.DesktopTest.dll'
if(-not [Diagnostics.FileVersionInfo]::GetVersionInfo($assembly).ProductVersion.EndsWith("+$env:GITHUB_SHA",[StringComparison]::Ordinal)){
    throw 'Missing reviewed build revision.'
}
if(@(Get-ChildItem -LiteralPath $payload -Recurse -File | Where-Object Extension -in @('.msi','.msix','.msixbundle','.appx','.appxbundle')).Count -ne 0){
    throw 'Unexpected package in unpackaged payload.'
}
$digest=Sha $exe
Copy-Item -LiteralPath $PSCommandPath -Destination $root
$password=ConvertTo-SecureString ('A7!'+[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
$user=New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
$workerProcess=$null
$traceName=$name
$etl=Join-Path $env:RUNNER_TEMP "$traceName.etl"
$provider=[Diagnostics.Tracing.EventSource]::GetGuid([StudioSourceIdentity])
$traceStarted=$false
try {
    if(-not (Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object {$_.SID -eq $user.SID})){
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
    }
    icacls $root /grant "$($name):(OI)(CI)RX" | Out-Null
    icacls $results /grant "$($name):(OI)(CI)M" | Out-Null
    # Start only the application's existing marker provider before launch;
    # do not enumerate other sessions or upload ETL files.
    logman create trace $traceName -p $provider.ToString('B') '0xffffffffffffffff' '5' -o $etl -max 16 -ets
    $traceStarted=$true
    $credential=[PSCredential]::new("$env:COMPUTERNAME\$name",$password)
    $workerProcess=Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @(
        '-NoLogo','-NoProfile','-NonInteractive','-File','Invoke-Windows11ArmStudioLab.ps1','-Worker','-ExpectedSid',$user.SID.Value,'-ExpectedImageHash',$digest)
    if(-not $workerProcess.WaitForExit(100000) -or $workerProcess.ExitCode -ne 0){throw 'Synthetic Studio launch worker did not succeed.'}
    logman stop $traceName -ets
    $traceStarted=$false
    $receipt=Get-Content -LiteralPath (Join-Path $results 'receipt.json') -Raw | ConvertFrom-Json
    $start=[DateTimeOffset]::new([long]$receipt.startedTicks,[TimeSpan]::Zero)
    $end=[DateTimeOffset]::new([long]$receipt.closedTicks,[TimeSpan]::Zero)
    if($receipt.image -cne $digest -or $receipt.native -cne 'ARM64' -or [int]$receipt.pid -le 0 -or
        $end -le $start -or $end -gt $start.AddSeconds(75)){throw 'Unexpected scoped launch receipt.'}
    AssertShellMarkers @(Get-WinEvent -Path $etl -Oldest) $provider ([int]$receipt.pid) $start $end
    if((Sha $exe) -cne $digest){throw 'Published image changed.'}
    Write-Host "PASS windows-client-arm64-studio-shell: Started and ShellLoaded (same exact native PID), visible owned window, graceful exit. Build $($os.BuildNumber), source $env:GITHUB_SHA, tree $tree, image SHA256 $digest."
} finally {
    try { if($traceStarted){logman stop $traceName -ets} }
    finally {
        if($null -eq $workerProcess -or $workerProcess.HasExited){Remove-LocalUser -SID $user.SID}
        if($null -ne $workerProcess){$workerProcess.Dispose()}
    }
}
