#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

$env:SR_CONFIDENCE_HOME = Join-Path ([System.IO.Path]::GetTempPath()) ('sr-confidence-' + [guid]::NewGuid().ToString('N'))

BeforeAll {
    $env:SESSIONRECOVERY_HOME = $env:SR_CONFIDENCE_HOME
    New-Item -ItemType Directory -Path $env:SR_CONFIDENCE_HOME -Force | Out-Null
    Import-Module (Join-Path $PSScriptRoot '..\src\SessionRecovery.psm1') -Force -ErrorAction Stop
}

AfterAll {
    Remove-Module SessionRecovery -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $env:SR_CONFIDENCE_HOME -Recurse -Force -ErrorAction SilentlyContinue
}

Describe 'Snapshot shape' {
    It 'accepts a minimal valid snapshot' {
        $snapshot = [pscustomobject]@{
            schemaVersion = 1
            capturedAt = (Get-Date).ToString('o')
            apps = @()
            explorer = @()
            browsers = @()
            stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }
            stateHash = 'abc'
        }
        $shape = Test-SRSnapshotShape -Snapshot $snapshot
        $shape.Status | Should -Be 'verified'
        @($shape.Issues).Count | Should -Be 0
    }

    It 'warns on a missing schema, state hash and stats mismatch' {
        $snapshot = [pscustomobject]@{
            capturedAt = (Get-Date).ToString('o')
            apps = @([pscustomobject]@{ exe = 'C:\Apps\a.exe' })
            explorer = @()
            browsers = @()
            stats = [pscustomobject]@{ apps = 9; folders = 0; browsers = 0; tabs = 0 }
        }
        $shape = Test-SRSnapshotShape -Snapshot $snapshot
        $shape.Status | Should -Be 'warning'
        @($shape.Issues.Code) | Should -Contain 'MissingSchemaVersion'
        @($shape.Issues.Code) | Should -Contain 'MissingStateHash'
        @($shape.Issues.Code) | Should -Contain 'StatsMismatch'
    }

    It 'is corrupt without a parseable capturedAt' {
        $shape = Test-SRSnapshotShape -Snapshot ([pscustomobject]@{ apps = @(); explorer = @(); browsers = @(); capturedAt = 'not-a-date' })
        $shape.Status | Should -Be 'corrupt'
        @($shape.Issues.Code) | Should -Contain 'InvalidCapturedAt'
    }
}

Describe 'Snapshot verification' {
    It 'verifies a readable plain snapshot and returns a SHA-256' {
        $path = Join-Path $env:SR_CONFIDENCE_HOME 'session-20261129-120000-000.json'
        [pscustomobject]@{ schemaVersion = 1; capturedAt = (Get-Date).ToString('o'); apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'x' } |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $path -Encoding UTF8
        $verify = Get-SRSnapshotVerification -Path $path
        $verify.Status | Should -Be 'verified'
        $verify.Sha256 | Should -Match '^[0-9a-f]{64}$'
    }

    It 'verifies a gzip snapshot' {
        $path = Join-Path $env:SR_CONFIDENCE_HOME 'session-20261129-120001-000.json.gz'
        $json = [pscustomobject]@{ schemaVersion = 1; capturedAt = (Get-Date).ToString('o'); apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'x' } | ConvertTo-Json -Depth 6
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
        $stream = New-Object System.IO.MemoryStream
        $gzip = New-Object System.IO.Compression.GZipStream($stream, [System.IO.Compression.CompressionMode]::Compress, $true)
        $gzip.Write($bytes, 0, $bytes.Length); $gzip.Dispose()
        [System.IO.File]::WriteAllBytes($path, $stream.ToArray()); $stream.Dispose()
        (Get-SRSnapshotVerification -Path $path).Status | Should -Be 'verified'
    }

    It 'marks malformed JSON and missing files as corrupt' {
        $bad = Join-Path $env:SR_CONFIDENCE_HOME 'session-20261129-120002-000.json'
        Set-Content -LiteralPath $bad -Value '{ not json' -Encoding UTF8
        (Get-SRSnapshotVerification -Path $bad).Status | Should -Be 'corrupt'
        (Get-SRSnapshotVerification -Path (Join-Path $env:SR_CONFIDENCE_HOME 'session-missing.json')).Status | Should -Be 'corrupt'
    }
}

