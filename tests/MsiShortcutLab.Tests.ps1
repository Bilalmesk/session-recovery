BeforeAll {
    if(!('MsiShortcutLabConfirmation' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'MsiShortcutLabGuards.cs') -ErrorAction Stop }
    . (Join-Path $PSScriptRoot 'MsiShortcutLabPolicy.ps1')
    $script:code = '{D98D080F-B45E-483A-957D-49A1FF9B568C}'
    $script:sid = 'S-1-5-21-123-456-789-1001'
    $script:system = 'C:\Windows\SysWOW64\msiexec.exe'
    function New-Dialog {
        [pscustomobject]@{
            Handle=10; Pid=42; Class='#32770'; Text='Windows Installer'; Enabled=$true; Visible=$true
            Children=@(
                [pscustomobject]@{ Handle=11; Pid=42; Class='Static'; Text='Are you sure you want to uninstall this product?'; Id=65535; Visible=$true; Enabled=$true }
                [pscustomobject]@{ Handle=12; Pid=42; Class='Button'; Text='&Yes'; Id=6; Visible=$true; Enabled=$true }
                [pscustomobject]@{ Handle=13; Pid=42; Class='Button'; Text='&No'; Id=7; Visible=$true; Enabled=$true }
            )
        }
    }
}

Describe 'Owned uninstall client policy' {
    BeforeEach {
        $actual = @{ Pid=42; Session=1; Sid=$script:sid; Image=$script:system; Arguments=@($script:system,'/x',$script:code); Medium=$true }
    }
    It 'permits only the observed same-user, same-session exact MSI client' {
        { Assert-SRShortcutLabClient $actual 42 1 $script:sid @($script:system) $script:code } | Should -Not -Throw
    }
    It 'rejects <Field> substitutions' -TestCases @(
        @{Field='Pid'; Value=43}, @{Field='Session'; Value=2},
        @{Field='Sid'; Value='S-1-5-18'}, @{Field='Image'; Value='C:\Temp\msiexec.exe'},
        @{Field='Medium'; Value=$false}
    ) {
        param($Field,$Value)
        $actual[$Field]=$Value
        { Assert-SRShortcutLabClient $actual 42 1 $script:sid @($script:system) $script:code } | Should -Throw '*uninstall client identity*'
    }
    It 'refuses changed, quiet or unrelated arguments' -TestCases @(
        @{Args=@('/i','{D98D080F-B45E-483A-957D-49A1FF9B568C}')},
        @{Args=@('/x','{AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA}')},
        @{Args=@('/x','{D98D080F-B45E-483A-957D-49A1FF9B568C}','/qn')}
    ) {
        param($Args)
        $actual.Arguments=@($script:system)+$Args
        { Assert-SRShortcutLabClient $actual 42 1 $script:sid @($script:system) $script:code } | Should -Throw '*uninstall client arguments*'
    }
}

Describe 'Owned uninstall confirmation policy' {
    It 'chooses the exact affirmative button of the matching product-code client' {
        (Select-SRShortcutLabConfirmation @((New-Dialog)) 42).Button | Should -Be 12
    }
    It 'chooses the explicit negative button for a cancellation control' {
        (Select-SRShortcutLabConfirmation @((New-Dialog)) 42 -Cancel).Button | Should -Be 13
    }
    It 'waits instead of accepting a dialog belonging to another process' {
        $d=New-Dialog
        $d.Pid=99
        Select-SRShortcutLabConfirmation @($d) 42 | Should -BeNullOrEmpty
    }
    It 'refuses two matching dialogs' {
        { Select-SRShortcutLabConfirmation @((New-Dialog),(New-Dialog)) 42 } | Should -Throw '*ambiguous confirmation*'
    }
    It 'refuses a non-MSI or unexpected modal' -TestCases @(
        @{Field='Class';Value='hijack'},@{Field='Text';Value='User Account Control'},@{Field='Enabled';Value=$false}
    ) {
        param($Field,$Value)
        $d=New-Dialog
        $d.$Field=$Value
        { Select-SRShortcutLabConfirmation @($d) 42 } | Should -Throw '*unexpected confirmation*'
    }
    It 'refuses a mismatched body' {
        $d=New-Dialog
        $d.Children[0].Text='Install this product?'
        { Select-SRShortcutLabConfirmation @($d) 42 } | Should -Throw '*unexpected confirmation*'
    }
    It 'refuses a <Case> affirmative control' -TestCases @(
        @{Case='foreign'; Field='Pid'; Value=99},
        @{Case='disabled'; Field='Enabled'; Value=$false},
        @{Case='hidden'; Field='Visible'; Value=$false},
        @{Case='wrong id'; Field='Id'; Value=1},
        @{Case='wrong caption'; Field='Text'; Value='OK'}
    ) {
        param($Case,$Field,$Value)
        $d=New-Dialog
        $d.Children[1].$Field=$Value
        { Select-SRShortcutLabConfirmation @($d) 42 } | Should -Throw '*unexpected confirmation*'
    }
    It 'refuses an extra matching button' {
        $d=New-Dialog
        $d.Children += $d.Children[1]
        { Select-SRShortcutLabConfirmation @($d) 42 } | Should -Throw '*unexpected confirmation*'
    }
}

