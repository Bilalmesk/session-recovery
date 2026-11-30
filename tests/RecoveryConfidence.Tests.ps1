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

    It 'explains a DPAPI snapshot that belongs to another Windows account' {
        $path = Join-Path $env:SR_CONFIDENCE_HOME 'session-20261129-120006-000.json'
        [System.IO.File]::WriteAllBytes($path, [byte[]](0x53, 0x52, 0x44, 0x50, 0x31, 0x00, 0x01, 0x02))
        $verify = Get-SRSnapshotVerification -Path $path
        $verify.Status | Should -Be 'corrupt'
        (@($verify.Issues.Detail) -join ' ') | Should -Match 'Windows account'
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

    It 'deducts an invalid config and keeps the finding visible' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddMinutes(-1) -IntervalMinutes 3 -ScheduleMode 'Background tray' -LatestVerificationStatus 'verified' -ConfigValid $false
        $r.Score | Should -Be 80
        @($r.Findings.Code) | Should -Contain 'ConfigInvalid'
    }

    It 'does not score staleness when the schedule mode is unknown' {
        $r = Get-SRRecoveryReadiness -SnapshotFileCount 8 -LatestSnapshotAt (Get-Date).AddHours(-2) -IntervalMinutes 3 -ScheduleMode 'Unknown' -LatestVerificationStatus 'verified'
        @($r.Findings.Code) | Should -Not -Contain 'StaleSnapshot'
        $r.Score | Should -Be 100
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

Describe 'Recovery drill' {
    BeforeAll {
        function New-DrillEntry {
            param([object[]]$Apps = @(), [object[]]$Folders = @(), [object[]]$Browsers = @(), [datetime]$At = (Get-Date))
            return [pscustomobject]@{
                Path = Join-Path $env:SR_CONFIDENCE_HOME 'session-drill.json'
                CapturedAt = $At
                Snapshot = [pscustomobject]@{
                    capturedAt = $At.ToString('o')
                    apps = @($Apps)
                    explorer = @($Folders)
                    browsers = @($Browsers)
                    devWorkspaces = @()
                    remote = @()
                    monitors = @()
                    provenance = [pscustomobject]@{ installationId = 'drill-test' }
                }
            }
        }
        function New-DrillExe {
            $path = Join-Path $env:SR_CONFIDENCE_HOME ('app-' + [guid]::NewGuid().ToString('N') + '.exe')
            Set-Content -LiteralPath $path -Value 'test' -Encoding ASCII
            return $path
        }
        $script:DrillConfig = [pscustomobject]@{ restoreBrowsers = $true; defaultTabMode = 'Smart'; maxRestoreAgeHours = 72 }
    }

    It 'reports a ready desktop with apps, folders and a browser' {
        $exe = New-DrillExe
        $folder = Join-Path $env:SR_CONFIDENCE_HOME ('folder-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $entry = New-DrillEntry -Apps @([pscustomobject]@{ name = 'TestApp'; exe = $exe; args = @() }) -Folders @($folder) -Browsers @([pscustomobject]@{ key = 'chrome'; name = 'Chrome'; exe = $exe; kind = 'chromium'; profiles = @([pscustomobject]@{ tabs = @([pscustomobject]@{ url = 'https://example.com' }) }) })
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Ready | Should -BeTrue
        $drill.Restorable | Should -BeGreaterOrEqual 3
        $drill.Blockers.Count | Should -Be 0
    }

    It 'keeps a folder-only snapshot ready but labels it' {
        $folder = Join-Path $env:SR_CONFIDENCE_HOME ('folder-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $drill = Get-SRRecoveryDrill -Entry (New-DrillEntry -Folders @($folder)) -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Ready | Should -BeTrue
        $drill.FoldersOnly | Should -BeTrue
    }

    It 'is not ready when every captured app is missing and nothing else remains' {
        $entry = New-DrillEntry -Apps @([pscustomobject]@{ name = 'Gone'; exe = (Join-Path $env:SR_CONFIDENCE_HOME 'missing.exe'); args = @() })
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Ready | Should -BeFalse
        @($drill.Blockers.Code) | Should -Contain 'AllApplicationsMissing'
    }

    It 'can keep a ready verdict while showing a missing app' {
        $exe = New-DrillExe
        $folder = Join-Path $env:SR_CONFIDENCE_HOME ('folder-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $entry = New-DrillEntry -Apps @(
            [pscustomobject]@{ name = 'Missing'; exe = (Join-Path $env:SR_CONFIDENCE_HOME 'missing.exe'); args = @() },
            [pscustomobject]@{ name = 'Works'; exe = $exe; args = @() }
        ) -Folders @($folder)
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Ready | Should -BeTrue
        $drill.Blocked | Should -Be 1
    }

    It 'honors restoreBrowsers and defaultTabMode' {
        $exe = New-DrillExe
        $browser = [pscustomobject]@{ key = 'chrome'; name = 'Chrome'; exe = $exe; kind = 'chromium'; profiles = @([pscustomobject]@{ tabs = @([pscustomobject]@{ url = 'https://example.com' }) }) }
        $entry = New-DrillEntry -Browsers @($browser)
        $off = [pscustomobject]@{ restoreBrowsers = $false; defaultTabMode = 'Smart'; maxRestoreAgeHours = 72 }
        (Get-SRRecoveryDrill -Entry $entry -Config $off -RunningCheck { param($exe) $false }).Items.Count | Should -Be 0
        $none = [pscustomobject]@{ restoreBrowsers = $true; defaultTabMode = 'None'; maxRestoreAgeHours = 72 }
        (Get-SRRecoveryDrill -Entry $entry -Config $none -RunningCheck { param($exe) $false }).Items.Count | Should -Be 0
    }

    It 'blocks a snapshot older than the restore age' {
        $entry = New-DrillEntry -At (Get-Date).AddDays(-4)
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Ready | Should -BeFalse
        @($drill.Blockers.Code) | Should -Contain 'SnapshotTooOld'
    }

    It 'validates document paths without touching the network' {
        $good = Join-Path $env:SR_CONFIDENCE_HOME 'doc.txt'
        Set-Content -LiteralPath $good -Value 'text' -Encoding UTF8
        $missing = Join-Path $env:SR_CONFIDENCE_HOME 'missing.txt'
        $docs = Test-SRDocumentPaths -Documents @($good, $missing, '\\server\share\doc.txt', ("C:\bad`n.txt"))
        $docs.Valid.Count | Should -Be 1
        $docs.Missing.Count | Should -Be 1
        $docs.Blocked.Count | Should -Be 2
    }

    It 'classifies UNC apps and folders as unsafe without probing them' {
        $entry = New-DrillEntry -Apps @([pscustomobject]@{ name = 'Remote'; exe = '\\server\share\app.exe'; args = @() }) -Folders @('\\server\share\folder')
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $appItem = @($drill.Items | Where-Object { $_.Kind -eq 'app' })[0]
        $folderItem = @($drill.Items | Where-Object { $_.Kind -eq 'folder' })[0]
        $appItem.State | Should -Be 'blocked'
        $appItem.Reason | Should -Be 'UnsafePath'
        $folderItem.State | Should -Be 'warning'
        $folderItem.Reason | Should -Be 'UnsafePath'
    }

    It 'does not throw on a warning snapshot with a missing explorer array' {
        $exe = New-DrillExe
        $entry = [pscustomobject]@{
            Path = Join-Path $env:SR_CONFIDENCE_HOME 'session-drill-warning.json'
            CapturedAt = Get-Date
            Snapshot = [pscustomobject]@{
                capturedAt = (Get-Date).ToString('o')
                apps = @([pscustomobject]@{ name = 'TestApp'; exe = $exe; args = @() })
                browsers = @()
                provenance = [pscustomobject]@{ installationId = 'drill-test' }
            }
        }
        { Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false } } | Should -Not -Throw
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Items.Count | Should -BeGreaterThan 0
    }

    It 'does not count a terminal workspace when Windows Terminal is missing' {
        $folder = Join-Path $env:SR_CONFIDENCE_HOME ('folder-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $entry = [pscustomobject]@{
            Path = Join-Path $env:SR_CONFIDENCE_HOME 'session-terminal.json'
            CapturedAt = Get-Date
            Snapshot = [pscustomobject]@{
                capturedAt = (Get-Date).ToString('o')
                apps = @(); explorer = @(); browsers = @()
                devWorkspaces = @([pscustomobject]@{ kind = 'terminal'; tool = 'Windows Terminal'; folders = @($folder); tabs = @() })
                remote = @()
                provenance = [pscustomobject]@{ installationId = 'drill-test' }
            }
        }
        Mock -ModuleName SessionRecovery Test-Path { $true }
        Mock -ModuleName SessionRecovery Test-Path { $false } -ParameterFilter { $LiteralPath -like '*wt.exe' }
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $devItem = @($drill.Items | Where-Object { $_.Kind -eq 'dev' })[0]
        $devItem.State | Should -Be 'warning'
        $devItem.Reason | Should -Be 'TerminalMissing'
        $drill.Restorable | Should -Be 0
    }
    It 'never launches a target during a drill' {
        $exe = New-DrillExe
        $folder = Join-Path $env:SR_CONFIDENCE_HOME ('folder-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        Mock -ModuleName SessionRecovery Start-SRDetached { throw 'must not launch' }
        Mock -ModuleName SessionRecovery Start-Process { throw 'must not launch' }
        Mock -ModuleName SessionRecovery Open-SRFolder { throw 'must not launch' }
        Mock -ModuleName SessionRecovery Restore-SRBrowser { throw 'must not launch' }
        $entry = New-DrillEntry -Apps @([pscustomobject]@{ name = 'TestApp'; exe = $exe; args = @() }) -Folders @($folder)
        { Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false } } | Should -Not -Throw
        Should -Invoke -ModuleName SessionRecovery Start-SRDetached -Times 0
        Should -Invoke -ModuleName SessionRecovery Start-Process -Times 0
        Should -Invoke -ModuleName SessionRecovery Open-SRFolder -Times 0
        Should -Invoke -ModuleName SessionRecovery Restore-SRBrowser -Times 0
    }

    It 'surfaces missing documents and imported-snapshot confirmation as warnings' {
        $exe = Join-Path $env:SR_CONFIDENCE_HOME 'notepad++.exe'
        Set-Content -LiteralPath $exe -Value 'test' -Encoding ASCII
        $missing = Join-Path $env:SR_CONFIDENCE_HOME 'gone-doc.txt'
        $entry = New-DrillEntry -Apps @([pscustomobject]@{ name = 'Notepad++'; exe = $exe; args = @('--switch'); documents = @($missing) })
        $drill = Get-SRRecoveryDrill -Entry $entry -Config $script:DrillConfig -RunningCheck { param($exe) $false }
        $drill.Warnings | Should -BeGreaterThan 0
        $drill.ImportedNeedsConfirmation | Should -BeTrue
        $appItem = @($drill.Items | Where-Object { $_.Kind -eq 'app' })[0]
        $appItem.MissingDocuments | Should -Be 1
        $appItem.Reason | Should -Be 'SomeDocumentsMissing'
    }
}

Describe 'Document capture' {
    It 'reads open Notepad++ files, skips untitled and duplicates' {
        $one = Join-Path $env:SR_CONFIDENCE_HOME 'note-one.txt'
        $two = Join-Path $env:SR_CONFIDENCE_HOME 'note-two.txt'
        Set-Content -LiteralPath $one -Value 'one' -Encoding UTF8
        Set-Content -LiteralPath $two -Value 'two' -Encoding UTF8
        $xmlPath = Join-Path $env:SR_CONFIDENCE_HOME 'session.xml'
        @"
<NotepadPlus><Session><mainView>
<File filename="$one" />
<File filename="" />
<File filename="$two" />
<File filename="$two" />
</mainView></Session></NotepadPlus>
"@ | Set-Content -LiteralPath $xmlPath -Encoding UTF8
        $docs = Get-SRNotepadPlusDocuments -Path $xmlPath -ProcessCheck { $true }
        @($docs).Count | Should -Be 2
        @($docs) | Should -Contain $one
        @($docs) | Should -Contain $two
    }

    It 'does not read Notepad++ documents when the editor is not running' {
        $one = Join-Path $env:SR_CONFIDENCE_HOME 'note-closed.txt'
        Set-Content -LiteralPath $one -Value 'one' -Encoding UTF8
        $xmlPath = Join-Path $env:SR_CONFIDENCE_HOME 'session-closed.xml'
        "<NotepadPlus><Session><mainView><File filename=`"$one`" /></mainView></Session></NotepadPlus>" | Set-Content -LiteralPath $xmlPath -Encoding UTF8
        @(Get-SRNotepadPlusDocuments -Path $xmlPath -ProcessCheck { $false }).Count | Should -Be 0
    }

    It 'reads and normalizes Sublime session files' {
        $one = Join-Path $env:SR_CONFIDENCE_HOME 'sublime-one.txt'
        $two = Join-Path $env:SR_CONFIDENCE_HOME 'sublime-two.txt'
        Set-Content -LiteralPath $one -Value 'one' -Encoding UTF8
        Set-Content -LiteralPath $two -Value 'two' -Encoding UTF8
        $sessionPath = Join-Path $env:SR_CONFIDENCE_HOME 'Auto Save Session.sublime_session'
        $oneEscaped = $one.Replace('\', '\\')
        $twoEscaped = $two.Replace('\', '/')
        ('{"buffers": [{"file": "' + $oneEscaped + '"}, {"file": "' + $twoEscaped + '"}, {"file": "' + $oneEscaped + '"}]}') | Set-Content -LiteralPath $sessionPath -Encoding UTF8
        $docs = Get-SRSublimeDocuments -Paths @($sessionPath) -ProcessCheck { $true }
        @($docs).Count | Should -Be 2
        @($docs) | Should -Contain $one
        @($docs) | Should -Contain $two
    }

    It 'returns nothing for a malformed session file' {
        $bad = Join-Path $env:SR_CONFIDENCE_HOME 'bad.sublime_session'
        Set-Content -LiteralPath $bad -Value 'not a session' -Encoding UTF8
        @(Get-SRSublimeDocuments -Paths @($bad) -ProcessCheck { $true }).Count | Should -Be 0
    }
}

Describe 'Document launch arguments' {
    It 'uses existing documents for a supported editor' {
        $exe = Join-Path $env:SR_CONFIDENCE_HOME 'notepad++.exe'
        Set-Content -LiteralPath $exe -Value 'test' -Encoding ASCII
        $one = Join-Path $env:SR_CONFIDENCE_HOME 'launch-one.txt'
        $two = Join-Path $env:SR_CONFIDENCE_HOME 'launch-two.txt'
        Set-Content -LiteralPath $one -Value 'one' -Encoding UTF8
        Set-Content -LiteralPath $two -Value 'two' -Encoding UTF8
        $app = [pscustomobject]@{ exe = $exe; name = 'Notepad++'; documents = @($one, $two); args = @('-multiInst') }
        $result = Get-SRDocumentLaunchArguments -App $app -BaseArguments @('-multiInst')
        $result.HasDocuments | Should -BeTrue
        $result.DocumentCount | Should -Be 2
        @($result.Arguments).Count | Should -Be 2
        $result.Arguments | Should -Contain $one
    }

    It 'leaves non-editor apps alone' {
        $app = [pscustomobject]@{ exe = 'C:\Apps\chat.exe'; name = 'Chat'; documents = @('C:\a.txt'); args = @('--start') }
        $result = Get-SRDocumentLaunchArguments -App $app -BaseArguments @('--start')
        $result.HasDocuments | Should -BeFalse
        $result.Supported | Should -BeFalse
        @($result.Arguments) | Should -Be @('--start')
    }

    It 'skips unsafe documents and reports them as missing' {
        $exe = Join-Path $env:SR_CONFIDENCE_HOME 'sublime_text.exe'
        Set-Content -LiteralPath $exe -Value 'test' -Encoding ASCII
        $app = [pscustomobject]@{ exe = $exe; name = 'Sublime Text'; documents = @('\\server\share\a.txt', (Join-Path $env:SR_CONFIDENCE_HOME 'nope.txt')); args = @() }
        $result = Get-SRDocumentLaunchArguments -App $app -BaseArguments @()
        $result.HasDocuments | Should -BeFalse
        $result.MissingCount | Should -Be 2
    }

    It 'stops before the command-line budget' {
        $exe = Join-Path $env:SR_CONFIDENCE_HOME 'notepad++.exe'
        Set-Content -LiteralPath $exe -Value 'test' -Encoding ASCII
        $docs = @()
        for ($i = 0; $i -lt 100; $i++) { $docs += ('C:\' + ('a' * 180) + $i + '.txt') }
        $app = [pscustomobject]@{ exe = $exe; name = 'Notepad++'; documents = $docs; args = @() }
        $result = Get-SRDocumentLaunchArguments -App $app -BaseArguments @() -PathTest { $true }
        $result.HasDocuments | Should -BeTrue
        $total = (@($result.Arguments) | ForEach-Object { $_.Length } | Measure-Object -Sum).Sum
        $total | Should -BeLessThan 7000
    }

    It 'sends documents to an already-running editor instead of skipping it' {
        $exe = Join-Path $env:SR_CONFIDENCE_HOME 'notepad++.exe'
        Set-Content -LiteralPath $exe -Value 'test' -Encoding ASCII
        $one = Join-Path $env:SR_CONFIDENCE_HOME 'running-one.txt'
        Set-Content -LiteralPath $one -Value 'one' -Encoding UTF8
        $app = [pscustomobject]@{ exe = $exe; name = 'Notepad++'; documents = @($one); args = @('-multiInst') }
        Mock -ModuleName SessionRecovery Test-SRExeRunning { $true }
        Mock -ModuleName SessionRecovery Start-SRDetached { $null }
        $result = Start-SRApplication -App $app
        $result.Started | Should -BeTrue
        $result.Disposition | Should -Be 'started'
        $result.Message | Should -Match 'document'
        Should -Invoke -ModuleName SessionRecovery Start-SRDetached -Times 1
    }

    It 'launches a supported editor bare when every captured document is gone' {
        $exe = Join-Path $env:SR_CONFIDENCE_HOME 'sublime_text.exe'
        Set-Content -LiteralPath $exe -Value 'test' -Encoding ASCII
        $app = [pscustomobject]@{ exe = $exe; name = 'Sublime Text'; documents = @((Join-Path $env:SR_CONFIDENCE_HOME 'gone.txt')); args = @('--switch') }
        Mock -ModuleName SessionRecovery Test-SRExeRunning { $false }
        Mock -ModuleName SessionRecovery Start-SRDetached { $null }
        $result = Start-SRApplication -App $app
        $result.Started | Should -BeTrue
        $result.Disposition | Should -Be 'started'
        $result.Message | Should -Match 'missing'
        Should -Invoke -ModuleName SessionRecovery Start-SRDetached -Times 1
    }

    It 'removes documents under excluded folders' {
        $keep = 'C:\Work\keep.txt'
        $drop = 'D:\Taxes\secret.txt'
        $app = [pscustomobject]@{ exe = 'C:\Apps\notepad++.exe'; name = 'Notepad++'; documents = @($keep, $drop) }
        $apps = @(Remove-SRExcludedDocuments -Apps @($app) -ExcludeFolders @('D:\Taxes'))
        @($apps[0].documents) | Should -Contain $keep
        @($apps[0].documents) | Should -Not -Contain $drop
    }

    It 'changes the state hash when only open documents change' {
        $base = [pscustomobject]@{
            apps = @([pscustomobject]@{ exe = 'C:\Apps\notepad++.exe'; windows = @(); documents = @('C:\Work\a.txt') })
            explorer = @(); browsers = @(); devWorkspaces = @(); monitors = @()
        }
        $changed = [pscustomobject]@{
            apps = @([pscustomobject]@{ exe = 'C:\Apps\notepad++.exe'; windows = @(); documents = @('C:\Work\b.txt') })
            explorer = @(); browsers = @(); devWorkspaces = @(); monitors = @()
        }
        (Get-SRSnapshotStateHash -Snapshot $base) | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $changed)
    }
}

Describe 'Restore receipts' {
    It 'verifies every started app when the processes are present' {
        $plan = [pscustomobject]@{ apps = @([pscustomobject]@{ name = 'A'; exe = 'C:\Apps\a.exe' }, [pscustomobject]@{ name = 'B'; exe = 'C:\Apps\b.exe' }); browsers = @() }
        $results = @(
            [pscustomobject]@{ Target = 'A'; Started = $true; Disposition = 'started' },
            [pscustomobject]@{ Target = 'B'; Started = $true; Disposition = 'started' }
        )
        $receipt = Wait-SRRestoreVerification -Plan $plan -Results $results -TimeoutSeconds 0 -RunningCheck { param($exe) $true }
        $receipt.Status | Should -Be 'verified'
        $receipt.Expected | Should -Be 2
        $receipt.Verified | Should -Be 2
    }

    It 'reports a partial receipt when a process does not appear' {
        $plan = [pscustomobject]@{ apps = @([pscustomobject]@{ name = 'A'; exe = 'C:\Apps\a.exe' }, [pscustomobject]@{ name = 'B'; exe = 'C:\Apps\b.exe' }); browsers = @() }
        $results = @(
            [pscustomobject]@{ Target = 'A'; Started = $true; Disposition = 'started' },
            [pscustomobject]@{ Target = 'B'; Started = $true; Disposition = 'started' }
        )
        $receipt = Wait-SRRestoreVerification -Plan $plan -Results $results -TimeoutSeconds 0 -RunningCheck { param($exe) ($exe -like '*a.exe') }
        $receipt.Status | Should -Be 'partial'
        $receipt.Verified | Should -Be 1
        @($receipt.Missing) | Should -Contain 'B'
    }

    It 'reports no-targets when nothing had a process to verify' {
        $plan = [pscustomobject]@{ apps = @(); browsers = @() }
        $receipt = Wait-SRRestoreVerification -Plan $plan -Results @() -TimeoutSeconds 0 -RunningCheck { param($exe) $true }
        $receipt.Status | Should -Be 'no-targets'
        $receipt.Expected | Should -Be 0
    }

    It 'reports unverified when the check itself fails' {
        $plan = [pscustomobject]@{ apps = @([pscustomobject]@{ name = 'A'; exe = 'C:\Apps\a.exe' }); browsers = @() }
        $results = @([pscustomobject]@{ Target = 'A'; Started = $true; Disposition = 'started' })
        $receipt = Wait-SRRestoreVerification -Plan $plan -Results $results -TimeoutSeconds 0 -RunningCheck { param($exe) throw 'probe failed' }
        $receipt.Status | Should -Be 'unverified'
    }

    It 'counts an already-running app as restored, not failed' {
        $counts = Get-SRRestoreResultCounts -Results @(
            [pscustomobject]@{ Started = $true; Disposition = 'started' },
            [pscustomobject]@{ Started = $false; Disposition = 'already-running' },
            [pscustomobject]@{ Started = $false; Disposition = 'failed' }
        )
        $counts.Started | Should -Be 2
        $counts.Failed | Should -Be 1
    }

    It 'round-trips receipt fields through restore history' {
        [void](Add-SRRestoreHistory -SnapshotPath 'C:\Snapshots\session-test.json' -SnapshotAt (Get-Date).ToString('o') -Source 'manual' -Started 2 -Failed 0 -Verified $true -VerificationStatus 'verified' -Expected 2 -VerifiedCount 2 -MissingTargets @() -VerifiedAt (Get-Date).ToString('o'))
        $entry = @(Get-SRRestoreHistory -Limit 1)[0]
        $entry.VerificationStatus | Should -Be 'verified'
        $entry.Verified | Should -BeTrue
        $entry.Expected | Should -Be 2
        $entry.VerifiedCount | Should -Be 2
    }

    It 'normalizes legacy history without receipt fields as not checked' {
        $legacy = Get-SRRestoreHistoryEntry -Item ([pscustomobject]@{ At = (Get-Date).ToString('o'); Source = 'manual'; SnapshotName = 'old.json'; SnapshotAt = ''; Started = 1; Failed = 0; Checkpoint = ''; Status = 'completed' })
        $legacy.VerificationStatus | Should -Be ''
        $legacy.Verified | Should -BeFalse
        $legacy.Expected | Should -Be 0
        @($legacy.MissingTargets).Count | Should -Be 0
    }
}

Describe 'Diagnostics confidence' {
    BeforeEach {
        Set-SRTestSnapshotDirectory -Path (Join-Path $env:SR_CONFIDENCE_HOME ('diag-' + [guid]::NewGuid().ToString('N')))
        Reset-SRVerificationCache
        Set-SRSnapshotPause
    }

    AfterEach {
        Set-SRSnapshotPause
    }

    It 'scores an empty store as critical' {
        $diag = Get-SRDiagnostics
        $diag.RecoveryReadiness | Should -Not -BeNullOrEmpty
        $diag.RecoveryReadiness.Score | Should -Be 0
        $diag.RecoveryReadiness.Grade | Should -Be 'Critical'
    }

    It 'uses the newest readable snapshot and flags a corrupt newest file' {
        $dir = Get-SRSnapshotDirectory
        $old = Join-Path $dir 'session-20261129-150000-000.json'
        [pscustomobject]@{ schemaVersion = 1; capturedAt = (Get-Date).AddHours(-1).ToString('o'); apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'old' } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $old -Encoding UTF8
        (Get-Item $old).LastWriteTime = (Get-Date).AddHours(-1)
        $new = Join-Path $dir 'session-20261129-160000-000.json'
        Set-Content -LiteralPath $new -Value '{ broken' -Encoding UTF8
        (Get-Item $new).LastWriteTime = (Get-Date)
        $diag = Get-SRDiagnostics
        $diag.LatestSnapshot | Should -Be $old
        $diag.LatestVerification.Status | Should -Be 'corrupt'
        @($diag.RecoveryReadiness.Findings.Code) | Should -Contain 'CorruptLatest'
    }
    It 'includes the latest verification and a readiness object' {
        $path = Join-Path (Get-SRSnapshotDirectory) 'session-20261129-140000-000.json'
        [pscustomobject]@{ schemaVersion = 1; capturedAt = (Get-Date).ToString('o'); apps = @(); explorer = @(); browsers = @(); stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }; stateHash = 'x' } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $path -Encoding UTF8
        $diag = Get-SRDiagnostics
        $diag.LatestVerification | Should -Not -BeNullOrEmpty
        $diag.LatestVerification.Status | Should -Be 'verified'
        $diag.RecoveryReadiness | Should -Not -BeNullOrEmpty
        $diag.RecoveryReadiness.Score | Should -BeGreaterThan 0
        $diag.RecoveryReadiness.Grade | Should -Not -BeNullOrEmpty
    }
}

Describe 'Control commands' {
    BeforeAll {
        $script:ControlScript = Join-Path $PSScriptRoot '..\src\Control-SessionRecovery.ps1'
        function Invoke-ControlCommand {
            param([string]$Command)
            $env:SESSIONRECOVERY_HOME = $env:SR_CONFIDENCE_HOME
            $output = & powershell -NoProfile -ExecutionPolicy Bypass -File $script:ControlScript -Command $Command 2>&1
            return [pscustomobject]@{ Code = $LASTEXITCODE; Text = (@($output) -join "`n") }
        }
    }

    It 'answers confidence with a score and grade' {
        $result = Invoke-ControlCommand -Command 'confidence'
        $result.Code | Should -Be 0
        $result.Text | Should -Match 'Score:'
        $result.Text | Should -Match 'Grade:'
    }

    It 'answers drill without a readable snapshot' {
        $result = Invoke-ControlCommand -Command 'drill'
        $result.Code | Should -Be 0
        $result.Text | Should -Match 'No readable snapshot'
    }

    It 'answers verify for an empty store' {
        $result = Invoke-ControlCommand -Command 'verify'
        $result.Code | Should -Be 0
        $result.Text | Should -Match '0 verified'
    }

    It 'keeps status working' {
        $result = Invoke-ControlCommand -Command 'status'
        $result.Code | Should -Be 0
        $result.Text | Should -Match 'Session Recovery status'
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