Describe 'Recovery readiness' {
    It 'scores no snapshot files as critical zero' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 0 -ScheduleMode 'Background tray' -LatestSnapshotAt $null
        $r.Score | Should -Be 0
        $r.Grade | Should -Be 'Critical'
        @($r.Findings.Code) | Should -Contain 'NoSnapshots'
    }

    It 'scores a fresh snapshot with a running background as excellent' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddMinutes(-1) -IntervalMinutes 3 -ScheduleMode 'Background tray' -LatestVerificationStatus 'verified'
        $r.Score | Should -Be 100
        $r.Grade | Should -Be 'Excellent'
    }

    It 'caps a corrupt newest snapshot at 40 even with older readable snapshots' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -NewestSnapshotUnreadable $true -LatestSnapshotAt (Get-Date).AddMinutes(-1) -IntervalMinutes 3 -ScheduleMode 'Background tray' -LatestVerificationStatus 'corrupt'
        $r.Score | Should -Be 40
        @($r.Findings.Code) | Should -Contain 'CorruptLatest'
    }

    It 'does not double-penalize a paused setup' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddHours(-2) -IntervalMinutes 3 -ScheduleMode 'Not running' -Paused $true -LatestVerificationStatus 'verified'
        @($r.Findings.Code) | Should -Contain 'Paused'
        @($r.Findings.Code) | Should -Not -Contain 'BackgroundStopped'
        @($r.Findings.Code) | Should -Not -Contain 'StaleSnapshot'
    }

    It 'uses background-stopped instead of staleness when no driver runs' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddHours(-2) -IntervalMinutes 3 -ScheduleMode 'Not running' -LatestVerificationStatus 'verified'
        @($r.Findings.Code) | Should -Contain 'BackgroundStopped'
        @($r.Findings.Code) | Should -Not -Contain 'StaleSnapshot'
    }

    It 'adds stale, very stale and beyond-age findings for old data' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddDays(-4) -IntervalMinutes 3 -MaxRestoreAgeHours 72 -ScheduleMode 'Scheduled tasks' -LatestVerificationStatus 'verified'
        @($r.Findings.Code) | Should -Contain 'StaleSnapshot'
        @($r.Findings.Code) | Should -Contain 'VeryStaleSnapshot'
        @($r.Findings.Code) | Should -Contain 'BeyondRestoreAge'
    }

    It 'keeps crash findings informational' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddMinutes(-1) -IntervalMinutes 3 -ScheduleMode 'Background tray' -LatestVerificationStatus 'verified'
        $r.Score | Should -Be 100
    }

    It 'uses the same algorithm through the context wrapper' {
        $ctx = Get-SRRecoveryReadinessContext -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddMinutes(-1) -ScheduleMode 'Background tray' -LatestVerificationStatus 'verified' -Paused ([pscustomobject]@{ Paused = $false; PausedAt = $null; ResumeAt = $null })
        $ctx.Readiness.Score | Should -Be 100
        $ctx.Readiness.Grade | Should -Be 'Excellent'
    }
}