Describe 'Observed uninstall completion policy' {
    BeforeEach {
        $actual=@{Exit=0; ProductState=-1; AppExists=$false; LinkExists=$false; InstallKeyExists=$false; ArpExists=$false; StartupExists=$false; DesktopExists=$false; TasksExist=$false; Retained=@{configuration='ABC';snapshot='DEF';sibling='ABC'}}
        $expected=@{configuration='ABC';snapshot='DEF';sibling='ABC'}
    }
    It 'requires every cleanup and every retained hash' {
        { Assert-SRShortcutLabCompletion $actual $expected } | Should -Not -Throw
    }
    It 'does not accept removal without exit zero or with registered product' -TestCases @(
        @{Field='Exit'; Value=1602},@{Field='ProductState'; Value=5}
    ) {
        param($Field,$Value)
        $actual[$Field]=$Value
        { Assert-SRShortcutLabCompletion $actual $expected } | Should -Throw '*uninstall completion*'
    }
    It 'refuses absent evidence or residual <Field>' -TestCases @(
        @{Field='AppExists'},@{Field='LinkExists'},@{Field='InstallKeyExists'},@{Field='ArpExists'},@{Field='StartupExists'},@{Field='DesktopExists'}
    ) {
        param($Field)
        $actual[$Field]=$true
        { Assert-SRShortcutLabCompletion $actual $expected } | Should -Throw '*uninstall completion*'
        $actual.Remove($Field)
        { Assert-SRShortcutLabCompletion $actual $expected } | Should -Throw '*uninstall completion*'
    }
    It 'refuses missing or changed retained data' {
        $actual.Retained.snapshot='BAD'
        { Assert-SRShortcutLabCompletion $actual $expected } | Should -Throw '*retained fixture*'
        $actual.Retained.Remove('snapshot')
        { Assert-SRShortcutLabCompletion $actual $expected } | Should -Throw '*retained fixture*'
    }
}

Describe 'Immediate confirmation revalidation' {
    It 'revalidates the unchanged exact dialog and both buttons' {
        $choice=Select-SRShortcutLabConfirmation @((New-Dialog)) 42
        (Confirm-SRShortcutLabSelection @((New-Dialog)) 42 $choice).Button | Should -Be 12
    }
    It 'refuses a changed body after the first selection' {
        $d=New-Dialog
        $choice=Select-SRShortcutLabConfirmation @($d) 42
        $d.Children[0].Text='Something else?'
        { Confirm-SRShortcutLabSelection @($d) 42 $choice } | Should -Throw '*unexpected confirmation*'
    }
    It 'refuses an added owned window after the first selection' {
        $d=New-Dialog
        $choice=Select-SRShortcutLabConfirmation @($d) 42
        { Confirm-SRShortcutLabSelection @($d,(New-Dialog)) 42 $choice } | Should -Throw '*ambiguous confirmation*'
    }
    It 'refuses an extra affirmative button after the first selection' {
        $d=New-Dialog
        $choice=Select-SRShortcutLabConfirmation @($d) 42
        $d.Children += $d.Children[1]
        { Confirm-SRShortcutLabSelection @($d) 42 $choice } | Should -Throw '*unexpected confirmation*'
    }
    It 'refuses a different button handle after the first selection' {
        $d=New-Dialog
        $choice=Select-SRShortcutLabConfirmation @($d) 42
        $d.Children[1].Handle=99
        { Confirm-SRShortcutLabSelection @($d) 42 $choice } | Should -Throw '*confirmation changed*'
    }
}

