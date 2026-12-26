#requires -Version 7.4
# Hosted, synthetic MSI-only verification; never invoke against an existing user.
param(
    [Parameter(Mandatory)][ValidateSet('Default','Custom')][string]$Scenario,
    [Parameter(Mandatory)][string]$MsiPath,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedDigest,
    [switch]$Worker,
    [string]$ExpectedSid
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
Set-StrictMode -Version Latest
function Require([bool]$Condition,[string]$Reason) { if (!$Condition) { throw $Reason } }
function Digest([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash }
function LabContext {
    Require ($IsWindows -and $env:RUNNER_ENVIRONMENT -ceq 'github-hosted' -and
        $env:GITHUB_REPOSITORY -ieq 'Bilalmesk/session-recovery' -and $env:GITHUB_EVENT_NAME -ceq 'pull_request' -and
        $env:GITHUB_JOB -ceq 'msi-shortcut-lab' -and $env:GITHUB_BASE_REF -ceq 'main' -and
        $env:GITHUB_HEAD_REF -ceq 'dot/msi-shortcut-native-proof' -and $env:GITHUB_REF -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and
        $env:GITHUB_WORKFLOW_REF -ieq "Bilalmesk/session-recovery/.github/workflows/ci.yml@$env:GITHUB_REF" -and
        [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [Runtime.InteropServices.Architecture]::X64) 'Requires the exact hosted MSI shortcut lab.'
}
function TasksPresent {
    @((Get-ScheduledTask -ErrorAction Stop) | Where-Object {
        Test-SRShortcutLabTaskName $_.TaskName
    }).Count -ne 0
}
function ExistsStrict([string]$Path) {
    try { $null=[IO.File]::GetAttributes($Path); return $true }
    catch {
        $e=$_.Exception
        while ($null -ne $e.InnerException) { $e=$e.InnerException }
        if ($e -is [IO.FileNotFoundException] -or $e -is [IO.DirectoryNotFoundException]) { return $false }
        throw
    }
}
function RequireLocalPath([string]$Path) {
    Require ($Path -cmatch '^[A-Za-z]:\\[^\\]' -and
        ([IO.DriveInfo]::new($Path.Substring(0,3))).DriveType -eq [IO.DriveType]::Fixed) 'Expected fixed local fixture path.'
    $ancestors=[Collections.Generic.Stack[string]]::new()
    $leaf=[IO.FileInfo]::new($Path)
    $ancestors.Push($leaf.FullName)
    for($directory=$leaf.Directory; $null -ne $directory; $directory=$directory.Parent) {
        $ancestors.Push($directory.FullName)
    }
    foreach($item in $ancestors) {
        if (ExistsStrict $item) {
            Require (([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'Fixture has a reparse point.'
        }
    }
}
function WorkerKnownFolder([string]$Name) {
    Resolve-SRShortcutLabKnownFolder $Name $profile {
        param($Folder,$Option)
        Invoke-SRShortcutLabKnownFolderRead $Folder $Option {
            param($ShellFolder,$ShellOption)
            [Environment]::GetFolderPath($ShellFolder,$ShellOption)
        }
    } {
        param($Path,[bool]$MustExist)
        RequireLocalPath $Path
        if($MustExist) { Require ([IO.Directory]::Exists($Path)) 'Known folder directory absent.' }
    } {
        param($Path)
        if(ExistsStrict $Path) {
            Require (([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::Directory) -ne 0) 'Known folder is not a directory.'
        } else {
            $null=[IO.Directory]::CreateDirectory($Path)
        }
    } {
        param($Code)
        $script:step=$Code
    }
}
function UserRegKeys([string]$Path) {
    foreach($view in [Microsoft.Win32.RegistryView]::Registry32,[Microsoft.Win32.RegistryView]::Registry64) {
        $base=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser,$view)
        try {
            $key=$base.OpenSubKey($Path,$false)
            if ($null -ne $key) { $key }
        } finally { $base.Dispose() }
    }
}
function UserRegExists([string]$Path) {
    $keys=@(UserRegKeys $Path)
    try { $keys.Count -gt 0 } finally { foreach($key in $keys){ $key.Dispose() } }
}
function InstalledDirectory {
    $keys=@(UserRegKeys 'Software\SessionRecovery')
    try {
        $values=@($keys | ForEach-Object { $_.GetValue('InstallDir',$null) } | Where-Object { $null -ne $_ } | Select-Object -Unique)
        Require ($values.Count -eq 1) 'Missing or ambiguous registered install directory.'
        [IO.Path]::GetFullPath([string]$values[0]).TrimEnd('\')
    } finally { foreach($key in $keys){ $key.Dispose() } }
}

if (!$Worker) {
    LabContext # Refuses every non-hosted invocation before provisioning or MSI I/O.
    $event=Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json
    $pr=$event.pull_request
    $head=[string]$pr.head.sha; $base=[string]$pr.base.sha
    Require ($pr.head.repo.full_name -ieq $env:GITHUB_REPOSITORY -and $pr.head.ref -ceq $env:GITHUB_HEAD_REF -and
        $pr.base.ref -ceq 'main' -and $head -cmatch '^[0-9a-f]{40}$' -and $base -cmatch '^[0-9a-f]{40}$') 'Unapproved source.'
    Require ((git rev-parse HEAD) -ceq $env:GITHUB_SHA -and (git show -s --format=%P HEAD) -ceq "$base $head" -and
        (git rev-parse 'HEAD^{tree}') -ceq (git rev-parse "$head^{tree}")) 'Refresh the exact integrated tree first.'
    Add-Type -Path (Join-Path $PSScriptRoot 'MsiShortcutLabGuards.cs') -ErrorAction Stop
    . (Join-Path $PSScriptRoot 'MsiShortcutLabPolicy.ps1')
    $principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    Require ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'Hosted supervisor requires local user provisioning.'
    Require (!(TasksPresent) -and @(Get-Process -Name SessionRecovery -ErrorAction SilentlyContinue).Count -eq 0) 'Unexpected existing Session Recovery activity.'
    $source=(Resolve-Path -LiteralPath $MsiPath).Path
    Require ((Digest $source) -ieq $ExpectedDigest) 'Built MSI digest mismatch.'
    $name='srMsiLab'+[guid]::NewGuid().ToString('N').Substring(0,8)
    $root=Join-Path $env:ProgramData $name
    Require (!(ExistsStrict $root)) 'Unexpected lab root.'
    RequireLocalPath $root
    $null=New-Item -ItemType Directory -Path $root
    RequireLocalPath $root
    icacls.exe $root /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    $results=Join-Path $root 'results'
    $null=New-Item -ItemType Directory -Path $results
    $fixture=Join-Path $root 'fixture.msi'
    Copy-Item -LiteralPath $source -Destination $fixture
    foreach($file in 'Invoke-MsiShortcutLab.ps1','MsiShortcutLabPolicy.ps1','MsiShortcutLabNative.cs','MsiShortcutLabGuards.cs','InstallerUninstallShortcut.ps1') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $root
    }
    $password=ConvertTo-SecureString ('A7!'+[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
    $user=New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
    if (!(Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object { $_.SID -eq $user.SID })) {
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
    }
    # The alternate-user process may get a fresh environment block. Give it only
    # this fixed, supervisor-written scope receipt, not the runner's environment.
    [ordered]@{Schema=1; Repository=$env:GITHUB_REPOSITORY; Job=$env:GITHUB_JOB;
        Head=$env:GITHUB_HEAD_REF; Ref=$env:GITHUB_REF; Revision=$env:GITHUB_SHA;
        Scenario=$Scenario; Sid=$user.SID.Value; Sha256=$ExpectedDigest} | ConvertTo-Json -Compress |
        Set-Content -LiteralPath (Join-Path $root 'scope.json') -Encoding ascii
    icacls.exe $root /grant:r "*$($user.SID.Value):(OI)(CI)RX" | Out-Null
    icacls.exe $results /grant:r "*$($user.SID.Value):(OI)(CI)M" | Out-Null
    $credential=[PSCredential]::new("$env:COMPUTERNAME\$name",$password)
    $observer='SRMsiStart-'+$name
    Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='msiexec.exe'" -SourceIdentifier $observer | Out-Null
    try {
        $child=Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @(
            '-NoLogo','-NoProfile','-NonInteractive','-Sta','-File','Invoke-MsiShortcutLab.ps1','-Worker','-Scenario',$Scenario,
            '-MsiPath','fixture.msi','-ExpectedDigest',$ExpectedDigest,'-ExpectedSid',$user.SID.Value)
        $session=$child.SessionId
        function ObservedClient([int]$Id) {
            @((Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue) |
                ForEach-Object { $_.SourceEventArgs.NewEvent } | Where-Object {
                    $_.ProcessId -eq $Id -and $_.SessionId -eq $session -and
                    $null -ne $_.Sid -and ([Security.Principal.SecurityIdentifier]::new([byte[]]$_.Sid,0)).Value -ceq $user.SID.Value
                }).Count
        }
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $permitPid=0
        # The low-privilege worker requests the confirmation permit only after
        # observing the exact dialog. Read its tiny fixed record without
        # following links; independently recheck global task names now.
        while(!$child.HasExited -and $timer.Elapsed.TotalSeconds -lt 360) {
            if($permitPid -eq 0) {
                $ready=[MsiShortcutLabEvidence]::Read($results,'confirm-ready.txt',$true)
                if($null -ne $ready) {
                    $id=ConvertFrom-SRShortcutLabReady $ready
                    $count=ObservedClient $id
                    Require ($count -le 1) 'Ambiguous independent confirmation client.'
                    if($count -eq 1) {
                        Require (!(TasksPresent)) 'Unexpected scheduled task before confirmed uninstall.'
                        # This fixed location is writable only by the supervisor.
                        $permitTemp=Join-Path $root 'confirm-permit.tmp'
                        [IO.File]::WriteAllText($permitTemp,"permit $id",[Text.Encoding]::ASCII)
                        [IO.File]::Move($permitTemp,(Join-Path $root 'confirm-permit.txt'))
                        $permitPid=$id
                    }
                }
            }
            Start-Sleep -Milliseconds 100
        }
        Require ($child.HasExited) 'Incomplete shortcut lifecycle: worker timed out.'
        $receipt=ConvertFrom-SRShortcutLabStages ([MsiShortcutLabEvidence]::Read($results,'stages.txt',$false))
        if(!$receipt.Success) {
            Write-Host ("MSI shortcut lab failed at {0}; verified prefix stages={1}." -f $receipt.Failure,$receipt.Completed)
            throw 'Incomplete shortcut lifecycle.'
        }
        Require ($child.ExitCode -eq 0 -and $receipt.Completed -eq 8 -and $permitPid -eq $receipt.ConfirmPid -and
            (ObservedClient $receipt.CancelPid) -eq 1 -and (ObservedClient $receipt.ConfirmPid) -eq 1) 'Missing independent same-user shortcut client observation.'
        Require (!(TasksPresent) -and (Digest $fixture) -ieq $ExpectedDigest) 'Final hosted MSI assertions failed.'
        Write-Host ("Verified ordered stage count={0}, observed cancel PID={1} and confirm PID={2}." -f $receipt.Completed,$receipt.CancelPid,$receipt.ConfirmPid)
        Write-Host "Verified $Scenario actual uninstall link cancel/confirm and synthetic data retention, MSI SHA256=$ExpectedDigest, Windows build=$([Environment]::OSVersion.Version.Build)."
    } finally {
        Unregister-Event -SourceIdentifier $observer
        # The runner is a disposable VM. Never quietly uninstall on behalf of the worker,
        # remove residual files or elevate the worker to turn a failed observation green.
    }
    return
}

Require ($IsWindows -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq
    [Runtime.InteropServices.Architecture]::X64 -and $ExpectedSid -cmatch '^S-1-5-21-(\d+-){3}\d+$' -and
    (Split-Path -Leaf $PSScriptRoot) -cmatch '^srMsiLab[0-9a-f]{8}$' -and
    (Split-Path -Parent $PSScriptRoot) -ieq $env:ProgramData) 'Unexpected disposable worker root.'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
$principal=[Security.Principal.WindowsPrincipal]::new($identity)
Require ($identity.User.Value -ceq $ExpectedSid -and $identity.Name -cmatch '\\srMsiLab[0-9a-f]{8}$' -and
    !$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'Not the provisioned standard account.'
$log=Join-Path $PSScriptRoot 'results\stages.txt'
function Stage([string]$Message) { Add-Content -LiteralPath $log -Value $Message -Encoding ascii }
$step='worker-scope'
try {
    RequireLocalPath $PSScriptRoot
    $scopePath=Join-Path $PSScriptRoot 'scope.json'
    RequireLocalPath $scopePath
    $scope=Get-Content -Raw -LiteralPath $scopePath | ConvertFrom-Json
    Require ($scope.Schema -eq 1 -and $scope.Repository -ieq 'Bilalmesk/session-recovery' -and
        $scope.Job -ceq 'msi-shortcut-lab' -and $scope.Head -ceq 'dot/msi-shortcut-native-proof' -and
        $scope.Ref -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and $scope.Revision -cmatch '^[a-f0-9]{40}$' -and
        $scope.Scenario -ceq $Scenario -and $scope.Sid -ceq $ExpectedSid -and $scope.Sha256 -ieq $ExpectedDigest) 'Wrong supervisor scope.'
    $step='worker-profile'
    . (Join-Path $PSScriptRoot 'MsiShortcutLabPolicy.ps1')
    $profile=Get-ItemPropertyValue -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$ExpectedSid" -Name ProfileImagePath
    Assert-SRShortcutLabProfilePath $profile
    Require ((Split-Path -Leaf $profile) -ilike "$([Environment]::UserName)*" -and
        (Test-Path -LiteralPath "Registry::HKEY_USERS\$ExpectedSid")) 'Profile not loaded.'
    RequireLocalPath $profile
    Require ([IO.Directory]::Exists($profile)) 'Profile directory absent.'
    $env:USERPROFILE=$profile
    $env:USERNAME=[Environment]::UserName
    $env:HOME=$profile
    $env:APPDATA=Join-Path $profile 'AppData\Roaming'
    $env:LOCALAPPDATA=Join-Path $profile 'AppData\Local'
    $local=WorkerKnownFolder 'LocalApplicationData'
    $step='worker-profile'
    Require ($local -ieq $env:LOCALAPPDATA) 'Wrong local known folder.'
    $env:TEMP=$env:TMP=Join-Path $local 'Temp'
    RequireLocalPath $env:TEMP
    $null=[IO.Directory]::CreateDirectory($env:TEMP)
    RequireLocalPath $env:TEMP
    Add-Type -Path @((Join-Path $PSScriptRoot 'MsiShortcutLabGuards.cs'),(Join-Path $PSScriptRoot 'MsiShortcutLabNative.cs')) -ErrorAction Stop
    . (Join-Path $PSScriptRoot 'InstallerUninstallShortcut.ps1')
    [MsiShortcutLabNative]::RequireNormalDesktop()
    $self=[MsiShortcutLabNative]::Self()
    Require ($self.Medium -and $self.Sid -ceq $ExpectedSid -and $self.Session -gt 0) 'Expected medium standard-user desktop.'
    Stage 'standard desktop'

    # Only finite phase names leave the worker; no exception text, paths or raw MSI values.
    $step='fixture-digest'
    $msi=Join-Path $PSScriptRoot 'fixture.msi'
    Require ($MsiPath -ceq 'fixture.msi' -and (Digest $msi) -ieq $ExpectedDigest) 'Worker MSI digest mismatch.'
    $step='fixture-database'
    $installer=New-Object -ComObject WindowsInstaller.Installer
    $database=$installer.OpenDatabase($msi,0)
    function Property([string]$Name) {
        $view=$database.OpenView("SELECT Value FROM Property WHERE Property='$Name'")
        try { $null=$view.Execute(); [string]$view.Fetch().StringData(1) } finally { $null=$view.Close() }
    }
    $step='fixture-product-code'
    $code=Property 'ProductCode'
    Require ($code -cmatch '^\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}$') 'Unexpected product code.'
    $step='fixture-product-name'
    Require ((Property 'ProductName') -ceq 'Session Recovery') 'Unexpected product name.'
    $step='fixture-product-state'
    Require ([MsiShortcutLabNative]::ProductState($code) -eq -1) 'Unexpected product state.'
    $step='fixture-data-paths'
    $data=Join-Path $local 'SessionRecovery'
    $app=if($Scenario -ceq 'Default'){Join-Path $data 'app'}else{Join-Path $local 'SR Custom Folder\app'}
    $programs=WorkerKnownFolder 'Programs'
    $startup=WorkerKnownFolder 'Startup'
    $desktop=WorkerKnownFolder 'DesktopDirectory'
    $step='fixture-data-paths'
    $link=Join-Path $programs 'Session Recovery\Uninstall Session Recovery.lnk'
    $startLinks=@('Session Recovery - Background.lnk','Session Recovery - Restore Prompt.lnk') | ForEach-Object { Join-Path $startup $_ }
    $desktopLink=Join-Path $desktop 'Session Recovery.lnk'
    $arp="Software\Microsoft\Windows\CurrentVersion\Uninstall\$code"
    foreach($path in $data,(Split-Path -Parent $app),(Split-Path -Parent $link),$desktopLink){
        $step='fixture-locality'
        RequireLocalPath $path
        $step='fixture-existing-path'
        Require (!(ExistsStrict $path)) 'Previous data or installation exists.'
    }
    $step='fixture-startup'
    foreach($path in $startLinks){Require (!(ExistsStrict $path)) 'Existing startup registration.'}
    $step='fixture-registry'
    Require (!(UserRegExists 'Software\SessionRecovery') -and !(UserRegExists $arp)) 'Existing installation registration.'

    $step='install-exact-msi'
    $installArgs=@('/i',('"'+$msi+'"'),'/qn','/norestart','/l*v',('"'+(Join-Path $PSScriptRoot 'results\install.log')+'"'))
    if($Scenario -ceq 'Custom'){$installArgs += ('INSTALLFOLDER="'+$app+'"')}
    $install=Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList $installArgs -WorkingDirectory $PSScriptRoot -PassThru
    Require ($install.WaitForExit(120000) -and $install.ExitCode -eq 0) 'Standard-user install failed.'
    function VerifyInstalled {
        Require ([MsiShortcutLabNative]::ProductState($code) -eq 5 -and (UserRegExists $arp) -and
            (InstalledDirectory) -ieq $app -and (ExistsStrict (Join-Path $app 'SessionRecovery.exe'))) 'Wrong installed product or path.'
        RequireLocalPath $app
        RequireLocalPath $link
        foreach($p in $startLinks+$desktopLink){ Require (ExistsStrict $p) 'Expected installed shortcut missing.' }
        Assert-SRUninstallShortcutMetadata $database $code
    }
    VerifyInstalled
    Stage 'installed metadata'
    $step='seed-retained-fixture'
    $snapshotRoot=Join-Path $data 'snapshots'
    $null=[IO.Directory]::CreateDirectory($snapshotRoot)
    $paths=@{
        configuration= (Join-Path $data 'config.json')
        snapshot= (Join-Path $snapshotRoot 'session-fixture.json')
        sibling= (Join-Path (Split-Path -Parent $app) 'retained-fixture.txt')
    }
    $contents=@{configuration='{"language":"en"}';snapshot='{"synthetic":true}';sibling='disposable fixture sibling'}
    $hashes=@{}
    foreach($key in $paths.Keys) {
        RequireLocalPath $paths[$key]
        Require (!(ExistsStrict $paths[$key])) 'Fixture unexpectedly exists.'
        [IO.File]::WriteAllText($paths[$key],$contents[$key])
        $hashes[$key]=Digest $paths[$key]
    }
    function RetainedHashes {
        $current=@{}
        foreach($key in $paths.Keys) { RequireLocalPath $paths[$key]; $current[$key]=Digest $paths[$key] }
        $current
    }

    $images=@('System','SystemX86')|ForEach-Object { Join-Path ([Environment]::GetFolderPath($_)) 'msiexec.exe' }
    function VerifyClient([IntPtr]$Handle,[int]$Id) {
        Require ([MsiShortcutLabNative]::Running($Handle)) 'Shortcut client already exited.'
        $observed=[MsiShortcutLabNative]::Describe($Handle)
        $cim=Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$Id"
        $actual=@{Pid=$observed.Pid;Session=$observed.Session;Sid=$observed.Sid;Image=$observed.Image;Medium=$observed.Medium;
            Arguments=[MsiShortcutLabNative]::ParseCommandLine($cim.CommandLine)}
        Assert-SRShortcutLabClient $actual $Id $self.Session $ExpectedSid $images $code
    }
    function InvokeLink([switch]$Cancel) {
        VerifyInstalled # Check exact real link, never regenerate or modify it.
        $handle=[MsiShortcutLabNative]::StartLink($link)
        try {
            $client=[MsiShortcutLabNative]::Describe($handle)
            VerifyClient $handle $client.Pid
            $phase=if($Cancel){'cancel'}else{'confirm'}
            Stage "client $phase $($client.Pid)"
            $choice=$null
            $timer=[Diagnostics.Stopwatch]::StartNew()
            while($timer.Elapsed.TotalSeconds -lt 60 -and $null -eq $choice) {
                $choice=Select-SRShortcutLabConfirmation @([MsiShortcutLabNative]::Dialogs($handle,$client.Pid)) $client.Pid -Cancel:$Cancel
                if($null -eq $choice){Start-Sleep -Milliseconds 100}
            }
            Require ($null -ne $choice) 'Expected exact MSI confirmation not observed.'
            if(!$Cancel) {
                # Atomic publication of a bounded readiness record. The supervisor
                # independently verifies process ownership and rechecks tasks.
                $temporary=Join-Path $PSScriptRoot 'results\confirm-ready.tmp'
                $readyPath=Join-Path $PSScriptRoot 'results\confirm-ready.txt'
                [IO.File]::WriteAllText($temporary,"ready $($client.Pid)",[Text.Encoding]::ASCII)
                [IO.File]::Move($temporary,$readyPath)
                $permit=Join-Path $PSScriptRoot 'confirm-permit.txt'
                $deadline=[Diagnostics.Stopwatch]::StartNew()
                while(!(ExistsStrict $permit) -and $deadline.Elapsed.TotalSeconds -lt 30) {
                    [MsiShortcutLabNative]::RequireNormalDesktop()
                    Require ([MsiShortcutLabNative]::Running($handle)) 'Confirmation client exited before permit.'
                    Start-Sleep -Milliseconds 100
                }
                RequireLocalPath $permit
                Require ((ExistsStrict $permit) -and ([IO.File]::ReadAllText($permit)) -ceq "permit $($client.Pid)") 'Missing exact supervisor permit.'
                Stage 'confirm permitted'
            }
            # The native adapter invokes the same full confirmation predicate again,
            # plus a fresh exact product-command-line and client/token check before sending.
            [MsiShortcutLabNative]::Click($handle,$client,$choice,[Action]{ VerifyClient $handle $client.Pid })
            [MsiShortcutLabNative]::WaitExit($handle,90000)
        } finally { [MsiShortcutLabNative]::Close($handle) }
    }

    $step='explicit-cancellation'
    $cancelExit=InvokeLink -Cancel
    Require ($cancelExit -eq 1602) 'Unexpected cancel exit code.'
    VerifyInstalled
    $afterCancel=RetainedHashes
    foreach($key in $hashes.Keys){Require ($afterCancel[$key] -ceq $hashes[$key]) 'Cancel changed retained fixture.'}
    Stage 'cancel preserved'

    $step='explicit-uninstall'
    $exitCode=InvokeLink
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while($exitCode -eq 0 -and (ExistsStrict $app) -and $timer.Elapsed.TotalSeconds -lt 15){Start-Sleep -Milliseconds 500}
    $startExists=@($startLinks | Where-Object { ExistsStrict $_ }).Count -ne 0
    # No post-uninstall cleanup; an empty residual application directory fails.
    $actual=@{Exit=$exitCode; ProductState=[MsiShortcutLabNative]::ProductState($code); AppExists=(ExistsStrict $app);
        LinkExists=(ExistsStrict $link);InstallKeyExists=(UserRegExists 'Software\SessionRecovery');ArpExists=(UserRegExists $arp);
        StartupExists=$startExists;DesktopExists=(ExistsStrict $desktopLink);Retained=(RetainedHashes)}
    Assert-SRShortcutLabCompletion $actual $hashes
    Require ((Digest $msi) -ieq $ExpectedDigest) 'MSI changed.'
    Stage 'retained cleanup'
    Stage 'complete'
    exit 0
} catch {
    Stage ("FAIL "+$step)
    # Print only bounded stage names, not windows/paths/environment or MSI arguments.
    exit 1
}
