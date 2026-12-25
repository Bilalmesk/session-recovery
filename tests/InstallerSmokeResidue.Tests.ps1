BeforeAll {
    $probe = Join-Path $PSScriptRoot 'Get-InstallerSmokeResidue.ps1'
}

Describe 'Installer smoke uninstall residue diagnostic' {
    BeforeEach {
        $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $app = Join-Path $root 'app'
        [void][IO.Directory]::CreateDirectory($app)
        $expected = @('SessionRecovery.exe', 'README.md')
    }

    It 'distinguishes an empty program folder without removing it' {
        (& $probe $app $expected) | Should -Be 'status=complete knownNames=0 otherEntries=0'
        [IO.Directory]::Exists($app) | Should -BeTrue
    }
    It 'counts only immediate entries and never discloses names or opens files' {
        [IO.File]::WriteAllText((Join-Path $app 'SessionRecovery.exe'), 'test')
        $child = [IO.Directory]::CreateDirectory((Join-Path $app 'private-folder'))
        [IO.File]::WriteAllText((Join-Path $child.FullName 'README.md'), 'nested')
        $unknown = Join-Path $app 'private-file'
        $handle = [IO.File]::Open($unknown, 'CreateNew', 'ReadWrite', 'None')
        try {
            (& $probe $app $expected) | Should -Be 'status=complete knownNames=1 otherEntries=2'
        } finally { $handle.Dispose() }
    }
    It 'marks a bounded scan partial rather than claiming all entries counted' {
        foreach ($i in 1..65) { [IO.File]::WriteAllText((Join-Path $app $i.ToString()), '') }
        (& $probe $app $expected) | Should -Be 'status=partial knownNames=0 otherEntries=64'
    }
    It 'marks an absent path and a non-directory without disclosing their names' {
        (& $probe (Join-Path $root 'missing') $expected) | Should -Be 'status=absent'
        $file = Join-Path $root 'private-filename'
        [IO.File]::WriteAllText($file, 'untouched')
        (& $probe $file $expected) | Should -Be 'status=not-directory'
        [IO.File]::ReadAllText($file) | Should -Be 'untouched'
    }
    It 'does not traverse a linked parent' {
        $target = [IO.Directory]::CreateDirectory((Join-Path $root 'target'))
        $inside = [IO.Directory]::CreateDirectory((Join-Path $target.FullName 'inside'))
        [IO.File]::WriteAllText((Join-Path $inside.FullName 'README.md'), 'untouched')
        $link = Join-Path $root 'link'
        if ($env:OS -eq 'Windows_NT') { $linkType = 'Junction' } else { $linkType = 'SymbolicLink' }
        [void](New-Item -ItemType $linkType -Path $link -Target $target.FullName)
        (& $probe (Join-Path $link 'inside') $expected) | Should -Be 'status=linked-path'
    }
}