Describe 'Elevated evidence reader boundary' {
    It 'permits a small ordinary single-linked disk file' {
        { Assert-SRShortcutLabEvidenceFile -Attributes 0 -FileType 1 -Links 1 -Size 256 -Cap 512 } | Should -Not -Throw
    }
    It 'rejects <Case> files' -TestCases @(
        @{Case='reparse'; Attributes=1024; FileType=1; Links=1; Size=20},
        @{Case='directory'; Attributes=16; FileType=1; Links=1; Size=20},
        @{Case='pipe'; Attributes=0; FileType=3; Links=1; Size=20},
        @{Case='device'; Attributes=64; FileType=1; Links=1; Size=20},
        @{Case='hard link'; Attributes=0; FileType=1; Links=2; Size=20},
        @{Case='oversized'; Attributes=0; FileType=1; Links=1; Size=513},
        @{Case='empty'; Attributes=0; FileType=1; Links=1; Size=0}
    ) {
        param($Attributes,$FileType,$Links,$Size)
        { Assert-SRShortcutLabEvidenceFile -Attributes $Attributes -FileType $FileType -Links $Links -Size $Size -Cap 512 } | Should -Throw '*invalid evidence*'
    }
}

Describe 'Pinned evidence directory boundary' {
    It 'permits a real disk directory' {
        { Assert-SRShortcutLabEvidenceDirectory -Attributes 16 -FileType 1 } | Should -Not -Throw
    }
    It 'rejects reparse directories and non-directory paths' {
        { Assert-SRShortcutLabEvidenceDirectory -Attributes 1040 -FileType 1 } | Should -Throw '*invalid evidence*'
        { Assert-SRShortcutLabEvidenceDirectory -Attributes 0 -FileType 1 } | Should -Throw '*invalid evidence*'
        { Assert-SRShortcutLabEvidenceDirectory -Attributes 16 -FileType 3 } | Should -Throw '*invalid evidence*'
    }
}

Describe 'Known-folder reads cannot use the injected LOCALAPPDATA fallback' {
    BeforeEach {
        $savedLocalAppData=Get-Item Env:LOCALAPPDATA -ErrorAction SilentlyContinue
        $env:LOCALAPPDATA='C:\SyntheticInjected\Local'
    }
    AfterEach {
        if ($null -ne $savedLocalAppData) { Set-Item Env:LOCALAPPDATA -Value $savedLocalAppData.Value }
        else { Remove-Item Env:LOCALAPPDATA -ErrorAction SilentlyContinue }
    }
    It 'suppresses only the worker fallback for a local <Option> read, then restores it' -TestCases @(
        @{Option='DoNotVerify'},@{Option='None'}
    ) {
        param($Option)
        Invoke-SRShortcutLabKnownFolderRead 'LocalApplicationData' $Option {
            param($Folder,$ActualOption)
            $Folder | Should -BeExactly 'LocalApplicationData'
            $ActualOption | Should -BeExactly $Option
            [Environment]::GetEnvironmentVariable('LOCALAPPDATA') | Should -BeNullOrEmpty
            'C:\ActualShell\Local'
        } | Should -BeExactly 'C:\ActualShell\Local'
        $env:LOCALAPPDATA | Should -BeExactly 'C:\SyntheticInjected\Local'
    }
    It 'restores the worker environment even when the native local lookup throws' {
        { Invoke-SRShortcutLabKnownFolderRead 'LocalApplicationData' 'DoNotVerify' {
            [Environment]::GetEnvironmentVariable('LOCALAPPDATA') | Should -BeNullOrEmpty
            throw 'Synthetic native failure.'
        } } | Should -Throw '*synthetic native failure*'
        $env:LOCALAPPDATA | Should -BeExactly 'C:\SyntheticInjected\Local'
    }
    It 'does not allow the shell Create option, even by mistaken caller' {
        { Invoke-SRShortcutLabKnownFolderRead 'LocalApplicationData' 'Create' { throw 'Lookup should not run.' } } | Should -Throw '*invalid known folder read option*'
        $env:LOCALAPPDATA | Should -BeExactly 'C:\SyntheticInjected\Local'
    }
    It 'does not modify the environment of ordinary known-folder lookups' {
        Invoke-SRShortcutLabKnownFolderRead 'Programs' 'DoNotVerify' {
            [Environment]::GetEnvironmentVariable('LOCALAPPDATA') | Should -BeExactly 'C:\SyntheticInjected\Local'
            'C:\ActualShell\Programs'
        } | Should -BeExactly 'C:\ActualShell\Programs'
    }
    It 'keeps a genuinely missing local fallback absent after lookup' {
        Remove-Item Env:LOCALAPPDATA
        Invoke-SRShortcutLabKnownFolderRead 'LocalApplicationData' 'None' {
            'C:\ActualShell\Local'
        } | Should -BeExactly 'C:\ActualShell\Local'
        (Test-Path Env:LOCALAPPDATA) | Should -BeFalse
    }
}