Describe 'Crash insight' {
    It 'finds the newest snapshot before the crash and reports an upper bound' {
        $dir = Join-Path $env:SR_CONFIDENCE_HOME ('crash-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $before = Join-Path $dir 'session-20261129-100000-000.json'
        $after = Join-Path $dir 'session-20261129-120000-000.json'
        $json = { param($at) [pscustomobject]@{ schemaVersion = 1; capturedAt = $at; apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = $at } | ConvertTo-Json -Depth 6 }
        & $json '2026-11-29T10:00:00' | Set-Content -LiteralPath $before -Encoding UTF8
        & $json '2026-11-29T12:00:00' | Set-Content -LiteralPath $after -Encoding UTF8
        (Get-Item $before).LastWriteTime = [datetime]'2026-11-29T10:00:00'
        (Get-Item $after).LastWriteTime = [datetime]'2026-11-29T12:00:00'
        $crash = [pscustomobject]@{ Kind = 'crash'; At = [datetime]'2026-11-29T11:00:00'; Reason = 'Power loss'; ReasonKey = 'ShutdownPowerLoss'; ReasonArg = '' }
        $insight = Get-SRCrashInsight -Crash $crash -Files @(Get-ChildItem -LiteralPath $dir -Filter 'session-*.json') -Now ([datetime]'2026-11-29T13:00:00')
        $insight.Available | Should -BeTrue
        $insight.RecoverySnapshot | Should -Be 'session-20261129-100000-000.json'
        $insight.LossMinutes | Should -Be 60
        $insight.LossIsUpperBound | Should -BeTrue
        $insight.IsRecent | Should -BeTrue
    }

    It 'reports no recovery point when every snapshot is after the crash' {
        $dir = Join-Path $env:SR_CONFIDENCE_HOME ('crash2-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $path = Join-Path $dir 'session-20261129-130000-000.json'
        [pscustomobject]@{ schemaVersion = 1; capturedAt = '2026-11-29T13:00:00'; apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'x' } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $path -Encoding UTF8
        (Get-Item $path).LastWriteTime = [datetime]'2026-11-29T13:00:00'
        $crash = [pscustomobject]@{ Kind = 'crash'; At = [datetime]'2026-11-29T11:00:00'; Reason = 'Power loss'; ReasonKey = 'ShutdownPowerLoss'; ReasonArg = '' }
        $insight = Get-SRCrashInsight -Crash $crash -Files @(Get-ChildItem -LiteralPath $dir -Filter 'session-*.json') -Now ([datetime]'2026-11-29T13:00:00')
        $insight.Available | Should -BeFalse
        $insight.Reason | Should -Be 'NoSnapshotBeforeCrash'
    }
}

Describe 'Snapshot store verification and inventory' {
    BeforeEach {
        Set-SRTestSnapshotDirectory -Path (Join-Path $env:SR_CONFIDENCE_HOME ('store-' + [guid]::NewGuid().ToString('N')))
        Reset-SRVerificationCache
    }

    It 'counts verified, warning and corrupt files' {
        $dir = Get-SRSnapshotDirectory
        $good = Join-Path $dir 'session-20261129-120003-000.json'
        [pscustomobject]@{ schemaVersion = 1; capturedAt = (Get-Date).ToString('o'); apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'x' } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $good -Encoding UTF8
        Set-Content -LiteralPath (Join-Path $dir 'session-20261129-120004-000.json') -Value '{ broken' -Encoding UTF8
        $store = Get-SRSnapshotStoreVerification
        $store.Total | Should -Be 2
        $store.Verified | Should -Be 1
        $store.Corrupt | Should -Be 1
    }

    It 'reports the newest corrupt file instead of skipping it' {
        $dir = Get-SRSnapshotDirectory
        $old = Join-Path $dir 'session-20261129-110000-000.json'
        [pscustomobject]@{ schemaVersion = 1; capturedAt = (Get-Date).AddHours(-1).ToString('o'); apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'old' } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $old -Encoding UTF8
        (Get-Item -LiteralPath $old).LastWriteTime = (Get-Date).AddHours(-1)
        $new = Join-Path $dir 'session-20261129-120005-000.json'
        Set-Content -LiteralPath $new -Value '{ broken' -Encoding UTF8
        (Get-Item -LiteralPath $new).LastWriteTime = (Get-Date)
        $inventory = Get-SRSnapshotInventory
        $inventory.FileCount | Should -Be 2
        $inventory.NewerUnreadable | Should -BeTrue
        $inventory.SkippedFile | Should -Be $new
        $inventory.NewestReadable.Path | Should -Be $old
    }
}
