BeforeAll {
    $probe = Join-Path $PSScriptRoot 'Get-InstallerSmokeRemovalLog.ps1'
    $app = 'C:\Synthetic [fixture]\SessionRecovery\app'
    $prefix = 'MSI (s) (48:04) [16:18:08:193]: Note: 1: 2327 2: '
}
Describe 'Direct uninstall log evidence' {
    BeforeEach { $log = Join-Path $TestDrive ([guid]::NewGuid().ToString('N') + '.log') }
    It 'recognizes a native UTF-16LE installer record for exactly the application directory' {
        [IO.File]::WriteAllLines($log, @(($prefix + '32 3: ' + $app.ToUpperInvariant() + '\ ')), [Text.Encoding]::Unicode)
        (& $probe $log $app) | Should -BeExactly 'msiTargetRemove2327=32'
    }
    It 'does not attribute a sibling, child, parent, other MSI message, or arbitrary log text to the target' {
        [IO.File]::WriteAllLines($log, @(
            ($prefix + '32 3: ' + $app + '-backup\ '),
            ($prefix + '32 3: ' + $app + '\child\ '),
            ($prefix + '32 3: C:\Synthetic [fixture]\SessionRecovery\ '),
            ($prefix.Replace('2327', '2329') + '32 3: ' + $app),
            ('private ' + $prefix + '32 3: ' + $app),
            ('DEBUG: Error 2911:  Could not remove the folder ' + $app + '\.')
        ))
        (& $probe $log $app) | Should -BeExactly 'msiTargetRemove2327=not-recorded'
    }
    It 'keeps distinct codes, deduplicates repeats, and never returns source log text' {
        [IO.File]::WriteAllLines($log, @(145,32,5,32,8888 | ForEach-Object { $prefix + $_ + ' 3: ' + $app }))
        (& $probe $log $app) | Should -BeExactly 'msiTargetRemove2327=5,32,145,other'
    }
    It 'reports unreadable and oversized evidence without returning a reassuring no-record result' {
        (& $probe $log $app) | Should -BeExactly 'msiTargetRemove2327=unavailable'
        $file = [IO.File]::Create($log)
        try { $file.SetLength(8MB + 1) } finally { $file.Dispose() }
        (& $probe $log $app) | Should -BeExactly 'msiTargetRemove2327=oversize'
    }
}
