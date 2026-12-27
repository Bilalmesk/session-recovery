#requires -Version 7.4
param([switch]$Worker,[string]$ExpectedSid)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$serverLab = $env:GITHUB_HEAD_REF -ceq 'dot/native-sibling-window-hints' -and
    $env:GITHUB_JOB -ceq 'sibling-window-lab' -and
    $env:GITHUB_WORKFLOW_REF -ceq "Bilalmesk/session-recovery/.github/workflows/native-sibling-window-lab.yml@$env:GITHUB_REF"
$clientLab = $env:GITHUB_HEAD_REF -ceq 'dot/windows11-arm-client-lab' -and
    $env:GITHUB_JOB -ceq 'windows11-arm-client' -and
    $env:GITHUB_WORKFLOW_REF -ceq "Bilalmesk/session-recovery/.github/workflows/windows11-arm-client-lab.yml@$env:GITHUB_REF" -and
    $env:RUNNER_ARCH -ceq 'ARM64' -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'
if (-not $IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -cne 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -cne 'pull_request' -or
    (-not $serverLab -and -not $clientLab) -or
    $env:GITHUB_BASE_REF -cne 'main' -or $env:GITHUB_REF -cnotmatch '^refs/pull/[1-9][0-9]*/merge$' -or
    $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$') {throw 'Only the reviewed hosted sibling-window lab is allowed.'}

# Capture only the four canonical success stages, or a bounded fixed negative
# vocabulary. The probe runs in this controller's own logon, not the child
# credential context. No compiler, native error, or private detail is echoed.
function Confirm-ArmOwnLogonReceipt([object[]]$Lines,[int]$ExitCode) {
    $success=@('W03 ArmRunnerScope 1','W03 ArmRunnerAdminToken 0','W03 ArmRunnerAdminToken 1',
        'W03 ArmRunnerOwnLogon 1','W03 ArmRunnerComplete 1')
    $gates=@('Process','TokenOpen','TokenOwner','TokenStatsRead','TokenStatsSize','TokenPrimary','TokenAuthId',
        'TokenSessionRead','TokenSession','LsaQuery','LsaBuffer','LsaSize','LsaId','LsaType','LsaSession',
        'LsaSid','LsaSidSize','LsaOwner','LsaTime','ReaderAvailable','ReaderAgrees')
    $allowed=$success+@('W03 ArmRunnerScope 0','W03 ArmRunnerOwnLogon 0')+
        @($gates | ForEach-Object {"W03 ArmRunnerFailure$_ 0"})
    $ok=$ExitCode -eq 0 -and $Lines.Count -eq 4
    for($i=0;$i -lt $Lines.Count;$i++) {
        $index=if($Lines[$i] -is [string]){[Array]::IndexOf($allowed,$Lines[$i])}else{-1}
        if($index -ge 0){Write-Host "ARM own-logon: $($allowed[$index])"}
        $expected=switch($i) {
            0 { $index -eq 0 }
            1 { $index -in @(1,2) }
            2 { $index -eq 3 }
            3 { $index -eq 4 }
            default { $false }
        }
        if(-not $expected){$ok=$false}
    }
    return $ok
}

if($Worker) {
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    $name=[Environment]::UserName
    if($name -cnotmatch '^srSibling[0-9a-f]{8}$' -or $identity.User.Value -cne $ExpectedSid -or
       $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
       -not [Environment]::UserInteractive -or [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0 -or
       $PSScriptRoot -ine (Join-Path $env:ProgramData $name)){throw 'Invalid synthetic standard account.'}
    $key="HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$ExpectedSid"
    $userRoot=Get-ItemPropertyValue -LiteralPath $key -Name ProfileImagePath
    if ((Split-Path -Leaf $userRoot) -notlike "$name*" -or
       -not (Test-Path -LiteralPath "Registry::HKEY_USERS\$ExpectedSid")){throw 'Profile identity not verified.'}
    $env:USERPROFILE=$env:HOME=$userRoot
    $env:USERNAME=$name
    $env:LOCALAPPDATA=Join-Path $userRoot 'AppData\Local'
    $env:APPDATA=Join-Path $userRoot 'AppData\Roaming'
    if([Environment]::GetFolderPath('LocalApplicationData','Create') -ine $env:LOCALAPPDATA){throw 'Wrong known folder.'}
    $env:TEMP=$env:TMP=Join-Path $env:LOCALAPPDATA 'Temp'
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    if ($clientLab) {
        $env:DOTNET_ROOT=$env:DOTNET_ROOT_ARM64=Join-Path $env:ProgramFiles 'SRWin11ArmSdk'
    } else {
        $env:DOTNET_ROOT=$env:DOTNET_ROOT_X64=Join-Path $env:ProgramFiles 'dotnet'
    }
    $env:SR_SIBLING_SCOPE='1'
    $env:SR_SIBLING_SID=$ExpectedSid
    $image=Join-Path $PSScriptRoot 'harness\SessionRecovery.Contracts.exe'
    # Only a fixed, reviewed status vocabulary is written back; no paths, titles, images or exception text.
    $log=Join-Path $PSScriptRoot 'results\stages.txt'
    $PSNativeCommandUseErrorActionPreference=$false
    & $image 2>&1 | ForEach-Object {
        if([string]$_ -cmatch '^(PASS|FAIL) [a-z][a-z0-9-]{0,60}$'){ Add-Content -LiteralPath $log -Value ([string]$_) }
    }
    if($LASTEXITCODE -ne 0){exit 1}
    exit 0
}

if($ExpectedSid -or $env:GITHUB_SHA -cne (git rev-parse HEAD)){throw 'Unexpected controller revision.'}
if($clientLab) {
    # Verify the workstation locally before creating an account, independent of the workflow's first step.
    $os=Get-CimInstance Win32_OperatingSystem
    if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or $os.Caption -notmatch '\bWindows 11\b') {
        throw 'Windows 11 client evidence requires a workstation.'
    }
    # The workflow's prior pinned SDK/Contracts step already built the exact
    # source. This controller-only query uses its native host and does not
    # create a test profile, install, open Studio or seed any workspace.
    $armDotnet=Join-Path $env:ProgramFiles 'SRWin11ArmSdk\dotnet.exe'
    $armProject=Join-Path $PSScriptRoot '../SessionRecovery.Contracts/SessionRecovery.Contracts.csproj'
    $nativePref=$PSNativeCommandUseErrorActionPreference
    try {
        $PSNativeCommandUseErrorActionPreference=$false
        $receipt=@(& $armDotnet run --no-build --no-restore --project $armProject -c Release -- --windows-arm-own-logon-capability 2>&1)
        $probeExit=$LASTEXITCODE
    } finally { $PSNativeCommandUseErrorActionPreference=$nativePref }
    if(-not (Confirm-ArmOwnLogonReceipt $receipt $probeExit)){
        throw 'Native own-runner logon capability not established.'
    }
}
$name='srSibling'+[Guid]::NewGuid().ToString('N').Substring(0,8)
$root=Join-Path $env:ProgramData $name
$results=Join-Path $root 'results'
if(Test-Path -LiteralPath $root){throw 'Synthetic root already present.'}
[void][IO.Directory]::CreateDirectory($results)
Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $root 'Invoke-SiblingWindowLab.ps1')
$project=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../SessionRecovery.SiblingWindowLab')).Path
Push-Location -LiteralPath $project
try {
    if(Test-Path -LiteralPath 'global.json'){throw 'Unexpected SDK configuration.'}
    dotnet new globaljson --sdk-version 10.0.405 --roll-forward disable
    if((dotnet --version) -cne '10.0.405'){throw 'Expected .NET SDK 10.0.405.'}
    dotnet restore SessionRecovery.SiblingWindowLab.csproj --locked-mode
    dotnet publish SessionRecovery.SiblingWindowLab.csproj --no-restore -c Release -m:1 -o (Join-Path $root 'harness')
}finally{Pop-Location}
$password=ConvertTo-SecureString ('A7!'+[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
$user=New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
$workerProcess=$null
try {
    if(-not (Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object {$_.SID -eq $user.SID})){
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
    }
    icacls $root /grant "$($name):(OI)(CI)RX" | Out-Null
    icacls $results /grant "$($name):(OI)(CI)M" | Out-Null
    $credential=[PSCredential]::new("$env:COMPUTERNAME\$name",$password)
    $workerProcess=Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @(
        '-NoLogo','-NoProfile','-NonInteractive','-File','Invoke-SiblingWindowLab.ps1','-Worker','-ExpectedSid',$user.SID.Value)
    $finished=$workerProcess.WaitForExit(420000)
    $log=Join-Path $results 'stages.txt'
    if(-not $finished -or -not (Test-Path -LiteralPath $log)){throw 'No complete bounded fixture evidence.'}
    $stages=@(Get-Content -LiteralPath $log)
    foreach($stage in $stages){if($stage -cmatch '^(PASS|FAIL) [a-z][a-z0-9-]{0,60}$'){Write-Host $stage}}
    $required=@('two-owned-distinct-geometry','clean-clean','first-geometry-observed','dirty-sibling-first-geometry',
        'protected-exact-review-roundtrip','original-window-thumbnail-color','only-synthetic-record','disabled-hints',
        'different-process-same-image','marked-different-process-does-not-taint-first','pre-cancel-discovery','cancelled-save',
        'native-worker-entered','in-flight-cancel-bounded','cancellation-no-publication','no-restore-requests','owned-fixture-cleanup','complete')
    foreach($tag in $required){if(@($stages|Where-Object {$_ -ceq "PASS $tag"}).Count -ne 1){throw "Missing exact stage: $tag"}}
    if($clientLab -and @($stages|Where-Object {$_ -ceq 'PASS native-windows-client-arm64'}).Count -ne 1) {
        throw 'Native Windows 11 ARM64 process evidence missing.'
    }
    if(@($stages|Where-Object {$_ -ceq "PASS synthetic-sid-session-image-owned"}).Count -ne 2){throw "Both exact owned processes were not verified."}
    foreach($tag in @('scan-bounded','one-owned-review-row')){
        $count=@($stages|Where-Object {$_ -ceq "PASS $tag"}).Count
        if($count -ne 4){throw "Expected four $tag receipts; observed $count."}
        Write-Host "Verified ${tag}: $count/4"
    }
    if($workerProcess.ExitCode -ne 0 -or $stages[-1] -cne 'PASS complete' -or
        @($stages|Where-Object {$_ -cmatch '^FAIL '}).Count -ne 0){throw 'Fixture failed.'}
}finally{
    # The worker closes only its own launched children. Refuse to clean up an unverified live process;
    # the disposable hosted VM is destroyed at job end. Do not touch other users or profile files.
    if($null -eq $workerProcess -or $workerProcess.HasExited){
        Remove-LocalUser -SID $user.SID
    }
    if($null -ne $workerProcess){$workerProcess.Dispose()}
}