Describe 'Owned disposable known-folder initialization' {
    BeforeAll {
        $script:profileRoot='C:\Users\srMsiLab1234abcd'
        function Invoke-OwnedFolderFixture {
            param([string]$Name,[hashtable]$State,[string]$Profile=$script:profileRoot)
            $read={
                param($Folder,$Option)
                $State.Calls.Add("read:$Folder/$Option")
                if ($Option -ceq 'DoNotVerify') { $State.Observed } else { $State.Verified }
            }.GetNewClosure()
            $check={
                param($Path,[bool]$MustExist)
                $State.Calls.Add("guard:$Path/$MustExist")
                $State.Checks++
                if ($State.Checks -eq $State.RejectGuard) { throw 'Synthetic nonlocal/reparse ancestor.' }
                if ($State.Missing -and $MustExist) { throw 'Synthetic absent directory.' }
            }.GetNewClosure()
            $provision={
                param($Path)
                $State.Calls.Add("provision:$Path")
                if ($State.File) { throw 'Synthetic conflicting file.' }
            }.GetNewClosure()
            $phase={
                param($Code)
                $State.Phase=$Code
            }.GetNewClosure()
            Resolve-SRShortcutLabKnownFolder $Name $Profile $read $check $provision $phase
        }
    }
    BeforeEach {
        $state=@{Calls=[Collections.Generic.List[string]]::new();Checks=0;RejectGuard=0;File=$false;Missing=$false;Phase='';
            Observed="$script:profileRoot\Desktop"; Verified="$script:profileRoot\Desktop"}
    }
    It 'provisions only the exact resolved per-user default <Name> after checking locality' -TestCases @(
        @{Name='LocalApplicationData';Suffix='AppData\Local';Tag='profile-local'},
        @{Name='Programs';Suffix='AppData\Roaming\Microsoft\Windows\Start Menu\Programs';Tag='fixture-programs'},
        @{Name='Startup';Suffix='AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup';Tag='fixture-startup-folder'},
        @{Name='DesktopDirectory';Suffix='Desktop';Tag='fixture-desktop'}
    ) {
        param($Name,$Suffix,$Tag)
        $state.Observed=$state.Verified="$script:profileRoot\$Suffix"
        Invoke-OwnedFolderFixture $Name $state | Should -BeExactly $state.Observed
        ($state.Calls -join '|') | Should -BeExactly ("read:$Name/DoNotVerify|guard:$($state.Observed)/False|provision:$($state.Observed)|guard:$($state.Observed)/True|read:$Name/None")
        $state.Phase | Should -BeExactly "$Tag-verify"
    }
    It 'rejects absent or redirected paths before provisioning: <Kind>' -TestCases @(
        @{Kind='empty';Path='';Phase='lookup'},
        @{Kind='different user';Path='C:\Users\Other\Desktop';Phase='boundary'},
        @{Kind='same profile redirected';Path='C:\Users\srMsiLab1234abcd\Other';Phase='boundary'},
        @{Kind='escape';Path='C:\Users\srMsiLab1234abcd\..\Other\Desktop';Phase='boundary'},
        @{Kind='UNC';Path='\\host\share\Desktop';Phase='boundary'},
        @{Kind='alternate drive';Path='D:\Users\srMsiLab1234abcd\Desktop';Phase='boundary'},
        @{Kind='ADS alias';Path='C:\Users\srMsiLab1234abcd\Desktop:other';Phase='boundary'}
    ) {
        param($Kind,$Path,$Phase)
        $state.Observed=$Path
        { Invoke-OwnedFolderFixture DesktopDirectory $state } | Should -Throw
        ($state.Calls -join '|') | Should -BeExactly 'read:DesktopDirectory/DoNotVerify'
        $state.Phase | Should -BeExactly "fixture-desktop-$Phase"
    }
    It 'rejects a reparse-point ancestor before creating anything' {
        $state.RejectGuard=1
        { Invoke-OwnedFolderFixture DesktopDirectory $state } | Should -Throw
        $state.Phase | Should -BeExactly 'fixture-desktop-boundary'
        @($state.Calls | Where-Object { $_ -like 'provision:*' }).Count | Should -Be 0
    }
    It 'rejects a conflicting file using the guarded provisioner' {
        $state.File=$true
        { Invoke-OwnedFolderFixture DesktopDirectory $state } | Should -Throw
        $state.Phase | Should -BeExactly 'fixture-desktop-provision'
        @($state.Calls | Where-Object { $_ -like 'read:*/None' }).Count | Should -Be 0
    }
    It 'rejects a reparse point discovered during post-create revalidation' {
        $state.RejectGuard=2
        { Invoke-OwnedFolderFixture DesktopDirectory $state } | Should -Throw
        $state.Phase | Should -BeExactly 'fixture-desktop-verify'
        @($state.Calls | Where-Object { $_ -like 'read:*/None' }).Count | Should -Be 0
    }
    It 'rejects a missing post-provision directory before accepting any shell answer' {
        $state.Missing=$true
        { Invoke-OwnedFolderFixture DesktopDirectory $state } | Should -Throw '*synthetic absent directory*'
        $state.Phase | Should -BeExactly 'fixture-desktop-verify'
        @($state.Calls | Where-Object { $_ -like 'read:*/None' }).Count | Should -Be 0
    }
    It 'rejects changed or missing native resolved path after provisioning' -TestCases @(
        @{Value=''},@{Value='C:\Users\Other\Desktop'}
    ) {
        param($Value)
        $state.Verified=$Value
        { Invoke-OwnedFolderFixture DesktopDirectory $state } | Should -Throw
        $state.Phase | Should -BeExactly 'fixture-desktop-verify'
    }
    It 'rejects unsafe profile path syntax before any operation' -TestCases @(
        @{Profile='C:\Users\..\srMsiLab1234abcd'},@{Profile='\\server\share\srMsiLab1234abcd'},
        @{Profile='C:\Users\srMsiLab1234abcd.'},@{Profile='C:\Users\bad:ads\srMsiLab1234abcd'}
    ) {
        param($Profile)
        { Invoke-OwnedFolderFixture DesktopDirectory $state $Profile } | Should -Throw '*invalid disposable profile path*'
        $state.Calls.Count | Should -Be 0
    }
    It 'rejects unlisted known-folder names without any operation' {
        { Invoke-OwnedFolderFixture CommonDesktopDirectory $state } | Should -Throw '*unknown disposable known folder*'
        $state.Calls.Count | Should -Be 0
    }
    It 'bounds profile and fixture failure codes to their exact progress prefixes' {
        foreach($tag in 'profile-local','fixture-programs','fixture-startup-folder','fixture-desktop'){
            foreach($phase in 'lookup','boundary','provision','verify'){
                $code="$tag-$phase"
                $prefix=if($tag -ceq 'profile-local'){''}else{"standard desktop`n"}
                $wrong=if($tag -ceq 'profile-local'){"standard desktop`n"}else{''}
                $r=ConvertFrom-SRShortcutLabStages ($prefix+"FAIL $code`n")
                $r.Success | Should -BeFalse
                $r.Failure | Should -BeExactly $code
                { ConvertFrom-SRShortcutLabStages ($wrong+"FAIL $code`n") } | Should -Throw '*invalid worker receipt*'
            }
        }
        foreach($code in 'fixture-folders','fixture-programs-anything','profile-local-verify extra'){
            { ConvertFrom-SRShortcutLabStages "standard desktop`nFAIL $code`n" } | Should -Throw '*invalid worker receipt*'
        }
    }
    It 'wires the actual worker through nonmutating known-folder lookups and scoped directory checks' {
        $source=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Invoke-MsiShortcutLab.ps1')
        $source | Should -Not -Match 'GetFolderPath\s*\([^)]*''Create'''
        foreach($name in 'LocalApplicationData','Programs','Startup','DesktopDirectory'){
            $source | Should -Match ("WorkerKnownFolder '$name'")
        }
        $source | Should -Match 'Resolve-SRShortcutLabKnownFolder \$Name \$profile'
        $source | Should -Match 'Invoke-SRShortcutLabKnownFolderRead \$Folder \$Option'
        $source | Should -Match '\$script:step=\$Code'
        $source | Should -Match 'RequireLocalPath \$Path'
        $source | Should -Match 'if\(\$MustExist\)\s*\{\s*Require\s+\(\[IO.Directory\]::Exists\(\$Path\)\)'
        $source | Should -Match 'ExistsStrict \$Path'
        $source | Should -Match 'GetAttributes\(\$Path\).*-band.*FileAttributes\]::Directory'
    }
}

