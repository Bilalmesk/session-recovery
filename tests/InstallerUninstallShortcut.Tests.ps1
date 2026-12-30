BeforeAll {
    . (Join-Path $PSScriptRoot 'InstallerUninstallShortcut.ps1')
}

Describe 'MSI uninstall shortcut metadata' {
    It 'accepts the intended uninstall row' {
        { Assert-SRUninstallShortcutTable '[SystemFolder]msiexec.exe' '/x [ProductCode]' 'SystemFolder' } | Should -Not -Throw
    }

    It 'rejects an uninstall row with the <Field> changed' -TestCases @(
        @{ Field='target'; Target='[INSTALLFOLDER]SessionRecovery.exe'; Arguments='/x [ProductCode]'; WorkingDirectory='SystemFolder' },
        @{ Field='arguments'; Target='[SystemFolder]msiexec.exe'; Arguments='/i [ProductCode]'; WorkingDirectory='SystemFolder' },
        @{ Field='working directory'; Target='[SystemFolder]msiexec.exe'; Arguments='/x [ProductCode]'; WorkingDirectory='INSTALLFOLDER' }
    ) {
        param($Target,$Arguments,$WorkingDirectory)
        { Assert-SRUninstallShortcutTable $Target $Arguments $WorkingDirectory } | Should -Throw '*MSI uninstall shortcut row*'
    }
}

Describe 'Installed uninstall shortcut metadata' {
    BeforeAll {
        $productCode = '{D98D080F-B45E-483A-957D-49A1FF9B568C}'
        $systemDirectories = @('C:\Windows\System32','C:\Windows\SysWOW64')
    }

    It 'accepts matching system-folder target and working directory for <Architecture>' -TestCases @(
        @{ Architecture='native'; Directory='C:\Windows\System32' },
        @{ Architecture='x86'; Directory='C:\Windows\SysWOW64' }
    ) {
        param($Directory)
        { Assert-SRInstalledUninstallShortcut ($Directory+'\msiexec.exe') "/x $productCode" ($Directory+'\') $productCode $systemDirectories } | Should -Not -Throw
    }

    It 'rejects <Case> in an installed link' -TestCases @(
        @{ Case='an app-folder working directory'; Target='C:\Windows\System32\msiexec.exe'; Arguments='/x {D98D080F-B45E-483A-957D-49A1FF9B568C}'; WorkingDirectory='C:\Users\Fixture\AppData\Local\SessionRecovery\app' },
        @{ Case='a custom app-folder working directory'; Target='C:\Windows\System32\msiexec.exe'; Arguments='/x {D98D080F-B45E-483A-957D-49A1FF9B568C}'; WorkingDirectory='D:\Test Install' },
        @{ Case='different system target and working folders'; Target='C:\Windows\System32\msiexec.exe'; Arguments='/x {D98D080F-B45E-483A-957D-49A1FF9B568C}'; WorkingDirectory='C:\Windows\SysWOW64' },
        @{ Case='a different target'; Target='C:\Windows\System32\cmd.exe'; Arguments='/x {D98D080F-B45E-483A-957D-49A1FF9B568C}'; WorkingDirectory='C:\Windows\System32' },
        @{ Case='a different product'; Target='C:\Windows\System32\msiexec.exe'; Arguments='/x {AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA}'; WorkingDirectory='C:\Windows\System32' }
    ) {
        param($Target,$Arguments,$WorkingDirectory)
        { Assert-SRInstalledUninstallShortcut $Target $Arguments $WorkingDirectory $productCode $systemDirectories } | Should -Throw '*Installed uninstall shortcut*'
    }
}

Describe 'Uninstall shortcut Programs location' {
    It 'probes only the drive root of an ordinary drive-letter path' {
        $seen = @{ Roots=@() }
        $probe = { param($root) $seen.Roots += $root; [IO.DriveType]::Fixed }
        { Assert-SRShortcutProgramsLocal 'C:\Users\Fixture\AppData\Roaming\Microsoft\Windows\Start Menu\Programs' $probe } | Should -Not -Throw
        $seen.Roots.Count | Should -Be 1
        $seen.Roots[0] | Should -Be 'C:\'
    }

    It 'refuses <Case> before probing a drive' -TestCases @(
        @{ Case='UNC'; Path='\\server\share\Programs' },
        @{ Case='extended UNC'; Path='\\?\UNC\server\share\Programs' },
        @{ Case='device prefix'; Path='\\.\C:\Programs' },
        @{ Case='extended drive'; Path='\\?\C:\Programs' },
        @{ Case='drive-relative path'; Path='C:Programs' },
        @{ Case='root-relative path'; Path='\Programs' },
        @{ Case='forward-slash path'; Path='C:/Programs' },
        @{ Case='parent traversal'; Path='C:\Users\..\Programs' },
        @{ Case='ambiguous trailing space'; Path='C:\Programs ' },
        @{ Case='alternate stream'; Path='C:\Programs:other' },
        @{ Case='drive root only'; Path='C:\' }
    ) {
        param($Path)
        $seen = @{ Count=0 }
        $probe = { param($root) $seen.Count++; [IO.DriveType]::Fixed }
        { Assert-SRShortcutProgramsLocal $Path $probe } | Should -Throw '*Programs folder is not an ordinary drive path*'
        $seen.Count | Should -Be 0
    }

    It 'refuses a <Type> drive before inspecting shortcut path' -TestCases @(
        @{ Type=[IO.DriveType]::Network },
        @{ Type=[IO.DriveType]::Removable },
        @{ Type=[IO.DriveType]::Unknown },
        @{ Type=[IO.DriveType]::NoRootDirectory }
    ) {
        param($Type)
        $seen = @{ Roots=@() }
        $probe = { param($root) $seen.Roots += $root; $Type }
        { Assert-SRShortcutProgramsLocal 'Z:\Redirected\Programs' $probe } | Should -Throw '*Programs folder is not on a fixed local drive*'
        $seen.Roots.Count | Should -Be 1
        $seen.Roots[0] | Should -Be 'Z:\'
    }
}
