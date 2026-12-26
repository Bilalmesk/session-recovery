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
        'fixture-product-name'=@(1);'fixture-product-state'=@(1);'fixture-folders'=@(1);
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