Describe 'Bounded worker receipt schema' {
    BeforeEach {
        $lines=@('standard desktop','installed metadata','client cancel 123','cancel preserved',
            'client confirm 456','confirm permitted','retained cleanup','complete')
    }
    It 'validates the exact ordered success schema and reconstructs only bounded receipts' {
        $receipt=ConvertFrom-SRShortcutLabStages (($lines -join "`r`n")+"`r`n")
        $receipt.Success | Should -BeTrue
        $receipt.CancelPid | Should -Be 123
        $receipt.ConfirmPid | Should -Be 456
        $receipt.Completed | Should -Be 8
    }
    It 'reports only <Code> at its pre-install guard, after one verified stage' -TestCases @(
        @{Code='fixture-digest';Guard='(Digest $msi)'},
        @{Code='fixture-database';Guard='$installer.OpenDatabase($msi,0)'},
        @{Code='fixture-product-code';Guard='$code=Property'},
        @{Code='fixture-product-name';Guard="(Property 'ProductName')"},
        @{Code='fixture-product-state';Guard='[MsiShortcutLabNative]::ProductState($code)'},
        @{Code='fixture-data-paths';Guard='$data=Join-Path $local'},
        @{Code='fixture-locality';Guard='RequireLocalPath $path'},
        @{Code='fixture-existing-path';Guard='!(ExistsStrict $path)'},
        @{Code='fixture-startup';Guard='foreach($path in $startLinks)'},
        @{Code='fixture-registry';Guard="!(UserRegExists 'Software\SessionRecovery')"}
    ) {
        param($Code,$Guard)
        # Exercise the parser actually used by the supervisor, not a copy of its map.
        $receipt=ConvertFrom-SRShortcutLabStages ("standard desktop`nFAIL $Code`n")
        $receipt.Success | Should -BeFalse
        $receipt.Completed | Should -Be 1
        $receipt.Failure | Should -BeExactly $Code
        { ConvertFrom-SRShortcutLabStages "FAIL $Code`n" } | Should -Throw '*invalid worker receipt*'
        { ConvertFrom-SRShortcutLabStages "standard desktop`ninstalled metadata`nFAIL $Code`n" } | Should -Throw '*invalid worker receipt*'
        # Both the worker and parser must agree about what was being attempted.
        $source=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Invoke-MsiShortcutLab.ps1')
        $start=$source.IndexOf("Stage 'standard desktop'",[StringComparison]::Ordinal)
        $start | Should -BeGreaterThan -1
        $index=$source.IndexOf($Guard,$start,[StringComparison]::Ordinal)
        $index | Should -BeGreaterThan $start
        $markers=[regex]::Matches($source.Substring($start,$index-$start),'\$step=''([a-z-]+)''')
        $markers.Count | Should -BeGreaterThan 0
        $markers[$markers.Count-1].Groups[1].Value | Should -BeExactly $Code
    }
    It 'rejects obsolete, unknown, raw and nonterminal fixture failures' {
        foreach($code in 'fixture-initialization','fixture-unknown','FIXTURE-DIGEST','fixture-digest C:\private','fixture-digest ::error::text') {
            { ConvertFrom-SRShortcutLabStages "standard desktop`nFAIL $code`n" } | Should -Throw '*invalid worker receipt*'
        }
        { ConvertFrom-SRShortcutLabStages "standard desktop`nFAIL fixture-digest`ncomplete`n" } | Should -Throw '*invalid worker receipt*'
    }
    It 'rejects a failure code at the wrong phase' {
        { ConvertFrom-SRShortcutLabStages "standard desktop`nFAIL worker-scope`n" } | Should -Throw '*invalid worker receipt*'
    }
    It 'rejects reordered, duplicate, extra, malformed or incomplete stage sequences' -TestCases @(
        @{Case='duplicate'},@{Case='reorder'},@{Case='injected raw text'},@{Case='huge pid'},@{Case='same pid'},@{Case='incomplete'},@{Case='oversize'}
    ) {
        param($Case)
        switch($Case) {
            'duplicate' {$lines=@($lines[0])+$lines}
            'reorder' {$lines[0]='installed metadata'}
            'injected raw text' {$lines[0]+=' ::error:: arbitrary worker content'}
            'huge pid' {$lines[2]='client cancel 999999999999'}
            'same pid' {$lines[4]='client confirm 123'}
            'incomplete' {$lines=$lines[0..5]}
            'oversize' {$lines[0]='x'*513}
        }
        { ConvertFrom-SRShortcutLabStages (($lines -join "`n")+"`n") } | Should -Throw '*invalid worker receipt*'
    }
    It 'rejects ambiguous readiness or non-PID text' {
        { ConvertFrom-SRShortcutLabReady "ready 123`nready 456`n" } | Should -Throw '*invalid worker readiness*'
        { ConvertFrom-SRShortcutLabReady 'ready 999999999999' } | Should -Throw '*invalid worker readiness*'
        { ConvertFrom-SRShortcutLabReady "ready 123`n" } | Should -Throw '*invalid worker readiness*'
        (ConvertFrom-SRShortcutLabReady 'ready 123') | Should -Be 123
    }
}

