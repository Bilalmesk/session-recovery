function Test-SRShortcutLabTaskName {
    param([string]$Name)
    $Name -iin @('SessionRecovery-Snapshot','SessionRecovery-RestorePrompt')
}
# Decisions over observations only. The native adapter and worker perform I/O.
function Assert-SRShortcutLabClient {
    param([hashtable]$Actual,[int]$Id,[int]$Session,[string]$Sid,[string[]]$Images,[string]$ProductCode)
    if ($Id -le 0 -or $Session -le 0 -or $Actual.Pid -ne $Id -or $Actual.Session -ne $Session -or
        $Actual.Sid -cne $Sid -or -not ($Actual.Medium -is [bool] -and $Actual.Medium) -or
        $Images -inotcontains $Actual.Image) {
        throw 'Wrong uninstall client identity.'
    }
    $argsObserved=@($Actual.Arguments)
    if ($argsObserved.Count -ne 3 -or
        [IO.Path]::GetFileName(($argsObserved[0] -replace '\\','/')) -ine 'msiexec.exe' -or
        $argsObserved[1] -ine '/x' -or $argsObserved[2] -ine $ProductCode) {
        throw 'Wrong uninstall client arguments.'
    }
}

function ConvertTo-SRShortcutLabWindows {
    param([object[]]$Windows)
    foreach($window in $Windows) {
        if($window -is [MsiShortcutLabConfirmation+Window]) { $window; continue }
        $value=[MsiShortcutLabConfirmation+Window]::new()
        foreach($field in 'Handle','Pid','Id','Class','Text','Visible','Enabled') {
            if($null -ne $window.PSObject.Properties[$field]) { $value.$field=$window.$field }
        }
        if($null -ne $window.PSObject.Properties['Children']) {
            $value.Children=@(ConvertTo-SRShortcutLabWindows $window.Children)
        }
        $value
    }
}
function Select-SRShortcutLabConfirmation {
    param([object[]]$Windows,[int]$Id,[switch]$Cancel)
    [MsiShortcutLabConfirmation]::Select(@(ConvertTo-SRShortcutLabWindows $Windows),$Id,$Cancel.IsPresent)
}
function Confirm-SRShortcutLabSelection {
    param([object[]]$Windows,[int]$Id,[MsiShortcutLabConfirmation+Choice]$Choice)
    [MsiShortcutLabConfirmation]::Revalidate(@(ConvertTo-SRShortcutLabWindows $Windows),$Id,$Choice)
}
function Assert-SRShortcutLabEvidenceFile {
    param([uint32]$Attributes,[uint32]$FileType,[uint32]$Links,[long]$Size,[int]$Cap)
    [MsiShortcutLabEvidence]::ValidateFile($Attributes,$FileType,$Links,$Size,$Cap)
}
function Assert-SRShortcutLabEvidenceDirectory {
    param([uint32]$Attributes,[uint32]$FileType)
    [MsiShortcutLabEvidence]::ValidateDirectory($Attributes,$FileType)
}
# The disposable account uses only the documented default profile locations.
# Validate the profile lexically before invoking any filesystem or shell operation.
function Assert-SRShortcutLabProfilePath {
    param([string]$Profile)
    if ($Profile -cnotmatch '^[A-Za-z]:\\[^\\/:*?"<>|\x00-\x1f]+(?:\\[^\\/:*?"<>|\x00-\x1f]+)*\z' -or
        @($Profile.Substring(3).Split('\') | Where-Object { $_ -cin @('.','..') -or $_.EndsWith('.') -or $_.EndsWith(' ') }).Count -ne 0) {
        throw 'Invalid disposable profile path.'
    }
}
# .NET's Windows Environment.GetFolderPath can return LOCALAPPDATA after a
# failed SHGetKnownFolderPath. The worker supplies that variable itself, so its
# value is not an independent observation. Suppress only the process fallback
# for these synchronous reads and restore it even when the shell lookup fails.
function Invoke-SRShortcutLabKnownFolderRead {
    param([string]$Name,[string]$Option,[scriptblock]$Lookup)
    if ($Option -cnotin @('DoNotVerify','None')) { throw 'Invalid known folder read option.' }
    if ($Name -cne 'LocalApplicationData') { & $Lookup $Name $Option; return }
    $saved=Get-Item Env:LOCALAPPDATA -ErrorAction SilentlyContinue
    try {
        if ($null -ne $saved) { Remove-Item Env:LOCALAPPDATA -ErrorAction Stop }
        if (![string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable('LOCALAPPDATA'))) {
            throw 'Local known folder fallback still available.'
        }
        & $Lookup $Name $Option
    } finally {
        if ($null -ne $saved) { Set-Item Env:LOCALAPPDATA -Value $saved.Value -ErrorAction Stop }
        elseif (Test-Path Env:LOCALAPPDATA) { Remove-Item Env:LOCALAPPDATA -ErrorAction Stop }
    }
}
function Resolve-SRShortcutLabKnownFolder {
    param([string]$Name,[string]$Profile,[scriptblock]$ReadFolder,[scriptblock]$CheckPath,
        [scriptblock]$ProvisionDirectory,[scriptblock]$SetPhase)
    Assert-SRShortcutLabProfilePath $Profile
    switch -CaseSensitive ($Name) {
        'LocalApplicationData' { $suffix='AppData\Local'; $tag='profile-local' }
        'Programs' { $suffix='AppData\Roaming\Microsoft\Windows\Start Menu\Programs'; $tag='fixture-programs' }
        'Startup' { $suffix='AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup'; $tag='fixture-startup-folder' }
        'DesktopDirectory' { $suffix='Desktop'; $tag='fixture-desktop' }
        default { throw 'Unknown disposable known folder.' }
    }
    $expected=$Profile+'\'+$suffix
    # DoNotVerify is read-only. Never ask the shell to create a redirected path.
    $null=& $SetPhase "$tag-lookup"
    $observed=& $ReadFolder $Name 'DoNotVerify'
    if (!($observed -is [string]) -or [string]::IsNullOrEmpty($observed)) { throw 'Missing known folder path.' }
    $null=& $SetPhase "$tag-boundary"
    if (![string]::Equals($observed,$expected,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected known folder path.' }
    $null=& $CheckPath $expected $false
    $null=& $SetPhase "$tag-provision"
    $null=& $ProvisionDirectory $expected
    $null=& $SetPhase "$tag-verify"
    $null=& $CheckPath $expected $true
    $verified=& $ReadFolder $Name 'None'
    if (!($verified -is [string]) -or ![string]::Equals($verified,$expected,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Known folder changed or unavailable.'
    }
    $expected
}
function ConvertFrom-SRShortcutLabReady {
    param([string]$Text)
    $id=0
    if($null -eq $Text -or $Text.Length -gt 32 -or $Text -cnotmatch '^ready ([1-9][0-9]{0,9})\z' -or
        ![int]::TryParse($Matches[1],[ref]$id) -or $id -le 0) { throw 'Invalid worker readiness.' }
    $id
}
function ConvertFrom-SRShortcutLabStages {
    param([string]$Text)
    if([string]::IsNullOrEmpty($Text) -or $Text.Length -gt 512 -or !$Text.EndsWith("`n")) { throw 'Invalid worker receipt.' }
    $normalized=$Text -replace "`r`n","`n"
    $lines=@($normalized.Substring(0,$normalized.Length-1) -split "`n")
    # Only generated fixed stage names and positive bounded PID values are accepted,
    # not arbitrary worker output, exception text, paths or workflow commands.
    $expected=@('standard desktop','installed metadata','client cancel','cancel preserved',
        'client confirm','confirm permitted','retained cleanup','complete')
    $failAt=@{'worker-scope'=@(0);'worker-profile'=@(0);
        'fixture-digest'=@(1);'fixture-database'=@(1);'fixture-product-code'=@(1);
        'fixture-product-name'=@(1);'fixture-product-state'=@(1);'fixture-data-paths'=@(1);
        'profile-local-lookup'=@(0);'profile-local-boundary'=@(0);'profile-local-provision'=@(0);'profile-local-verify'=@(0);
        'fixture-programs-lookup'=@(1);'fixture-programs-boundary'=@(1);'fixture-programs-provision'=@(1);'fixture-programs-verify'=@(1);
        'fixture-startup-folder-lookup'=@(1);'fixture-startup-folder-boundary'=@(1);'fixture-startup-folder-provision'=@(1);'fixture-startup-folder-verify'=@(1);
        'fixture-desktop-lookup'=@(1);'fixture-desktop-boundary'=@(1);'fixture-desktop-provision'=@(1);'fixture-desktop-verify'=@(1);
        'fixture-locality'=@(1);'fixture-existing-path'=@(1);'fixture-startup'=@(1);'fixture-registry'=@(1);
        'install-exact-msi'=@(1);'seed-retained-fixture'=@(2);
        'explicit-cancellation'=@(2,3);'explicit-uninstall'=@(4,5,6,7)}
    $receipt=[pscustomobject]@{Success=$false;Completed=0;CancelPid=0;ConfirmPid=0;Failure=$null}
    for($i=0;$i -lt $lines.Count;$i++){
        $line=$lines[$i]
        if($line -cmatch '^FAIL ([a-z-]+)$'){
            $failure=$Matches[1]
            if($i -ne $lines.Count-1 -or !$failAt.ContainsKey($failure) -or $failAt[$failure] -notcontains $i) { throw 'Invalid worker receipt.' }
            # Hashtable keys are case-insensitive; the regex above binds lowercase.
            $receipt.Failure=$failure
            return $receipt
        }
        if($i -ge $expected.Count){throw 'Invalid worker receipt.'}
        if($i -in @(2,4)){
            $id=0
            if($line -cnotmatch ('^'+$expected[$i]+' ([1-9][0-9]{0,9})$') -or
                ![int]::TryParse($Matches[1],[ref]$id) -or $id -le 0){throw 'Invalid worker receipt.'}
            if($i -eq 2){$receipt.CancelPid=$id}else{
                if($receipt.CancelPid -eq $id){throw 'Invalid worker receipt.'}
                $receipt.ConfirmPid=$id
            }
        } elseif($line -cne $expected[$i]){throw 'Invalid worker receipt.'}
        $receipt.Completed++
    }
    if($receipt.Completed -ne $expected.Count){throw 'Invalid worker receipt.'}
    $receipt.Success=$true
    $receipt
}

function Assert-SRShortcutLabCompletion {
    param([hashtable]$Actual,[hashtable]$ExpectedHashes)
    if (-not $Actual.ContainsKey('Exit') -or $Actual.Exit -ne 0 -or
        -not $Actual.ContainsKey('ProductState') -or $Actual.ProductState -ne -1) {
        throw 'Wrong uninstall completion exit or product state.'
    }
    foreach ($key in 'AppExists','LinkExists','InstallKeyExists','ArpExists','StartupExists','DesktopExists') {
        if (!$Actual.ContainsKey($key) -or $Actual[$key] -isnot [bool] -or $Actual[$key]) {
            throw "Wrong uninstall completion: $key."
        }
    }
    if ($ExpectedHashes.Count -lt 3 -or $Actual.Retained -isnot [hashtable] -or
        $Actual.Retained.Count -ne $ExpectedHashes.Count) {
        throw 'Missing retained fixture evidence.'
    }
    foreach ($key in $ExpectedHashes.Keys) {
        if (-not $Actual.Retained.ContainsKey($key) -or $Actual.Retained[$key] -cne $ExpectedHashes[$key]) {
            throw 'Changed retained fixture data.'
        }
    }
}