Describe 'Windows task identity' {
    It 'detects task names without depending on their case' {
        Test-SRShortcutLabTaskName 'sessionrecovery-snapshot' | Should -BeTrue
        Test-SRShortcutLabTaskName 'SESSIONRECOVERY-RESTOREPROMPT' | Should -BeTrue
        Test-SRShortcutLabTaskName 'SessionRecovery-Future' | Should -BeFalse
    }
}

Describe 'Native and supervisor wiring' {
    It 'revalidates the whole owned dialog and exact client immediately before its only button send' {
        $source=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'MsiShortcutLabNative.cs')
        $click=$source.Substring($source.IndexOf('public static void Click('))
        $click | Should -Match 'verifyClient\(\);'
        $click | Should -Match 'MsiShortcutLabConfirmation\.Revalidate\(Dialogs\(process,pid\),pid,expected\);'
        $click.LastIndexOf('MsiShortcutLabConfirmation.Revalidate') | Should -BeLessThan $click.IndexOf('Require(SendButton')
        ([regex]::Matches($click,'Require\(SendButton')).Count | Should -Be 1
    }
    It 'uses bounded native reads, strict receipt parser and the task check before issuing the confirm permit' {
        $source=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Invoke-MsiShortcutLab.ps1')
        $source | Should -Match 'ConvertFrom-SRShortcutLabStages \(\[MsiShortcutLabEvidence\]::Read\(\$results,''stages\.txt'',\$false\)\)'
        $source | Should -Not -Match 'Get-Content[^\r\n]*\$stagePath'
        $source | Should -Match 'Unexpected scheduled task before confirmed uninstall'
        $source.IndexOf('Unexpected scheduled task before confirmed uninstall') | Should -BeLessThan $source.IndexOf('[IO.File]::Move($permitTemp')
    }
}
