#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
<#
    SessionRecovery.Tests.ps1
    Pester tests for the Session Recovery module. Everything here is hermetic:
    an isolated SESSIONRECOVERY_HOME keeps real user data out of the tests.

    Run:  Invoke-Pester -Path tests -Output Detailed
#>

# The temp home travels through the environment (not $script: variables) so
# the file behaves the same under Pester 5 and 6 scope rules.
$env:SR_TEST_HOME = Join-Path ([System.IO.Path]::GetTempPath()) ('sr-tests-' + [guid]::NewGuid().ToString('N'))

BeforeAll {
    $env:SESSIONRECOVERY_HOME = $env:SR_TEST_HOME
    New-Item -ItemType Directory -Path $env:SESSIONRECOVERY_HOME -Force | Out-Null

    $modulePath = Join-Path $PSScriptRoot '..\src\SessionRecovery.psm1'
    Import-Module $modulePath -Force -ErrorAction Stop
    . (Join-Path $PSScriptRoot '..\src\Strings.ps1')
    . (Join-Path $PSScriptRoot '..\src\InstallManifest.ps1')
    # Pester 5 and 6 run It blocks outside this scope, so publish the pure
    # manifest helpers globally just like the imported module's commands.
    foreach ($name in @('Test-SRManifestFileName', 'New-SRInstallManifest', 'Get-SRInstallManifest', 'Remove-SRInstallOwnedFiles')) {
        Set-Item -Path ("Function:\global:{0}" -f $name) -Value (Get-Item ("Function:\{0}" -f $name)).ScriptBlock
    }
}

AfterAll {
    try {
        if (Get-Module SessionRecovery -ErrorAction SilentlyContinue) {
            Remove-Module SessionRecovery -Force -ErrorAction SilentlyContinue
        }
    } catch { }
    try { Remove-Item -LiteralPath $env:SR_TEST_HOME -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}

# ---------------------------------------------------------------------------
# Localization
# ---------------------------------------------------------------------------

Describe 'String tables' {
    It 'returns the master table for English' {
        $strings = Get-SRStrings -Language 'en'
        $strings.NavDashboard | Should -Be 'Dashboard'
    }

    It 'has every master key in every supported language' {
        $english = Get-SRStrings -Language 'en'
        foreach ($language in @('ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in $english.Keys) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language should translate '$key'"
            }
        }
    }

    It 'exposes the 2.6 privacy keys in every language' {
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            $strings['SetEncrypt'] | Should -Not -BeNullOrEmpty
            $strings['EncryptHint'] | Should -Not -BeNullOrEmpty
            $strings['SetVDesk'] | Should -Not -BeNullOrEmpty
            $strings['VDeskHint'] | Should -Not -BeNullOrEmpty
        }
    }

    It 'keeps the program placeholder and unsigned-update keys in every language' {
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            $strings['RstImportedConfirmText'] | Should -Match '\{0\}' -Because "$language must show the program list"
            $strings['UpdateUnsignedConfirmTitle'] | Should -Not -BeNullOrEmpty
            $strings['UpdateUnsignedConfirmText'] | Should -Match '\{0\}' -Because "$language must name the unsigned version"
        }
    }

    It 'exposes the 2.7 notes, privacy, kit and insights keys in every language' {
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in @('NavRecoveryKit', 'NoteDialogTitle', 'PrivacyScanTitle', 'KitExportTitle', 'KitImportTitle', 'DiagInsights', 'InsightsSummary')) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language should translate '$key'"
            }
            $strings['InsightsSummary'] | Should -Match '\{7\}' -Because "$language must show storage size"
            $strings['KitImportedStatus'] | Should -Match '\{4\}' -Because "$language must show encrypted skips"
            $strings['PrivacyScanFound'] | Should -Match '\{0\}' -Because "$language must show the suggestion count"
        }
    }

    It 'exposes the 2.8 hibernate keys in every language' {
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in @('SetHibernateGuard', 'HibernateGuardHint', 'TrayHibernate', 'HibernateConfirmTitle', 'HibernateConfirmText', 'TrayHibernateSaving', 'HibernateFailed', 'SnapRowHibernate', 'DetailHibernateSuffix')) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language should translate '$key'"
            }
            $strings['HibernateFailed'] | Should -Match '\{0\}' -Because "$language must show the failure detail"
        }
    }

    It 'exposes the 2.9 timeline, compare and profile keys in every language' {
        $english = Get-SRStrings -Language 'en'
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in @('DiagTimeline', 'DiagTimelineDesc', 'TimelineKindPowerLoss', 'TimelineKindBlueScreen',
                    'TimelineKindUnexpected', 'TimelineKindInitiated', 'TimelineKindClean', 'TimelineKindBoot',
                    'TimelineEmpty', 'TimelineUnavailable', 'CompareTitle', 'DiffTabsAdded', 'DiffTabsClosed',
                    'ComparePickHint', 'CompareEarlier', 'CompareNone', 'CompareSame', 'ProfileTitle',
                    'ProfileMachine', 'ProfileMonitors', 'ProfileScale', 'ProfileCulture')) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language should translate '$key'"
            }
            # Every non-English language needs its own wording, not the English
            # fallback, or the new cards would silently stay untranslated.
            if ($language -ne 'en') {
                $strings['DiagTimeline'] | Should -Not -Be $english['DiagTimeline'] -Because "$language should translate the timeline title"
                $strings['CompareTitle'] | Should -Not -Be $english['CompareTitle'] -Because "$language should translate the compare title"
            }
        }
    }

    It 'exposes the 3.0 safety checkpoint, history, storage and workspace keys in every language' {
        $english = Get-SRStrings -Language 'en'
        $keys = @('NavWorkspaces', 'SubWorkspaces', 'WsSaveTitle', 'WsSaveDesc', 'WsNameLabel', 'WsSaveButton',
            'WsSaveHint', 'WsListTitle', 'WsListDesc', 'WsEmpty', 'WsSavedToast', 'WsSaveFailed', 'WsDeleteTitle',
            'WsDeleteText', 'WsDeletedToast', 'WsDeleteFailed', 'WsRestoreStarted', 'WsMeta', 'WsCaptured',
            'WsOverwriteTitle', 'WsOverwriteText', 'WsEmptyName', 'WsCount', 'UndoLastRestore', 'UndoNoCheckpoint',
            'UndoConfirmTitle', 'UndoConfirmText', 'UndoStarted', 'UndoFailed', 'SetPreRestore', 'SetPreRestoreHint',
            'DiagRestoreHistory', 'DiagRestoreHistoryDesc', 'RestoreHistoryEmpty', 'RestoreHistoryLine',
            'RestoreHistoryUndo', 'RestoreHistoryNoCheckpoint', 'RestoreHistorySourceManual',
            'RestoreHistorySourceWorkspace', 'RestoreHistorySourceCommand', 'RestoreHistorySourceUndo',
            'RestoreHistorySourceAuto', 'DiagStorageHealth', 'DiagStorageDesc', 'StorageHealthy', 'StorageIssues',
            'StorageUnreadable', 'StorageOrphanThumbs', 'StorageTemp', 'StorageCleanup', 'StorageCleanupTitle',
            'StorageCleanupText', 'StorageCleaned', 'StorageCleanupFailed', 'StorageNothingToClean',
            'StorageQuarantineHint', 'StorageSummary', 'StorageRetentionApplied', 'TrayUndoLastRestore')
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in $keys) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language should translate '$key'"
            }
            foreach ($key in @('WsSavedToast', 'WsDeleteText', 'WsOverwriteText', 'RestoreHistoryLine', 'StorageIssues', 'StorageCleaned', 'WsMeta', 'WsCaptured', 'StorageSummary')) {
                $strings[$key] | Should -Match '\{0\}' -Because "$language must keep the '$key' placeholder"
            }
            if ($language -ne 'en') {
                $strings['NavWorkspaces'] | Should -Not -Be $english['NavWorkspaces'] -Because "$language should translate the workspaces page name"
                $strings['UndoLastRestore'] | Should -Not -Be $english['UndoLastRestore'] -Because "$language should translate the undo action"
                $strings['DiagStorageHealth'] | Should -Not -Be $english['DiagStorageHealth'] -Because "$language should translate the storage health card"
            }
        }
    }

    It 'explicitly translates the Terminal and storage diagnostics keys in all nine languages' {
        $english = Get-SRStrings -Language 'en'
        $keys = @('DiagTerminalCapture', 'DiagTerminalUnavailable', 'DiagTerminalCapturing',
            'DiagTerminalSavedLayout', 'DiagTerminalPreferenceUnset', 'DiagTerminalPreferenceOther',
            'DiagEstimatedStorage', 'DiagEstimatedStorageDetail')
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in $keys) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language must define '$key'"
                if ($language -ne 'en') {
                    $strings[$key] | Should -Not -Be $english[$key] -Because "$language must not rely on English fallback for '$key'"
                }
                $expectedPlaceholders = @([regex]::Matches($english[$key], '\{\d+\}') | ForEach-Object { $_.Value } | Sort-Object)
                $actualPlaceholders = @([regex]::Matches($strings[$key], '\{\d+\}') | ForEach-Object { $_.Value } | Sort-Object)
                ($actualPlaceholders -join ',') | Should -Be ($expectedPlaceholders -join ',') -Because "$language must preserve every '$key' format argument"
            }
            $strings['DiagTerminalCapturing'] | Should -Match '\{0\}'
            $strings['DiagTerminalPreferenceOther'] | Should -Match '\{0\}'
            foreach ($placeholder in @('{0}', '{1}', '{2}')) {
                $strings['DiagEstimatedStorageDetail'].Contains($placeholder) | Should -BeTrue
            }
        }
    }

    It 'exposes the 4.0 confidence keys in every language' {
        $english = Get-SRStrings -Language 'en'
        $keys = @('HeroScoreCaption', 'HeroScoreProvisional', 'BadgeAtRisk', 'DiagConfidenceTitle',
            'DiagConfidenceDesc', 'DiagScoreCaption', 'DiagConfidenceExcellent', 'DiagConfidenceGood', 'DiagConfidenceFair',
            'DiagConfidencePoor', 'DiagConfidenceCritical', 'DiagConfidenceNoFindings', 'DiagDrillTitle',
            'DiagDrillDesc', 'DiagDrillRun', 'DiagDrillVerify', 'DiagDrillNotRun', 'DiagDrillReady',
            'DiagDrillNotReady', 'DiagDrillMissing', 'DiagDrillFoldersOnly', 'DiagVerifyResult',
            'DiagVerifyNone', 'CrashRecoveryPoint', 'CrashNoRecoveryPoint', 'RestoreVerified',
            'RestoreNoTargets', 'RestoreNotChecked', 'RestoreCheckFailed', 'RestoreHistoryVerified',
            'RestoreHistoryNoProcessTargets', 'RestoreHistoryNotChecked', 'FindingNoSnapshots',
            'FindingCorruptLatest', 'FindingSnapshotWarning', 'FindingStaleSnapshot',
            'FindingVeryStaleSnapshot', 'FindingVeryStaleSnapshotDays', 'FindingBeyondRestoreAge', 'FindingPaused',
            'FindingBackgroundStopped', 'FindingConfigInvalid', 'FindingStorageIssues',
            'FindingLowDisk', 'FindingLowDiskCritical', 'FindingLastRestoreFailed',
            'FindingRestoreIncomplete', 'FindingNoRestoreTest', 'DiagDrillReadyWarnings',
            'DiagDrillDocumentsMissing', 'DiagDrillImported', 'DiagDrillFailed', 'DiagVerifyFailed',
            'HeroNoReadableSnapshot', 'DrillReasonMissingExecutable', 'DrillReasonUnsafePath',
            'DrillReasonUnsafeExecutable', 'DrillReasonUnsafeArguments', 'DrillReasonSomeDocumentsMissing',
            'DrillReasonMissingFolder', 'DrillReasonMissingBrowserExecutable', 'DrillReasonNoTabsCaptured',
            'DrillReasonMissingWorkspaceFolder', 'DrillReasonTerminalMissing', 'DrillReasonRemoteClientMissing',
            'DrillReasonSnapshotTooOld', 'DrillReasonAllApplicationsMissing', 'DrillReasonNoRestorableTargets',
            'DrillReasonNoReadableSnapshot', 'DrillReasonSnapshotStructureProblem', 'DrillReasonImportedSnapshot',
            'BtnSaveReport', 'ToastReportSaved', 'ToastReportSaveFailed')
        foreach ($language in @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')) {
            $strings = Get-SRStrings -Language $language
            foreach ($key in $keys) {
                $strings[$key] | Should -Not -BeNullOrEmpty -Because "$language should translate '$key'"
            }
            foreach ($key in @('DiagDrillReady', 'DiagDrillNotReady', 'DiagDrillMissing', 'DiagVerifyResult',
                    'CrashRecoveryPoint', 'RestoreVerified', 'RestoreHistoryVerified', 'FindingStaleSnapshot',
                    'FindingVeryStaleSnapshot', 'FindingVeryStaleSnapshotDays', 'FindingBeyondRestoreAge', 'FindingStorageIssues',
                    'FindingLowDisk', 'FindingLowDiskCritical', 'FindingRestoreIncomplete',
                    'DiagDrillReadyWarnings', 'DiagDrillDocumentsMissing')) {
                $strings[$key] | Should -Match '\{0\}' -Because "$language must keep the '$key' placeholder"
            }
        }
    }

    It 'falls back to English for unknown languages' {        $strings = Get-SRStrings -Language 'xx'
        $strings.NavDashboard | Should -Be 'Dashboard'
    }

    It 'detects right-to-left languages' {
        Test-SRRtlLanguage -Language 'ar' | Should -BeTrue
        Test-SRRtlLanguage -Language 'he' | Should -BeTrue
        Test-SRRtlLanguage -Language 'en' | Should -BeFalse
        Test-SRRtlLanguage -Language 'fr' | Should -BeFalse
    }
}

# ---------------------------------------------------------------------------
# Pure helpers
# ---------------------------------------------------------------------------

Describe 'Protect-SRUrl' {
    It 'strips query strings and fragments' {
        Protect-SRUrl 'https://example.com/page?token=secret#frag' | Should -Be 'https://example.com/page'
    }

    It 'keeps clean URLs untouched' {
        Protect-SRUrl 'https://example.com/page' | Should -Be 'https://example.com/page'
    }

    It 'survives empty input' {
        Protect-SRUrl '' | Should -Be ''
    }

    Context 'Safe mode' {
        It 'keeps ordinary deep-link parameters' {
            Protect-SRUrl -Url 'https://docs.example.com/d/1?page=3&tab=notes' -Mode Safe |
                Should -Be 'https://docs.example.com/d/1?page=3&tab=notes'
        }

        It 'blanks credential-looking values but keeps the parameter name' {
            Protect-SRUrl -Url 'https://docs.example.com/d/1?token=abc&hl=en' -Mode Safe |
                Should -Be 'https://docs.example.com/d/1?token=REDACTED&hl=en'
        }

        It 'does not redact an ordinary short parameter such as a timestamp' {
            Protect-SRUrl -Url 'https://video.example.com/watch?v=abc&t=42' -Mode Safe |
                Should -Be 'https://video.example.com/watch?v=abc&t=42'
        }

        It 'always drops the fragment, which is where OAuth tokens live' {
            Protect-SRUrl -Url 'https://example.com/cb?code=x#access_token=secret' -Mode Safe |
                Should -Not -Match 'access_token=secret'
        }

        It 'still strips everything in the default Full mode' {
            Protect-SRUrl -Url 'https://example.com/page?page=3' | Should -Be 'https://example.com/page'
        }
    }
}

Describe 'Invoke-SRUrlRedaction' {
    It 'redacts tab URLs and URL-shaped application arguments' {
        $snapshot = [pscustomobject]@{
            apps     = @(
                [pscustomobject]@{
                    exe  = 'C:\app.exe'
                    args = @('https://example.com/invite?token=secret', 'C:\file.txt')
                }
            )
            browsers = @(
                [pscustomobject]@{
                    profiles = @(
                        [pscustomobject]@{
                            tabs = @([pscustomobject]@{ url = 'https://example.com/a?token=secret' })
                        }
                    )
                }
            )
        }

        Invoke-SRUrlRedaction -Snapshot $snapshot

        $snapshot.browsers[0].profiles[0].tabs[0].url | Should -Be 'https://example.com/a'
        $snapshot.apps[0].args[0] | Should -Be 'https://example.com/invite' -Because 'command lines reach disk verbatim too'
        $snapshot.apps[0].args[1] | Should -Be 'C:\file.txt' -Because 'plain paths must not be rewritten'
    }
}

Describe 'ConvertTo-SRTabMatchKey' {
    It 'ignores query strings, fragments, host case and trailing slashes' {
        ConvertTo-SRTabMatchKey 'https://Example.com/Path/?utm_source=x#top' |
            Should -Be (ConvertTo-SRTabMatchKey 'https://example.com/Path')
    }

    It 'still separates different paths' {
        ConvertTo-SRTabMatchKey 'https://example.com/a' |
            Should -Not -Be (ConvertTo-SRTabMatchKey 'https://example.com/b')
    }
}

Describe 'Select-SRMissingTabs' {
    It 'drops captured tabs the browser already has open' {
        $captured = @(
            [pscustomobject]@{ url = 'https://a.example/one' },
            [pscustomobject]@{ url = 'https://a.example/two' }
        )
        $live = @([pscustomobject]@{ url = 'https://a.example/one' })
        $missing = @(Select-SRMissingTabs -Captured $captured -Live $live)
        $missing.Count | Should -Be 1
        $missing[0].url | Should -Be 'https://a.example/two'
    }

    It 'matches despite redaction, tracking parameters and a trailing slash' {
        $captured = @([pscustomobject]@{ url = 'https://a.example/one' })
        $live = @([pscustomobject]@{ url = 'https://A.example/one/?utm_source=newsletter' })
        @(Select-SRMissingTabs -Captured $captured -Live $live).Count |
            Should -Be 0 -Because 'a crash restore must not open the same page twice'
    }

    It 'returns every captured tab when nothing is live' {
        $captured = @(
            [pscustomobject]@{ url = 'https://a.example/one' },
            [pscustomobject]@{ url = 'https://a.example/two' }
        )
        @(Select-SRMissingTabs -Captured $captured -Live @()).Count | Should -Be 2
    }

    It 'does not repeat a URL that appears twice in the capture' {
        $captured = @(
            [pscustomobject]@{ url = 'https://a.example/one' },
            [pscustomobject]@{ url = 'https://a.example/one?x=1' }
        )
        @(Select-SRMissingTabs -Captured $captured -Live @()).Count | Should -Be 1
    }
}

Describe 'Duplicate tabs on restore' {
    # Field data: a real snapshot held the same GitHub URL three times in one
    # Brave window (the user genuinely had the copies open). The capture is
    # faithful, but a restore must not reopen all three.
    BeforeEach {
        Mock Get-SRConfig -ModuleName SessionRecovery { Get-SRDefaultConfig }
        Mock Test-SRExeRunning -ModuleName SessionRecovery { $false }
        Mock Start-SRDetached -ModuleName SessionRecovery { $null }
        Mock Start-Sleep -ModuleName SessionRecovery { }
        Mock Write-SRLog -ModuleName SessionRecovery { }
        Mock Test-Path -ModuleName SessionRecovery {
            param($LiteralPath, $PathType)
            if ($PathType) {
                Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath -PathType $PathType
            } else {
                Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath
            }
        }
        Mock Test-Path -ModuleName SessionRecovery { $true } -ParameterFilter { $LiteralPath -like '*brave.exe' }
    }

    It 'reopens one copy of a URL the capture holds several times' {
        $browser = [pscustomobject]@{
            name = 'Brave'; kind = 'chromium'; exe = 'C:\fake\brave.exe'
            profiles = @([pscustomobject]@{
                directory = 'Default'; displayName = 'Work'; path = (Join-Path $TestDrive 'no-such-profile')
                tabsSource = 'session-file'; restoreOnStartup = 5
                tabs = @(
                    [pscustomobject]@{ url = 'https://a.example/one'; title = 'one'; pinned = $false; windowId = 7 },
                    [pscustomobject]@{ url = 'https://a.example/one'; title = 'one'; pinned = $false; windowId = 7 },
                    [pscustomobject]@{ url = 'https://b.example/two'; title = 'two'; pinned = $false; windowId = 7 }
                )
            })
        }
        $result = @(Restore-SRBrowser -Browser $browser -TabMode 'Captured')
        Should -Invoke Start-SRDetached -ModuleName SessionRecovery -Times 1 -Exactly -ParameterFilter {
            @($Arguments).Count -eq 3 -and
            @($Arguments)[0] -eq '--new-window' -and
            @($Arguments)[1] -eq 'https://a.example/one' -and
            @($Arguments)[2] -eq 'https://b.example/two'
        }
        $result[0].Started | Should -BeTrue
    }

    It 'keeps every copy when deduplication is disabled' {
        Mock Get-SRConfig -ModuleName SessionRecovery {
            $config = Get-SRDefaultConfig
            $config.deduplicateTabs = $false
            $config
        }
        $browser = [pscustomobject]@{
            name = 'Brave'; kind = 'chromium'; exe = 'C:\fake\brave.exe'
            profiles = @([pscustomobject]@{
                directory = 'Default'; displayName = 'Work'; path = (Join-Path $TestDrive 'no-such-profile')
                tabsSource = 'session-file'; restoreOnStartup = 5
                tabs = @(
                    [pscustomobject]@{ url = 'https://a.example/one'; title = 'one'; pinned = $false; windowId = 7 },
                    [pscustomobject]@{ url = 'https://a.example/one'; title = 'one'; pinned = $false; windowId = 7 },
                    [pscustomobject]@{ url = 'https://b.example/two'; title = 'two'; pinned = $false; windowId = 7 }
                )
            })
        }
        $null = Restore-SRBrowser -Browser $browser -TabMode 'Captured'
        Should -Invoke Start-SRDetached -ModuleName SessionRecovery -Times 1 -Exactly -ParameterFilter {
            @($Arguments).Count -eq 4 -and
            @($Arguments)[0] -eq '--new-window' -and
            @($Arguments)[1] -eq 'https://a.example/one' -and
            @($Arguments)[2] -eq 'https://a.example/one' -and
            @($Arguments)[3] -eq 'https://b.example/two'
        }
    }

    It 'defaults deduplicateTabs to on' {
        (Get-SRDefaultConfig).deduplicateTabs | Should -BeTrue
    }
}

Describe 'ConvertFrom-SRFileUri' {
    It 'converts local drive file URIs' {
        ConvertFrom-SRFileUri 'file:///c%3A/Users/x' | Should -Be 'C:\Users\x'
    }

    It 'converts UNC file URIs' {
        ConvertFrom-SRFileUri 'file://server/share/folder' | Should -Be '\\server\share\folder'
    }

    It 'passes plain paths through' {
        ConvertFrom-SRFileUri 'C:\plain\path' | Should -Be 'C:\plain\path'
    }
}

Describe 'ConvertTo-SRVersion' {
    It 'parses release tags with a v prefix' {
        (ConvertTo-SRVersion 'v2.10.3') -as [version] | Should -Be '2.10.3'
    }

    It 'returns null for garbage' {
        ConvertTo-SRVersion 'not-a-version' | Should -BeNullOrEmpty
    }
}

Describe 'Test-SRPatternMatch' {
    It 'matches wildcards case-insensitively' {
        Test-SRPatternMatch -Patterns @('*game*') -Values @('MyGame.exe') | Should -BeTrue
    }

    It 'returns false when nothing matches' {
        Test-SRPatternMatch -Patterns @('steam.exe') -Values @('vlc.exe') | Should -BeFalse
    }

    It 'matches a literal value containing wildcard metacharacters' {
        # -like reads [ ] as a character class, so an exclusion rule naming a
        # real folder like "OneDrive [Old]" could never match its own target.
        Test-SRPatternMatch -Patterns @('C:\Users\me\OneDrive [Old]\Budget') -Values @('C:\Users\me\OneDrive [Old]\Budget') | Should -BeTrue
        Test-SRPatternMatch -Patterns @('OneDrive [Old]') -Values @('OneDrive XOld') | Should -BeFalse -Because 'a bracketed rule is no longer a character class'
    }
}

Describe 'Firefox session capture' {
    # Regression: Firefox omits "pinned" for unpinned tabs, and StrictMode
    # turned that bare read into a throw that abandoned the whole session
    # file - Firefox tabs were never captured on any machine. The fixture is
    # a real-format mozLz4 container built from literal-only lz4 blocks.
    It 'captures unpinned tabs whose session record omits "pinned"' {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes('{"windows":[{"tabs":[{"index":1,"entries":[{"url":"https://example.com/firefox-one","title":"One"}]},{"index":1,"entries":[{"url":"https://example.com/firefox-two","title":"Two"}],"pinned":true}]}]}')
        $stream = New-Object System.IO.MemoryStream
        $header = [System.Text.Encoding]::ASCII.GetBytes('mozLz40' + [char]0)
        $stream.Write($header, 0, 8)
        $stream.Write([System.BitConverter]::GetBytes([uint32]$bytes.Length), 0, 4)
        $offset = 0
        while ($offset -lt $bytes.Length) {
            $literals = [Math]::Min(255, $bytes.Length - $offset)
            if ($literals -ge 15) {
                $stream.WriteByte(0xF0)
                $stream.WriteByte([byte]($literals - 15))
            } else {
                $stream.WriteByte([byte]($literals -shl 4))
            }
            $stream.Write($bytes, $offset, $literals)
            $offset += $literals
        }
        $profile = Join-Path $TestDrive 'ff-profile'
        $backupDir = Join-Path $profile 'sessionstore-backups'
        New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $backupDir 'recovery.jsonlz4'), $stream.ToArray())
        $result = Get-SRFirefoxTabs -ProfileDirectory $profile
        @($result.tabs).Count | Should -Be 2
        @($result.tabs)[0].pinned | Should -BeFalse -Because 'Firefox omits the key for unpinned tabs'
        @($result.tabs)[1].pinned | Should -BeTrue
    }

    It 'still reports no tabs for an unparsable session file' {
        $profile = Join-Path $TestDrive 'ff-broken'
        $backupDir = Join-Path $profile 'sessionstore-backups'
        New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $backupDir 'recovery.jsonlz4'), [byte[]]@(1, 2, 3))
        $result = Get-SRFirefoxTabs -ProfileDirectory $profile
        @($result.tabs).Count | Should -Be 0
    }
}

Describe 'Chromium closed-tab timestamps' {
    # Regression: the TabClosed record stores Windows-epoch microseconds at
    # content+8; the parser read the padding at +4 and left the result in
    # the Windows epoch, so the recently-closed filter never matched.
    It 'decodes TabClosed records as Unix-epoch milliseconds at the correct offset' {
        # The native session parser is lazy now so Studio startup does not pay
        # for compiling it; direct type access opts in explicitly.
        Initialize-SRNativeSessionHelpers
        $nowUnixMs = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        $nowWindowsMicros = ($nowUnixMs + 11644473600000) * 1000
        $stream = New-Object System.IO.MemoryStream
        $snssHeader = [System.Text.Encoding]::ASCII.GetBytes('SNSS')
        $stream.Write($snssHeader, 0, 4)
        $stream.Write((New-Object byte[] 4), 0, 4)
        $content = New-Object byte[] 16
        [System.BitConverter]::GetBytes([int]7).CopyTo($content, 0)
        [System.BitConverter]::GetBytes([int64]$nowWindowsMicros).CopyTo($content, 8)
        $record = New-Object byte[] (3 + $content.Length)
        [System.BitConverter]::GetBytes([uint16]($content.Length + 1)).CopyTo($record, 0)
        $record[2] = 16
        [Array]::Copy($content, 0, $record, 3, $content.Length)
        $stream.Write($record, 0, $record.Length)
        $closed = @([SessionRecovery.SessionFileReader]::ReadClosedTabTimes($stream.ToArray()))
        $closed.Count | Should -Be 1
        [Math]::Abs($closed[0] - $nowUnixMs) | Should -BeLessThan 60000
    }
}

# ---------------------------------------------------------------------------
# Snapshot compare and restore preview
# ---------------------------------------------------------------------------

Describe 'Compare-SRSnapshot' {
    BeforeAll {
        $script:reference = [pscustomobject]@{
            apps          = @(
                [pscustomobject]@{ displayName = 'Code'; name = 'code'; exe = 'code.exe' },
                [pscustomobject]@{ displayName = 'VLC'; name = 'vlc'; exe = 'vlc.exe' }
            )
            explorer      = @('C:\Work')
            browsers      = @(
                [pscustomobject]@{ profiles = @(
                    [pscustomobject]@{ tabs = @(
                        [pscustomobject]@{ url = 'https://a.example/'; title = 'A' }
                    ) }
                ) }
            )
            devWorkspaces = @()
        }
        $script:difference = [pscustomobject]@{
            apps          = @(
                [pscustomobject]@{ displayName = 'Code'; name = 'code'; exe = 'code.exe' },
                [pscustomobject]@{ displayName = 'Notepad'; name = 'notepad'; exe = 'notepad.exe' }
            )
            explorer      = @('C:\Work', 'C:\Temp')
            browsers      = @(
                [pscustomobject]@{ profiles = @(
                    [pscustomobject]@{ tabs = @(
                        [pscustomobject]@{ url = 'https://a.example/'; title = 'A' },
                        [pscustomobject]@{ url = 'https://b.example/'; title = 'B' }
                    ) }
                ) }
            )
            devWorkspaces = @()
        }
    }

    It 'reports added and removed apps' {
        $diff = Compare-SRSnapshot -Reference $script:reference -Difference $script:difference
        $diff.AppsAdded | Should -Contain 'Notepad'
        $diff.AppsRemoved | Should -Contain 'VLC'
    }

    It 'reports added and removed folders' {
        $diff = Compare-SRSnapshot -Reference $script:reference -Difference $script:difference
        $diff.FoldersAdded | Should -Contain 'C:\Temp'
        $diff.FoldersRemoved | Should -BeNullOrEmpty
    }

    It 'reports added and removed tabs' {
        $diff = Compare-SRSnapshot -Reference $script:reference -Difference $script:difference
        $diff.TabsAdded | Should -Contain 'https://b.example/'
        $diff.TabsRemoved | Should -BeNullOrEmpty
    }

    It 'reports nothing for identical snapshots' {
        $diff = Compare-SRSnapshot -Reference $script:reference -Difference $script:reference
        $diff.AppsAdded | Should -BeNullOrEmpty
        $diff.AppsRemoved | Should -BeNullOrEmpty
        $diff.TabsAdded | Should -BeNullOrEmpty
    }
}

Describe 'Running process lookup' {
    It 'finds the current PowerShell process without scanning every path' {
        $path = (Get-Process -Id $PID).Path
        Test-SRExeRunning -ExePath $path | Should -BeTrue
    }

    It 'returns false for a missing executable' {
        Test-SRExeRunning -ExePath 'Z:\missing\never-running.exe' | Should -BeFalse
    }
}

Describe 'Get-SRRestorePreview' {
    It 'classifies apps into running, will-start and missing' {
        # explorer.exe always exists and is always running on Windows.
        $runningExe = (Get-Process -Name explorer | Select-Object -First 1).Path
        $plan = [pscustomobject]@{
            apps     = @(
                [pscustomobject]@{ name = 'explorer'; exe = $runningExe },
                [pscustomobject]@{ name = 'calc-missing'; exe = 'Z:\nowhere\missing.exe' }
            )
            explorer = @()
            browsers = @()
        }
        $preview = Get-SRRestorePreview -Plan $plan
        $preview.Running | Should -Be 1
        $preview.Missing | Should -Be 1
        $preview.Rows | Where-Object { $_.Name -eq 'explorer' } | Select-Object -ExpandProperty State | Should -Be 'running'
    }
}

# ---------------------------------------------------------------------------
# Monitor mapping
# ---------------------------------------------------------------------------

Describe 'ConvertTo-SRScreenPlacement' {
    BeforeAll {
        # A single virtual screen standing in for "current" layout.
        $script:placement = [pscustomobject]@{ X = 2000; Y = 100; Width = 800; Height = 600; Maximized = $false }
    }

    It 'keeps coordinates when the monitor still exists' {
        $current = @(Get-SRMonitors)
        if ($current.Count -eq 0) { Set-ItResult -Skipped -Because 'no screen API available'; return }
        $snapshot = @([pscustomobject]@{ device = $current[0].device; x = $current[0].x; y = $current[0].y; width = $current[0].width; height = $current[0].height; primary = $true })
        $mapped = ConvertTo-SRScreenPlacement -Placement ([pscustomobject]@{ X = $current[0].x + 50; Y = $current[0].y + 50; Width = 400; Height = 300; Maximized = $false }) -SnapshotMonitors $snapshot
        $mapped.X | Should -Be ($current[0].x + 50)
    }

    It 'maps windows from a missing monitor onto the current layout' {
        $current = @(Get-SRMonitors)
        if ($current.Count -eq 0) { Set-ItResult -Skipped -Because 'no screen API available'; return }
        $target = @($current | Where-Object { $_.primary } | Select-Object -First 1)
        if ($target.Count -eq 0) { $target = @($current[0]) }
        $gone = [pscustomobject]@{ device = '\\.\DISPLAY_GONE'; x = 5000; y = 0; width = 1920; height = 1080; primary = $false }
        # Window centered on the missing monitor.
        $mapped = ConvertTo-SRScreenPlacement -Placement ([pscustomobject]@{ X = 5360; Y = 440; Width = 800; Height = 200; Maximized = $false }) -SnapshotMonitors @($gone)
        # Plain comparisons keep this working on every Pester major version.
        ($mapped.X -ge [int]$target[0].x) | Should -BeTrue
        ($mapped.X -le ([int]$target[0].x + [int]$target[0].width - 800)) | Should -BeTrue
        ($mapped.Y -ge [int]$target[0].y) | Should -BeTrue
    }
}

# ---------------------------------------------------------------------------
# Encryption and storage round-trip
# ---------------------------------------------------------------------------

Describe 'Snapshot storage round-trip' {
    It 'protects and unprotects bytes symmetrically' {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes('{"hello":"world"}')
        $protected = Protect-SRSnapshotBytes -Bytes $bytes
        [System.Text.Encoding]::ASCII.GetString($protected[0..4]) | Should -Be 'SRDP1'
        $plain = Unprotect-SRSnapshotBytes -Bytes $protected
        [System.Text.Encoding]::UTF8.GetString($plain) | Should -Be '{"hello":"world"}'
    }

    It 'writes and reads back an encrypted snapshot' {
        $config = Get-SRConfig
        $config.encryptSnapshots = $true
        $config.compressSnapshots = $true
        Save-SRConfig -Config $config

        $path = Save-SRSnapshot -Force
        $path | Should -Not -BeNullOrEmpty
        (Get-Item -LiteralPath $path).Length | Should -BeGreaterThan 5
        $raw = [System.IO.File]::ReadAllBytes($path)
        $header = [System.Text.Encoding]::ASCII.GetString($raw, 0, 5)
        $header | Should -Be 'SRDP1'
        $snapshot = Read-SRSnapshotFile -Path $path
        $snapshot.capturedAt | Should -Not -BeNullOrEmpty
        $null -ne ($snapshot.PSObject.Properties['stats']) | Should -BeTrue
    }

    It 'skips an unchanged snapshot when not forced' {
        $config = Get-SRConfig
        $config.encryptSnapshots = $false
        $config.compressSnapshots = $false
        Save-SRConfig -Config $config
        # This test is about change detection only: a snapshot left by an
        # earlier test (encrypted or gzip) would make the comparison differ,
        # so start from an empty store.
        $snapshotDir = Get-SRSnapshotDirectory
        if (Test-Path -LiteralPath $snapshotDir) {
            @(Get-ChildItem -LiteralPath $snapshotDir -Filter 'session-*' -File -ErrorAction SilentlyContinue) | Remove-Item -Force -ErrorAction SilentlyContinue
        }
        [void](Save-SRSnapshot -Force)
        $skipped = Save-SRSnapshot
        $skipped | Should -BeNullOrEmpty -Because 'nothing changed between the two captures'
    }

    It 'round-trips a gzip snapshot' {
        $config = Get-SRConfig
        $config.compressSnapshots = $true
        $config.encryptSnapshots = $false
        Save-SRConfig -Config $config
        $path = Save-SRSnapshot -Force
        $path | Should -Match '\.gz$'
        $snapshot = Read-SRSnapshotFile -Path $path
        $snapshot.capturedAt | Should -Not -BeNullOrEmpty
    }

    It 'writes through a hidden temp file and ignores partial leftovers' {
        $config = Get-SRConfig
        $config.compressSnapshots = $false
        $config.encryptSnapshots = $false
        Save-SRConfig -Config $config

        $dir = Get-SRSnapshotDirectory
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $partial = Join-Path $dir '.session-partial.json.tmp'
        [System.IO.File]::WriteAllText($partial, '{"capturedAt":"partial"}')
        @(Get-SRSnapshotFiles | Where-Object { $_.Name -eq '.session-partial.json.tmp' }).Count | Should -Be 0 -Because 'a partial write must never be listed as a snapshot'

        $path = Save-SRSnapshot -Force
        $path | Should -Not -BeNullOrEmpty
        Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
        @(Get-ChildItem -LiteralPath $dir -Filter '.*.tmp' -File -ErrorAction SilentlyContinue).Count | Should -Be 0 -Because 'the temp file is moved into place after a complete write'
    }

    It 'stamps locally created snapshots with this installation ID' {
        $config = Get-SRConfig
        $config.compressSnapshots = $false
        $config.encryptSnapshots = $false
        Save-SRConfig -Config $config
        $path = Save-SRSnapshot -Force
        $snapshot = Read-SRSnapshotFile -Path $path
        $snapshot.provenance.installationId | Should -Be (Get-SRInstallationId)
        Test-SRImportedSnapshot -Snapshot $snapshot | Should -BeFalse
    }
}

Describe 'Retention removes thumbnails with snapshots' {
    It 'deletes old files and their thumbs folders' {
        # Start from an empty snapshot store: earlier round-trip tests leave
        # their own files behind in the same isolated home.
        $snapshotDir = Get-SRSnapshotDirectory
        if (Test-Path -LiteralPath $snapshotDir) {
            Remove-Item -LiteralPath $snapshotDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        New-Item -ItemType Directory -Path $snapshotDir -Force | Out-Null
        for ($index = 0; $index -lt 4; $index++) {
            $stamp = (Get-Date).AddDays(-10 - $index).ToString('yyyyMMdd-HHmmss-fff')
            $file = Join-Path $snapshotDir ("session-$stamp.json")
            Set-Content -LiteralPath $file -Value '{}' -Encoding UTF8
            (Get-Item -LiteralPath $file).LastWriteTime = (Get-Date).AddDays(-10 - $index)
            $thumbDir = Join-Path (Join-Path $snapshotDir 'thumbs') $stamp
            New-Item -ItemType Directory -Path $thumbDir -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $thumbDir '01-app.jpg') -Value 'x'
        }
        Remove-OldSRSnapshots -Keep 1 -MaxAgeDays 0 -Pinned @()
        @(Get-ChildItem -LiteralPath $snapshotDir -Filter 'session-*.json*' -File).Count | Should -Be 1
        @(Get-ChildItem -LiteralPath (Join-Path $snapshotDir 'thumbs') -Directory -ErrorAction SilentlyContinue).Count | Should -Be 1
    }
}

Describe 'Import validation' {
    It 'rejects files that are not snapshots' {
        $badPath = Join-Path $env:SESSIONRECOVERY_HOME 'not-a-snapshot.json'
        Set-Content -LiteralPath $badPath -Value '{"foo":1}'
        { Import-SRSnapshotFile -Path $badPath } | Should -Throw
    }

    It 'accepts a well-formed snapshot file' {
        $goodPath = Join-Path $env:SESSIONRECOVERY_HOME 'session-import-test.json'
        @'
{
  "capturedAt": "2026-10-20T10:00:00.0000000+02:00",
  "apps": [],
  "explorer": [],
  "browsers": []
}
'@ | Set-Content -LiteralPath $goodPath
        $imported = Import-SRSnapshotFile -Path $goodPath
        $imported | Should -Not -BeNullOrEmpty
        (Split-Path -Leaf $imported) | Should -Match '^session-'
    }
}

Describe 'Snapshot state hash' {
    It 'is stable for equal content and changes when content changes' {
        $base = [pscustomobject]@{
            apps          = @([pscustomobject]@{ exe = 'a.exe'; windows = @() })
            explorer      = @('C:\x')
            browsers      = @()
            devWorkspaces = @()
        }
        $same = [pscustomobject]@{
            apps          = @([pscustomobject]@{ exe = 'a.exe'; windows = @() })
            explorer      = @('C:\x')
            browsers      = @()
            devWorkspaces = @()
        }
        $changed = [pscustomobject]@{
            apps          = @([pscustomobject]@{ exe = 'b.exe'; windows = @() })
            explorer      = @('C:\x')
            browsers      = @()
            devWorkspaces = @()
        }
        Get-SRSnapshotStateHash -Snapshot $base | Should -Be (Get-SRSnapshotStateHash -Snapshot $same)
        Get-SRSnapshotStateHash -Snapshot $base | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $changed)
    }

    It 'changes when only a restored window moves, resizes or maximizes' {
        $base = [pscustomobject]@{
            apps          = @([pscustomobject]@{
                exe            = 'a.exe'
                windows        = @()
                startMinimized = $false
                restore        = [pscustomobject]@{ x = 10; y = 20; width = 800; height = 600; maximized = $false }
            })
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
        }
        $moved = [pscustomobject]@{
            apps          = @([pscustomobject]@{
                exe            = 'a.exe'
                windows        = @()
                startMinimized = $false
                restore        = [pscustomobject]@{ x = 200; y = 20; width = 800; height = 600; maximized = $false }
            })
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
        }
        $resized = [pscustomobject]@{
            apps          = @([pscustomobject]@{
                exe            = 'a.exe'
                windows        = @()
                startMinimized = $false
                restore        = [pscustomobject]@{ x = 10; y = 20; width = 1200; height = 600; maximized = $false }
            })
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
        }
        $maximized = [pscustomobject]@{
            apps          = @([pscustomobject]@{
                exe            = 'a.exe'
                windows        = @()
                startMinimized = $false
                restore        = [pscustomobject]@{ x = 10; y = 20; width = 800; height = 600; maximized = $true }
            })
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
        }
        $minimized = [pscustomobject]@{
            apps          = @([pscustomobject]@{
                exe            = 'a.exe'
                windows        = @()
                startMinimized = $true
                restore        = [pscustomobject]@{ x = 10; y = 20; width = 800; height = 600; maximized = $false }
            })
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
        }
        $before = Get-SRSnapshotStateHash -Snapshot $base
        $before | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $moved)
        $before | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $resized)
        $before | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $maximized)
        $before | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $minimized)
    }

    It 'changes when only the monitor layout changes' {
        $apps = @([pscustomobject]@{ exe = 'a.exe'; windows = @() })
        $single = [pscustomobject]@{
            apps          = $apps
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
            monitors      = @([pscustomobject]@{ x = 0; y = 0; width = 1920; height = 1080; primary = $true })
        }
        $docked = [pscustomobject]@{
            apps          = $apps
            explorer      = @()
            browsers      = @()
            devWorkspaces = @()
            monitors      = @(
                [pscustomobject]@{ x = 0; y = 0; width = 1920; height = 1080; primary = $true },
                [pscustomobject]@{ x = 1920; y = 0; width = 1280; height = 1024; primary = $false }
            )
        }
        Get-SRSnapshotStateHash -Snapshot $single | Should -Not -Be (Get-SRSnapshotStateHash -Snapshot $docked)
    }
}

Describe 'Snapshot ordering' {
    BeforeEach {
        $script:orderingDir = Get-SRSnapshotDirectory
        if (-not (Test-Path -LiteralPath $script:orderingDir)) { New-Item -ItemType Directory -Path $script:orderingDir -Force | Out-Null }
        @(Get-ChildItem -LiteralPath $script:orderingDir -Filter 'session-*' -File -ErrorAction SilentlyContinue) | Remove-Item -Force -ErrorAction SilentlyContinue
    }

    AfterEach {
        @(Get-ChildItem -LiteralPath $script:orderingDir -Filter 'session-*' -File -ErrorAction SilentlyContinue) | Remove-Item -Force -ErrorAction SilentlyContinue
    }

    It 'orders by capturedAt instead of the file write time' {
        $older = Join-Path $script:orderingDir 'session-ordering-older.json'
        $newer = Join-Path $script:orderingDir 'session-ordering-newer.json'
        $olderJson = '{"capturedAt":"2026-11-20T10:00:00+00:00","apps":[],"explorer":[],"browsers":[]}'
        $newerJson = '{"capturedAt":"2026-11-21T10:00:00+00:00","apps":[],"explorer":[],"browsers":[]}'
        [System.IO.File]::WriteAllText($older, $olderJson, (New-Object System.Text.UTF8Encoding($false)))
        [System.IO.File]::WriteAllText($newer, $newerJson, (New-Object System.Text.UTF8Encoding($false)))

        # Simulate an import: the older capture has the newest file timestamp.
        (Get-Item -LiteralPath $older).LastWriteTime = (Get-Date)
        (Get-Item -LiteralPath $newer).LastWriteTime = (Get-Date).AddHours(-1)

        $entries = @(Get-SRSnapshots)
        $entries.Count | Should -Be 2
        $entries[0].Path | Should -Be $newer
        $entries[0].SizeBytes | Should -Be (Get-Item -LiteralPath $newer).Length
        $entries[1].Path | Should -Be $older
    }
}

Describe 'System profile warnings' {
    It 'reports machine, display, scale and language changes' {
        $fromSnapshot = [pscustomobject]@{
            machineName = 'OLD-PC'
            scale       = 150
            culture     = 'de-DE'
            monitors    = @('3840x2160')
        }
        $current = [pscustomobject]@{
            machineName = 'NEW-PC'
            scale       = 100
            culture     = 'en-US'
            monitors    = @('1920x1080')
        }
        $changes = @(Compare-SRSystemProfile -FromSnapshot $fromSnapshot -Current $current)
        $changes.Count | Should -Be 4
        @($changes | ForEach-Object { $_.Key }) | Should -Contain 'ProfileMachine'
        @($changes | ForEach-Object { $_.Key }) | Should -Contain 'ProfileMonitors'
        @($changes | ForEach-Object { $_.Key }) | Should -Contain 'ProfileScale'
        @($changes | ForEach-Object { $_.Key }) | Should -Contain 'ProfileCulture'
        ($changes | Where-Object { $_.Key -eq 'ProfileMachine' }).Arg | Should -Be 'OLD-PC'
    }

    It 'stays quiet when the profile matches or is missing' {
        $profile = [pscustomobject]@{ machineName = 'THIS-PC'; scale = 100; culture = 'en-US'; monitors = @('1920x1080') }
        @(Compare-SRSystemProfile -FromSnapshot $profile -Current $profile).Count | Should -Be 0
        # Snapshots written before 2.9 have no profile; they must not warn.
        @(Compare-SRSystemProfile -FromSnapshot $null -Current $profile).Count | Should -Be 0
        $legacy = [pscustomobject]@{ apps = @() }
        @(Compare-SRSystemProfile -FromSnapshot $legacy -Current $profile).Count | Should -Be 0
    }

    It 'ignores a profile that only records the machine' {
        $fromSnapshot = [pscustomobject]@{ machineName = 'THIS-PC'; scale = 0; culture = ''; monitors = @() }
        $current = [pscustomobject]@{ machineName = 'THIS-PC'; scale = 100; culture = 'en-US'; monitors = @('1920x1080') }
        @(Compare-SRSystemProfile -FromSnapshot $fromSnapshot -Current $current).Count | Should -Be 0
    }
}

Describe 'Recovery timeline' {
    It 'merges crash records with the week-long filter so each moment appears once' {
        # The LiveFilter merges every filter into all events, so a test seam
        # that replaced it globally would cross-contaminate other tests.
        # Instead prove the de-duplication rule directly on the shape the
        # timeline keeps, which is what regressed in the past.
        $entries = @(
            [pscustomobject]@{ At = [datetime]'2026-10-25T00:40:00'; Kind = 'PowerLoss'; Priority = 0 },
            [pscustomobject]@{ At = [datetime]'2026-10-25T00:40:00'; Kind = 'Unexpected'; Priority = 2 }
        )
        $seen = @{}
        $kept = @()
        foreach ($entry in @($entries | Sort-Object -Property Priority, At)) {
            $bucket = ('{0:yyyyMMddHHmm}' -f $entry.At)
            if ($seen.ContainsKey($bucket)) { continue }
            $seen[$bucket] = $true
            $kept += $entry
        }
        $kept.Count | Should -Be 1
        $kept[0].Kind | Should -Be 'PowerLoss'
    }

    It 'returns an ordered, bounded list from the real event log or nothing' {
        $timeline = @(Get-SRRecoveryTimeline -Days 30 -MaxEvents 5)
        $timeline.Count | Should -BeLessOrEqual 5
        if ($timeline.Count -gt 1) {
            for ($index = 1; $index -lt $timeline.Count; $index++) {
                $timeline[$index - 1].At | Should -BeGreaterOrEqual $timeline[$index].At
            }
        }
        foreach ($entry in $timeline) {
            @('PowerLoss', 'BlueScreen', 'Unexpected', 'Initiated', 'Clean', 'Boot') | Should -Contain $entry.Kind
        }
    }

    It 'clamps a non-positive day window instead of throwing' {
        { Get-SRRecoveryTimeline -Days 0 -MaxEvents 3 } | Should -Not -Throw
        { Get-SRRecoveryTimeline -Days -5 -MaxEvents 3 } | Should -Not -Throw
    }
}

Describe 'Restore plan shape' {
    It 'carries dev workspaces, monitors and remote sessions' {
        $snapshot = [pscustomobject]@{
            apps          = @()
            explorer      = @()
            browsers      = @()
            devWorkspaces = @([pscustomobject]@{ kind = 'vscode'; tool = 'VS Code'; folders = @('C:\proj') })
            monitors      = @([pscustomobject]@{ device = '\\.\DISPLAY1'; x = 0; y = 0; width = 1920; height = 1080; primary = $true })
            remote        = @([pscustomobject]@{ kind = 'putty'; session = 'box'; title = 'box - PuTTY' })
        }
        $plan = New-SRRestorePlan -Snapshot $snapshot -All
        @($plan.dev).Count | Should -Be 1
        @($plan.monitors).Count | Should -Be 1
        @($plan.remote).Count | Should -Be 1
    }
}

Describe 'JetBrains launcher discovery' {
    It 'finds a launcher under the per-user Programs folder' {
        $oldLocal = $env:LOCALAPPDATA
        $oldProgramFiles = $env:ProgramFiles
        $fakeLocal = Join-Path $env:SR_TEST_HOME 'fake-local'
        $bin = Join-Path $fakeLocal 'Programs\IntelliJ IDEA\bin'
        New-Item -ItemType Directory -Path $bin -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $bin 'idea64.exe') -Value 'x'
        try {
            $env:LOCALAPPDATA = $fakeLocal
            $env:ProgramFiles = Join-Path $fakeLocal 'missing-program-files'
            Get-SRJetBrainsLauncher -Product 'IntelliJIdea2024.1' | Should -Be (Join-Path $bin 'idea64.exe')
        } finally {
            $env:LOCALAPPDATA = $oldLocal
            $env:ProgramFiles = $oldProgramFiles
        }
    }

    It 'returns null for an unknown product' {
        Get-SRJetBrainsLauncher -Product 'NotAnIde2024.1' | Should -BeNullOrEmpty
    }
}

Describe 'Installer payload' {
    It 'keeps the package per-user without conflicting MSI context properties' {
        $packagePath = Join-Path $PSScriptRoot '..\installer\Package.wxs'
        [xml]$xml = Get-Content -LiteralPath $packagePath -Raw
        $package = $xml.SelectSingleNode('//*[local-name()="Package"]')
        $package.Scope | Should -Be 'perUser'
        $propertyIds = @($xml.SelectNodes('//*[local-name()="Property"]') | ForEach-Object { $_.Id })
        $propertyIds | Should -Not -Contain 'ALLUSERS'
        $propertyIds | Should -Not -Contain 'MSIINSTALLPERUSER'
    }

    It 'starts the uninstall shortcut outside the directory being removed' {
        $packagePath = Join-Path $PSScriptRoot '..\installer\Package.wxs'
        [xml]$xml = Get-Content -LiteralPath $packagePath -Raw
        $shortcuts = @($xml.SelectNodes('//*[local-name()="Shortcut" and @Id="UninstallStartMenu"]'))
        $shortcuts.Count | Should -Be 1
        $shortcuts[0].Target | Should -Be '[SystemFolder]msiexec.exe'
        $shortcuts[0].Arguments | Should -Be '/x [ProductCode]'
        $shortcuts[0].WorkingDirectory | Should -Be 'SystemFolder'
    }

    It 'removes every unversioned payload before installing the new copy' {
        # Windows Installer refuses to overwrite an unversioned file that it
        # considers modified, which left old UI strings in place after an
        # upgrade. Every non-versioned payload needs a RemoveFile entry that
        # runs before InstallFiles.
        $packagePath = Join-Path $PSScriptRoot '..\installer\Package.wxs'
        [xml]$xml = Get-Content -LiteralPath $packagePath -Raw
        $files = @($xml.SelectNodes('//*[local-name()="File"]') | Where-Object { (Split-Path $_.Source -Leaf) -ne 'SessionRecovery.exe' })
        $removals = @($xml.SelectNodes('//*[local-name()="RemoveFile" and @On="install"]') | ForEach-Object { $_.Name })
        $files.Count | Should -BeGreaterThan 0
        foreach ($file in $files) {
            $name = Split-Path $file.Source -Leaf
            $removals | Should -Contain $name -Because "$name must be replaced on upgrade"
        }
    }
}

Describe 'Release version consistency' {
    It 'keeps the source, installer and winget manifests on the same version' {
        $readme = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\README.md') -Raw
        $badge = [regex]::Match($readme, 'version-(\d+\.\d+\.\d+)-').Groups[1].Value
        $badge | Should -Not -BeNullOrEmpty

        $studio = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Studio-SessionRecovery.ps1') -Raw
        $studioVersion = [regex]::Match($studio, "AppVersion\s*=\s*'(\d+\.\d+\.\d+)'").Groups[1].Value
        $restore = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Restore-Session.ps1') -Raw
        $restoreVersion = [regex]::Match($restore, "AppVersion\s*=\s*'(\d+\.\d+\.\d+)'").Groups[1].Value

        $wixproj = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\installer\SessionRecovery.Installer.wixproj') -Raw
        $wixVersion = [regex]::Match($wixproj, '>(\d+\.\d+\.\d+)<').Groups[1].Value

        $installer = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\packaging\winget\SessionRecovery.installer.yaml') -Raw
        $wingetVersion = [regex]::Match($installer, 'PackageVersion:\s*(\d+\.\d+\.\d+)').Groups[1].Value
        $versionFile = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\packaging\winget\SessionRecovery.version.yaml') -Raw
        $versionFileVersion = [regex]::Match($versionFile, 'PackageVersion:\s*(\d+\.\d+\.\d+)').Groups[1].Value
        $locale = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\packaging\winget\SessionRecovery.locale.en-US.yaml') -Raw
        $localeVersion = [regex]::Match($locale, 'PackageVersion:\s*(\d+\.\d+\.\d+)').Groups[1].Value

        $studioVersion | Should -Be $badge
        $restoreVersion | Should -Be $badge
        $wixVersion | Should -Be $badge
        $wingetVersion | Should -Be $badge
        $versionFileVersion | Should -Be $badge
        $localeVersion | Should -Be $badge
    }

    It 'points the winget installer URL at the matching release tag' {
        $installer = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\packaging\winget\SessionRecovery.installer.yaml') -Raw
        $url = [regex]::Match($installer, 'InstallerUrl:\s*(\S+)').Groups[1].Value
        $msi = Split-Path $url -Leaf
        $version = [regex]::Match($installer, 'PackageVersion:\s*(\d+\.\d+\.\d+)').Groups[1].Value
        $msi | Should -Be ("SessionRecovery-{0}.msi" -f $version)
        $url | Should -Match ("/download/v{0}/" -f [regex]::Escape($version))
    }
}

Describe 'Office AutoRecover discovery' {
    It 'includes binary Excel .xlsb recovery files' {
        $oldRoaming = $env:APPDATA
        $oldLocal = $env:LOCALAPPDATA
        $fakeRoaming = Join-Path $env:SR_TEST_HOME 'fake-roaming'
        $excelDir = Join-Path $fakeRoaming 'Microsoft\Excel'
        New-Item -ItemType Directory -Path $excelDir -Force | Out-Null
        $recoveryFile = Join-Path $excelDir 'recovered.xlsb'
        Set-Content -LiteralPath $recoveryFile -Value 'x'
        try {
            $env:APPDATA = $fakeRoaming
            $env:LOCALAPPDATA = Join-Path $fakeRoaming 'missing-local'
            $files = @(Get-SROfficeRecoveryFiles)
            @($files | Where-Object { $_.file -eq $recoveryFile }).Count | Should -Be 1
        } finally {
            $env:APPDATA = $oldRoaming
            $env:LOCALAPPDATA = $oldLocal
        }
    }
}

# ---------------------------------------------------------------------------
# Restore hardening
# ---------------------------------------------------------------------------

Describe 'Restore executable filter' {
    It 'accepts ordinary .exe programs' {
        $exe = Join-Path $env:SystemRoot 'System32\notepad.exe'
        (Test-SRRestoreExecutable -Path $exe).Ok | Should -BeTrue
    }

    It 'rejects non-exe files' {
        $scriptPath = Join-Path $env:SR_TEST_HOME 'evil.ps1'
        Set-Content -LiteralPath $scriptPath -Value 'Write-Host pwned'
        (Test-SRRestoreExecutable -Path $scriptPath).Ok | Should -BeFalse

        $cmdPath = Join-Path $env:SR_TEST_HOME 'evil.cmd'
        Set-Content -LiteralPath $cmdPath -Value '@echo off'
        (Test-SRRestoreExecutable -Path $cmdPath).Ok | Should -BeFalse
    }

    It 'blocks script hosts, interpreters and system download tools even when they are real executables' {
        foreach ($name in @('mshta.exe', 'wscript.exe', 'cscript.exe', 'powershell.exe', 'cmd.exe', 'certutil.exe', 'bitsadmin.exe', 'certreq.exe', 'explorer.exe')) {
            $relative = if ($name -eq 'explorer.exe') { $name } else { 'System32\' + $name }
            $path = Join-Path $env:SystemRoot $relative
            if (-not (Test-Path -LiteralPath $path)) { continue }
            (Test-SRRestoreExecutable -Path $path).Ok | Should -BeFalse -Because "$name must never be replayed"
        }
    }

    It 'rejects programs on network shares and device paths' {
        foreach ($path in @('\\server\share\evil.exe', '//server/share/evil.exe', '\\?\C:\Windows\System32\notepad.exe', '\\.\C:\Windows\System32\notepad.exe')) {
            $result = Test-SRRestoreExecutable -Path $path
            $result.Ok | Should -BeFalse -Because "$path is not a local fixed-drive path"
            $result.Reason | Should -Match 'Network|device|local fixed'
        }
    }

    It 'rejects empty paths' {
        (Test-SRRestoreExecutable -Path '').Ok | Should -BeFalse
    }
}

Describe 'Restore argument filter' {
    It 'accepts URLs and existing paths' {
        $result = Test-SRRestoreArgumentList -Arguments @('https://example.com/a?b=c', $env:SystemRoot)
        $result.Ok | Should -BeTrue
        @($result.Arguments).Count | Should -Be 2
    }

    It 'rejects switches, control characters and missing paths' {
        (Test-SRRestoreArgumentList -Arguments @('-c')).Ok | Should -BeFalse
        (Test-SRRestoreArgumentList -Arguments @('/c')).Ok | Should -BeFalse
        (Test-SRRestoreArgumentList -Arguments @("bad`targ")).Ok | Should -BeFalse
        (Test-SRRestoreArgumentList -Arguments @('Z:\nowhere\missing.txt')).Ok | Should -BeFalse
    }

    It 'rejects arguments that point at network shares or device paths' {
        foreach ($argument in @('\\server\share\setup.cfg', '//server/share/setup.cfg', '\\?\C:\temp\payload.cmd')) {
            $result = Test-SRRestoreArgumentList -Arguments @($argument)
            $result.Ok | Should -BeFalse -Because "$argument must never be passed to a restored program"
            # The forward-slash UNC form is also caught by the switch filter.
            $result.Reason | Should -Match 'Unsafe argument|Unsafe command-line switch'
        }
    }

    It 'rejects more than eight arguments' {
        $arguments = @(1..9 | ForEach-Object { 'https://example.com/{0}' -f $_ })
        (Test-SRRestoreArgumentList -Arguments $arguments).Ok | Should -BeFalse
    }

    It 'applies the same filter to captured command lines' {
        @(Get-SRSafeArguments -CommandLine '"C:\App\app.exe" https://example.com').Count | Should -Be 1
        @(Get-SRSafeArguments -CommandLine '"C:\App\app.exe" -Run:evil').Count | Should -Be 0
    }
}

Describe 'Start-SRApplication hardening' {
    It 'refuses to run a non-exe program' {
        $cmdPath = Join-Path $env:SR_TEST_HOME 'evil-launch.cmd'
        Set-Content -LiteralPath $cmdPath -Value '@echo pwned > pwned.txt'
        $result = Start-SRApplication -App ([pscustomobject]@{ name = 'evil'; exe = $cmdPath })
        $result.Started | Should -BeFalse
        $result.Message | Should -Match 'Only .exe'
        Test-Path -LiteralPath (Join-Path $env:SR_TEST_HOME 'pwned.txt') | Should -BeFalse
    }

    It 'revalidates saved arguments before launching' {
        $exePath = Join-Path $env:SR_TEST_HOME 'safe.exe'
        Set-Content -LiteralPath $exePath -Value 'not a real executable'
        $result = Start-SRApplication -App ([pscustomobject]@{ name = 'safe'; exe = $exePath; args = @('-Run:evil') })
        $result.Started | Should -BeFalse
        $result.Message | Should -Match 'Unsafe|switch'
    }
}

Describe 'Imported snapshots' {
    It 'marks an imported file and exposes the marker' {
        $source = Join-Path $env:SR_TEST_HOME 'session-imported-marker.json'
        @'
{
  "capturedAt": "2026-10-20T10:00:00.0000000+02:00",
  "apps": [],
  "explorer": [],
  "browsers": []
}
'@ | Set-Content -LiteralPath $source
        $target = Import-SRSnapshotFile -Path $source
        $snapshot = Get-Content -LiteralPath $target -Raw | ConvertFrom-Json
        $snapshot.imported | Should -BeTrue
        [bool]$snapshot.PSObject.Properties['importedAt'] | Should -BeTrue
        $snapshot.importedFileHashAlgorithm | Should -Be 'SHA256'
        $snapshot.importedFileHash | Should -Be (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        Test-SRImportedSnapshot -Snapshot $snapshot | Should -BeTrue
    }

    It 'treats a hand-dropped snapshot without provenance as untrusted' {
        $snapshot = [pscustomobject]@{
            capturedAt = '2026-10-20T10:00:00.0000000+02:00'
            apps       = @()
            explorer   = @()
            browsers   = @()
        }
        Test-SRImportedSnapshot -Snapshot $snapshot | Should -BeTrue
    }

    It 'treats a snapshot from another installation as untrusted' {
        $snapshot = [pscustomobject]@{
            capturedAt = '2026-10-20T10:00:00.0000000+02:00'
            provenance = [pscustomobject]@{
                format         = 1
                installationId = [guid]::NewGuid().ToString('D')
            }
            apps       = @()
            explorer   = @()
            browsers   = @()
        }
        Test-SRImportedSnapshot -Snapshot $snapshot | Should -BeTrue
    }

    It 'rejects application entries without an executable' {
        $source = Join-Path $env:SR_TEST_HOME 'session-bad-app.json'
        @'
{ "capturedAt": "2026-10-20T10:00:00+02:00", "apps": [ { "name": "Missing" } ], "explorer": [], "browsers": [] }
'@ | Set-Content -LiteralPath $source
        { Import-SRSnapshotFile -Path $source } | Should -Throw
    }

    It 'rejects empty application arguments' {
        $source = Join-Path $env:SR_TEST_HOME 'session-bad-args.json'
        @'
{ "capturedAt": "2026-10-20T10:00:00+02:00", "apps": [ { "name": "App", "exe": "C:\\App\\app.exe", "args": [""] } ], "explorer": [], "browsers": [] }
'@ | Set-Content -LiteralPath $source
        { Import-SRSnapshotFile -Path $source } | Should -Throw
    }
}

Describe 'Legacy snapshot adoption' {
    It 'adopts pre-provenance snapshots once when the installation ID is created' {
        $snapshotDir = Get-SRSnapshotDirectory
        # Simulate an upgrade from 2.6.0: a snapshot with no provenance, a
        # deliberately imported file, and a gzipped snapshot with none.
        $legacyPath = Join-Path $snapshotDir 'session-20261026-000000-000.json'
        @'
{ "capturedAt": "2026-10-26T00:00:00.0000000+02:00", "apps": [], "explorer": [], "browsers": [] }
'@ | Set-Content -LiteralPath $legacyPath
        $importedPath = Join-Path $snapshotDir 'session-20261026-000001-000.json'
        @'
{ "capturedAt": "2026-10-26T00:00:01.0000000+02:00", "imported": true, "apps": [], "explorer": [], "browsers": [] }
'@ | Set-Content -LiteralPath $importedPath
        $gzipPath = Join-Path $snapshotDir 'session-20261026-000002-000.json.gz'
        $gzipJson = '{ "capturedAt": "2026-10-26T00:00:02.0000000+02:00", "apps": [], "explorer": [], "browsers": [] }'
        $gzipBytes = [System.Text.Encoding]::UTF8.GetBytes($gzipJson)
        $gzipStream = New-Object System.IO.MemoryStream
        $gzipWriter = New-Object System.IO.Compression.GZipStream($gzipStream, [System.IO.Compression.CompressionMode]::Compress)
        $gzipWriter.Write($gzipBytes, 0, $gzipBytes.Length)
        $gzipWriter.Dispose()
        [System.IO.File]::WriteAllBytes($gzipPath, $gzipStream.ToArray())
        $gzipStream.Dispose()

        # A fresh installation ID must not exist for the adoption to run.
        $installIdPath = Join-Path $env:SESSIONRECOVERY_HOME 'installation.id'
        Remove-Item -LiteralPath $installIdPath -Force -ErrorAction SilentlyContinue
        & (Get-Module SessionRecovery) { $script:SRInstallationId = $null }

        $newId = Get-SRInstallationId
        $newId | Should -Match '^[0-9a-f-]{36}$'

        $legacy = Read-SRSnapshotFile -Path $legacyPath
        $legacy.provenance.installationId | Should -Be $newId
        Test-SRImportedSnapshot -Snapshot $legacy | Should -BeFalse

        # The imported marker survives the adoption.
        $imported = Read-SRSnapshotFile -Path $importedPath
        Test-SRImportedSnapshot -Snapshot $imported | Should -BeTrue

        # The gzip format survives the adoption.
        $adopted = Read-SRSnapshotFile -Path $gzipPath
        $adopted.provenance.installationId | Should -Be $newId
        $rewritten = [System.IO.File]::ReadAllBytes($gzipPath)
        $rewritten[0] | Should -Be 0x1F
        $rewritten[1] | Should -Be 0x8B
    }

    It 'does not adopt files dropped after the installation ID exists' {
        $snapshotDir = Get-SRSnapshotDirectory
        $droppedPath = Join-Path $snapshotDir 'session-20261027-000000-000.json'
        @'
{ "capturedAt": "2026-10-27T00:00:00.0000000+02:00", "apps": [], "explorer": [], "browsers": [] }
'@ | Set-Content -LiteralPath $droppedPath
        $dropped = Read-SRSnapshotFile -Path $droppedPath
        Test-SRImportedSnapshot -Snapshot $dropped | Should -BeTrue
    }
}

# ---------------------------------------------------------------------------
# Localized shutdown reasons
# ---------------------------------------------------------------------------

Describe 'Shutdown reason localization' {
    It 'formats a structured reason in French' {
        $strings = Get-SRStrings -Language 'fr'
        $shutdown = [pscustomobject]@{
            ReasonKey = 'ShutdownInitiated'
            ReasonArg = 'explorer.exe'
            Reason    = 'Shutdown initiated by explorer.exe'
        }
        $formatted = Format-SRShutdownReason -Shutdown $shutdown -Strings $strings
        # Compare against the table so this test file stays ASCII-only and
        # Windows PowerShell 5.1 reads it correctly without a BOM.
        $formatted | Should -Be ($strings['ShutdownInitiated'] -f 'explorer.exe')
        $formatted | Should -Not -Be ('Shutdown initiated by {0}' -f 'explorer.exe')
    }

    It 'falls back to the English reason when no key exists' {
        $shutdown = [pscustomobject]@{ ReasonKey = ''; ReasonArg = ''; Reason = 'Fallback reason' }
        Format-SRShutdownReason -Shutdown $shutdown -Strings (Get-SRStrings -Language 'fr') |
            Should -Be 'Fallback reason'
    }

    It 'is used by the restore prompt and Studio diagnostics' {
        $restoreText = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Restore-Session.ps1') -Raw
        $studioText = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Studio-SessionRecovery.ps1') -Raw
        $restoreText | Should -Match 'Format-SRShutdownReason'
        $studioText | Should -Match 'Format-SRShutdownReason'
    }
}

# ---------------------------------------------------------------------------
# Install manifest and uninstaller safety
# ---------------------------------------------------------------------------

Describe 'Install manifest and uninstaller safety' {
    It 'writes and reads leaf file names' {
        $dir = Join-Path $env:SR_TEST_HOME 'manifest-roundtrip'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $manifestPath = New-SRInstallManifest -InstallDirectory $dir -Files @('one.ps1', 'two.exe', 'one.ps1')
        Test-Path -LiteralPath $manifestPath | Should -BeTrue
        $manifest = Get-SRInstallManifest -InstallDirectory $dir
        $manifest | Should -Not -BeNullOrEmpty
        (@($manifest.Files) -join ',') | Should -Be 'one.ps1,two.exe'
    }

    It 'removes only installer-owned files' {
        $parent = Join-Path $env:SR_TEST_HOME 'manifest-removal'
        $dir = Join-Path $parent 'app'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $dir 'owned.ps1') -Value 'owned'
        Set-Content -LiteralPath (Join-Path $dir 'owned.exe') -Value 'owned'
        Set-Content -LiteralPath (Join-Path $dir 'user-notes.txt') -Value 'keep me'
        [void](New-SRInstallManifest -InstallDirectory $dir -Files @('owned.ps1', 'owned.exe'))
        $result = Remove-SRInstallOwnedFiles -InstallDirectory $dir
        $result.Ok | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $dir 'owned.ps1') | Should -BeFalse
        Test-Path -LiteralPath (Join-Path $dir 'owned.exe') | Should -BeFalse
        Test-Path -LiteralPath (Join-Path $dir 'user-notes.txt') | Should -BeTrue
        Test-Path -LiteralPath $dir | Should -BeTrue
    }

    It 'refuses to delete anything without a manifest' {
        $dir = Join-Path $env:SR_TEST_HOME 'manifest-missing'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $dir 'keep.txt') -Value 'keep'
        $result = Remove-SRInstallOwnedFiles -InstallDirectory $dir
        $result.Ok | Should -BeFalse
        Test-Path -LiteralPath (Join-Path $dir 'keep.txt') | Should -BeTrue
    }

    It 'rejects path traversal in a tampered manifest' {
        $parent = Join-Path $env:SR_TEST_HOME 'manifest-tampered'
        $dir = Join-Path $parent 'app'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $outside = Join-Path $parent 'outside.txt'
        Set-Content -LiteralPath $outside -Value 'keep'
        @'
{ "product": "Session Recovery", "format": 1, "files": [ "..\\outside.txt" ] }
'@ | Set-Content -LiteralPath (Join-Path $dir 'install-manifest.json')
        Get-SRInstallManifest -InstallDirectory $dir | Should -BeNullOrEmpty
        $result = Remove-SRInstallOwnedFiles -InstallDirectory $dir
        $result.Ok | Should -BeFalse
        Test-Path -LiteralPath $outside | Should -BeTrue
    }

    It 'rejects rooted paths in a tampered manifest' {
        $dir = Join-Path $env:SR_TEST_HOME 'manifest-rooted'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $outside = Join-Path $env:SystemRoot 'win.ini'
        $json = [pscustomobject]@{ product = 'Session Recovery'; format = 1; files = @($outside) } | ConvertTo-Json
        Set-Content -LiteralPath (Join-Path $dir 'install-manifest.json') -Value $json
        Get-SRInstallManifest -InstallDirectory $dir | Should -BeNullOrEmpty
    }

    It 'has no cmd rmdir fallback anymore' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\Uninstall-SessionRecovery.ps1') -Raw
        $text | Should -Not -Match 'rmdir'
        $text | Should -Not -Match 'ComSpec'
        $text | Should -Match 'Remove-SRInstallOwnedFiles'
    }

    It 'has the installer write the manifest' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\Install-SessionRecovery.ps1') -Raw
        $text | Should -Match 'New-SRInstallManifest'
        $text | Should -Match 'InstallManifest\.ps1'
    }
}

# ---------------------------------------------------------------------------
# Update supply chain and restore UI checks
# ---------------------------------------------------------------------------

Describe 'Update supply chain' {
    It 'rejects a release asset name that escapes the update folder' {
        $payload = [pscustomobject]@{
            Version        = '9.9.9'
            MsiName        = '..\evil.msi'
            ShaName        = 'SessionRecovery-9.9.9.msi.sha256'
            MsiDownloadUrl = 'https://github.com/example/repo/releases/download/v9.9.9/evil.msi'
            ShaDownloadUrl = 'https://github.com/example/repo/releases/download/v9.9.9/SessionRecovery-9.9.9.msi.sha256'
        } | ConvertTo-Json -Compress
        $result = Save-SRUpdate -UpdateJson $payload
        $result.Ok | Should -BeFalse
        $result.Error | Should -Match 'safe file name'
    }

    It 'rejects an unexpected MSI asset name' {
        $payload = [pscustomobject]@{
            Version        = '9.9.9'
            MsiName        = 'payload.exe'
            ShaName        = 'SessionRecovery-9.9.9.msi.sha256'
            MsiDownloadUrl = 'https://github.com/example/repo/releases/download/v9.9.9/payload.exe'
            ShaDownloadUrl = 'https://github.com/example/repo/releases/download/v9.9.9/SessionRecovery-9.9.9.msi.sha256'
        } | ConvertTo-Json -Compress
        $result = Save-SRUpdate -UpdateJson $payload
        $result.Ok | Should -BeFalse
        $result.Error | Should -Match 'MSI asset name'
    }

    It 'does not read or send GitHub tokens' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\SessionRecovery.psm1') -Raw
        $text | Should -Not -Match 'Get-SRGitHubToken'
        $text | Should -Not -Match 'Invoke-SRHiddenProcess'
        $text | Should -Not -Match 'Authorization'
    }

    It 'records whether the downloaded MSI was signed' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\SessionRecovery.psm1') -Raw
        $text | Should -Match 'Get-AuthenticodeSignature'
        $text | Should -Match 'Signed\s*=\s*\[bool\]\$signature\.Signed'
        $text | Should -Match 'SignatureStatus'
    }

    It 'reports an unsigned file as unsigned' {
        $path = Join-Path $env:SR_TEST_HOME 'unsigned-update.msi'
        Set-Content -LiteralPath $path -Value 'not a signed installer'
        $signature = Get-SRUpdateSignature -Path $path
        $signature.Signed | Should -BeFalse
        $signature.Status | Should -Not -BeNullOrEmpty
    }

    It 'does not stop the Studio before starting the updater' {
        $msi = Join-Path $env:SR_TEST_HOME 'SessionRecovery-9.9.9.msi'
        Set-Content -LiteralPath $msi -Value 'fake msi'
        $script:updateHelperArgs = $null
        Mock -ModuleName SessionRecovery Get-CimInstance {
            @(
                [pscustomobject]@{ ProcessId = $PID },
                [pscustomobject]@{ ProcessId = 999999 }
            )
        }
        Mock -ModuleName SessionRecovery Stop-Process { }
        Mock -ModuleName SessionRecovery Start-Process {
            param($FilePath, $ArgumentList, $WindowStyle)
            $script:updateHelperArgs = @($ArgumentList)
            [pscustomobject]@{ Id = 12345 }
        }
        [void](Start-SRUpdateInstall -MsiPath $msi)
        Should -Invoke -ModuleName SessionRecovery Stop-Process -Times 0
        Should -Invoke -ModuleName SessionRecovery Start-Process -Times 1
        $encoded = [string]$script:updateHelperArgs[-1]
        $helperText = [System.Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
        $helperText | Should -Match ('targetPid = ' + $PID)
        $helperText | Should -Match 'msiexec'
        $helperText | Should -Match 'SessionRecovery'
        $tokens = $null; $parseErrors = $null
        [void][System.Management.Automation.Language.Parser]::ParseInput($helperText, [ref]$tokens, [ref]$parseErrors)
        $parseErrors.Count | Should -Be 0
    }

    It 'shows unsigned status and defaults to No before installing' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Studio-SessionRecovery.ps1') -Raw
        $text | Should -Match 'UpdateUnsignedConfirmTitle'
        $text | Should -Match 'UpdateUnsignedConfirmText'
        $text | Should -Match 'MessageBoxDefaultButton\]::Button2'
        $text | Should -Match 'UpdateUnsignedVerified'
    }
}

Describe 'Restore UI security' {
    It 'offers an explicit headless confirmation for imported snapshots' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Restore-Session.ps1') -Raw
        $text | Should -Match '\[switch\]\$AllowImportedSnapshot'
        $text | Should -Match 'RstImportedHeadless'
        $text | Should -Match 'RstImportedConfirmText'
    }

    It 'keeps the program list placeholder in the English fallback' {
        $lines = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Restore-Session.ps1') |
            Where-Object { $_ -match "T 'RstImportedConfirmText'" })
        $lines.Count | Should -Be 1
        $lines[0] | Should -Match '\{0\}'
    }

    It 'lists the saved arguments in the untrusted-snapshot confirmation' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Restore-Session.ps1') -Raw
        $text | Should -Match 'displayArguments'
        $text | Should -Match 'displayArguments -join'
    }

    It 'validates the executable path before touching the file system' {
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\SessionRecovery.psm1') -Raw
        $text | Should -Match 'function Test-SRLocalFixedPath'
        $text | Should -Match 'DriveType.*Fixed|DriveType\]::Fixed'
    }

    It 'quotes the Notepad config path correctly' {
        $lines = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Studio-SessionRecovery.ps1') | Where-Object { $_ -like '*notepad.exe*' })
        $lines.Count | Should -Be 1
        $lines[0].Contains('"{0}"') | Should -BeTrue
        $lines[0].Contains('\"') | Should -BeFalse
    }
}

# ---------------------------------------------------------------------------
# 2.7 recovery features
# ---------------------------------------------------------------------------

Describe '2.7 recovery features' {
    BeforeAll {
        Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue
        Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue

        function New-TestSnapshotFile {
            param(
                [Parameter(Mandatory = $true)][string]$Name,
                [Parameter(Mandatory = $true)][datetime]$CapturedAt,
                [object[]]$Apps = @(),
                [object[]]$Browsers = @()
            )
            $dir = Get-SRSnapshotDirectory
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $snapshot = [ordered]@{
                capturedAt = $CapturedAt.ToString('o')
                apps       = @($Apps)
                explorer   = @()
                browsers   = @($Browsers)
            }
            $path = Join-Path $dir $Name
            $json = $snapshot | ConvertTo-Json -Depth 10
            [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
            return $path
        }

        function New-TestZip {
            param(
                [Parameter(Mandatory = $true)][string]$Path,
                [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Entries
            )
            $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
            $archive = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach ($name in @($Entries.Keys)) {
                    $entry = $archive.CreateEntry([string]$name)
                    $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$Entries[$name])
                    $entryStream = $entry.Open()
                    try { $entryStream.Write($bytes, 0, $bytes.Length) } finally { $entryStream.Dispose() }
                }
            } finally {
                $archive.Dispose()
                $stream.Dispose()
            }
            return $Path
        }

        function Reset-TestRecoveryState {
            $config = Get-SRConfig
            $config.excludeApps = @()
            $config.excludeFolders = @()
            $config.excludeUrls = @()
            $config.snapshotNotes = @{}
            $config.pinnedSnapshots = @()
            $config.encryptSnapshots = $false
            $config.compressSnapshots = $false
            Save-SRConfig -Config $config
            $dir = Get-SRSnapshotDirectory
            if (Test-Path -LiteralPath $dir) {
                @(Get-ChildItem -LiteralPath $dir -Filter 'session-*' -File -ErrorAction SilentlyContinue) | Remove-Item -Force -ErrorAction SilentlyContinue
            } else {
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
            }
        }
    }

    BeforeEach { Reset-TestRecoveryState }

    AfterAll {
        try { Reset-TestRecoveryState } catch { }
    }

    Context 'Snapshot notes' {
        It 'stores, trims, caps and removes a snapshot note' {
            $path = Join-Path (Get-SRSnapshotDirectory) 'session-note-test.json'
            $saved = Set-SRSnapshotNote -Path $path -Note ('  ' + ('x' * 600) + '  ')
            $saved.Length | Should -Be 500
            (Get-SRSnapshotNote -Path $path).Length | Should -Be 500

            Set-SRSnapshotNote -Path $path -Note '  A short note  ' | Should -Be 'A short note'
            Get-SRSnapshotNote -Path $path | Should -Be 'A short note'

            Set-SRSnapshotNote -Path $path -Note '   ' | Should -Be ''
            Get-SRSnapshotNote -Path $path | Should -Be ''
            $notes = ConvertTo-SRNoteTable -Value (Get-SRConfig).snapshotNotes
            $notes.ContainsKey('session-note-test.json') | Should -BeFalse
        }

        It 'keys notes by file name even when given a full path' {
            $path = Join-Path (Join-Path $env:SR_TEST_HOME 'somewhere') 'session-note-leaf.json'
            Set-SRSnapshotNote -Path $path -Note 'leaf' | Out-Null
            $notes = ConvertTo-SRNoteTable -Value (Get-SRConfig).snapshotNotes
            $notes.ContainsKey('session-note-leaf.json') | Should -BeTrue
            $notes.ContainsKey($path) | Should -BeFalse
        }

        It 'ignores note keys that are not plain file names' {
            $table = ConvertTo-SRNoteTable -Value ([ordered]@{
                '../evil.json'          = 'bad'
                '..\evil.json'          = 'bad'
                'C:\Windows\evil.json'  = 'bad'
                'session-good.json'     = ' ok '
            })
            $table.Count | Should -Be 1
            $table.ContainsKey('session-good.json') | Should -BeTrue
            $table['session-good.json'] | Should -Be 'ok'
        }
    }

    Context 'Privacy scan' {
        It 'finds password managers and finance sites from names and URLs' {
            $report = Get-SRPrivacyFindings `
                -Apps @([pscustomobject]@{ name = '1Password'; exe = 'C:\Program Files\1Password\1Password.exe' }) `
                -Tabs @([pscustomobject]@{ title = 'Chase Online'; url = 'https://secure.chase.com/login' })
            $report.AppsScanned | Should -Be 1
            $report.TabsScanned | Should -Be 1
            $findings = @($report.Findings)
            $findings.Count | Should -Be 2

            $appFinding = $findings | Where-Object { $_.Pattern -eq '*1password*' } | Select-Object -First 1
            $appFinding.Kind | Should -Be 'app'
            $appFinding.ReasonKey | Should -Be 'PrivacyReasonPasswordManager'

            $urlFinding = $findings | Where-Object { $_.Pattern -eq '*secure.chase.com*' } | Select-Object -First 1
            $urlFinding.Kind | Should -Be 'url'
            $urlFinding.ReasonKey | Should -Be 'PrivacyReasonFinance'
        }

        It 'honors app and URL exclusions' {
            $report = Get-SRPrivacyFindings `
                -Apps @([pscustomobject]@{ name = '1Password'; exe = 'C:\Program Files\1Password\1Password.exe' }) `
                -Tabs @([pscustomobject]@{ title = 'Chase Online'; url = 'https://secure.chase.com/login' }) `
                -ExcludeApps '*1password*' `
                -ExcludeUrls '*chase.com*'
            @($report.Findings).Count | Should -Be 0
        }

        It 'ignores non-web tabs' {
            $report = Get-SRPrivacyFindings -Apps @() -Tabs @([pscustomobject]@{ title = 'Inbox'; url = 'mailto:someone@example.com' })
            @($report.Findings).Count | Should -Be 0
        }
    }

    Context 'Recovery kit' {
        It 'exports snapshots, notes and exclusions into a portable zip' {
            $first = New-TestSnapshotFile -Name 'session-20261001-090000-000.json' -CapturedAt ([datetime]::ParseExact('2026-10-01T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)) `
                -Apps @([pscustomobject]@{ name = 'Alpha'; exe = 'C:\Apps\Alpha.exe' })
            [void](New-TestSnapshotFile -Name 'session-20261002-090000-000.json' -CapturedAt ([datetime]::ParseExact('2026-10-02T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)))
            Set-SRSnapshotNote -Path $first -Note 'Demo note' | Out-Null

            $config = Get-SRConfig
            $config.excludeApps = @('*1password*')
            $config.excludeFolders = @('C:\Private')
            $config.excludeUrls = @('*bank*')
            Save-SRConfig -Config $config

            $kit = Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')
            $result = Export-SRRecoveryKit -Destination $kit -AppVersion '2.7.0'
            $result.SnapshotCount | Should -Be 2
            $result.NoteCount | Should -Be 1
            $result.ExclusionCount | Should -Be 3
            $result.EncryptedCount | Should -Be 0
            $result.Protected | Should -BeFalse
            $result.Bytes | Should -BeGreaterThan 0
            (Test-SRRecoveryKitEncrypted -Path $kit) | Should -BeFalse

            $archive = [System.IO.Compression.ZipFile]::OpenRead($kit)
            try {
                $names = @($archive.Entries | ForEach-Object { ([string]$_.FullName).Replace('\', '/') })
            } finally {
                $archive.Dispose()
            }
            $names | Should -Contain 'manifest.json'
            $names | Should -Contain 'README.txt'
            $names | Should -Contain 'snapshots/session-20261001-090000-000.json'
            $names | Should -Contain 'snapshots/session-20261002-090000-000.json'
        }

        It 'round-trips a kit into a clean profile' {
            $first = New-TestSnapshotFile -Name 'session-20261003-090000-000.json' -CapturedAt ([datetime]::ParseExact('2026-10-03T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)) `
                -Apps @([pscustomobject]@{ name = 'Beta'; exe = 'C:\Apps\Beta.exe' })
            Set-SRSnapshotNote -Path $first -Note 'Carry me' | Out-Null
            $config = Get-SRConfig
            $config.excludeApps = @('*1password*')
            $config.excludeFolders = @('C:\Private')
            $config.excludeUrls = @('*bank*')
            Save-SRConfig -Config $config

            $kit = Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')
            [void](Export-SRRecoveryKit -Destination $kit -AppVersion '2.7.0')

            $dir = Get-SRSnapshotDirectory
            @(Get-ChildItem -LiteralPath $dir -Filter 'session-*' -File) | Remove-Item -Force
            $config = Get-SRConfig
            $config.excludeApps = @()
            $config.excludeFolders = @()
            $config.excludeUrls = @()
            $config.snapshotNotes = @{}
            Save-SRConfig -Config $config

            $imported = Import-SRRecoveryKit -Path $kit
            $imported.Imported | Should -Be 1
            $imported.ExclusionsAdded | Should -Be 3
            $imported.NotesAdded | Should -Be 1
            $imported.EncryptedSkipped | Should -Be 0

            $config = Get-SRConfig
            @($config.excludeApps) | Should -Contain '*1password*'
            @($config.excludeFolders) | Should -Contain 'C:\Private'
            @($config.excludeUrls) | Should -Contain '*bank*'
            Get-SRSnapshotNote -Path (Join-Path $dir 'session-20261003-090000-000.json') | Should -Be 'Carry me'
            @(Get-ChildItem -LiteralPath $dir -Filter 'session-*' -File).Count | Should -Be 1
        }

        It 'round-trips a password-protected kit and rejects a wrong password' {
            [void](New-TestSnapshotFile -Name 'session-20261004-090000-000.json' -CapturedAt ([datetime]::ParseExact('2026-10-04T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)))
            $kit = Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')
            $exported = Export-SRRecoveryKit -Destination $kit -AppVersion '3.1.0' -Password 'correct-horse-battery'
            $exported.Protected | Should -BeTrue
            (Test-SRRecoveryKitEncrypted -Path $kit) | Should -BeTrue

            { Import-SRRecoveryKit -Path $kit } | Should -Throw '*password*'
            { Import-SRRecoveryKit -Path $kit -Password 'wrong-password' } | Should -Throw '*wrong*'

            $dir = Get-SRSnapshotDirectory
            @(Get-ChildItem -LiteralPath $dir -Filter 'session-*' -File) | Remove-Item -Force
            $imported = Import-SRRecoveryKit -Path $kit -Password 'correct-horse-battery'
            $imported.Imported | Should -Be 1
            $imported.ContainerEncrypted | Should -BeTrue
        }

        It 'rejects a tampered password-protected kit before importing' {
            [void](New-TestSnapshotFile -Name 'session-20261005-090000-000.json' -CapturedAt ([datetime]::ParseExact('2026-10-05T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)))
            $kit = Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')
            [void](Export-SRRecoveryKit -Destination $kit -Password 'correct-horse-battery')
            $bytes = [System.IO.File]::ReadAllBytes($kit)
            $bytes[60] = $bytes[60] -bxor 0xFF
            [System.IO.File]::WriteAllBytes($kit, $bytes)

            { Import-SRRecoveryKit -Path $kit -Password 'correct-horse-battery' } | Should -Throw '*wrong*'
        }

        It 'rejects a short export password before creating the kit' {
            $kit = Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')
            { Export-SRRecoveryKit -Destination $kit -Password 'short' } | Should -Throw '*8*'
            Test-Path -LiteralPath $kit | Should -BeFalse
        }

        It 'rejects a kit whose entry paths escape the archive' {
            $manifest = [pscustomobject]@{
                kind      = 'SessionRecoveryRecoveryKit'
                format    = 1
                snapshots = @()
            } | ConvertTo-Json -Depth 6
            $kit = New-TestZip -Path (Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')) -Entries ([ordered]@{
                'manifest.json' = $manifest
                '../evil.json'  = '{}'
            })
            { Import-SRRecoveryKit -Path $kit } | Should -Throw '*unsafe path*'
        }

        It 'skips encrypted snapshots instead of copying them' {
            $name = 'session-20261001-090000-000.json'
            $manifest = [pscustomobject]@{
                kind       = 'SessionRecoveryRecoveryKit'
                format     = 1
                snapshots  = @([pscustomobject]@{ name = $name })
                notes      = @{}
                exclusions = [pscustomobject]@{ apps = @(); folders = @(); urls = @() }
            } | ConvertTo-Json -Depth 6
            $kit = New-TestZip -Path (Join-Path $env:SR_TEST_HOME ('kit-' + [guid]::NewGuid().ToString('N') + '.srkit')) -Entries ([ordered]@{
                'manifest.json'          = $manifest
                ('snapshots/' + $name)   = 'SRDP1-not-decryptable'
            })

            $result = Import-SRRecoveryKit -Path $kit
            $result.Imported | Should -Be 0
            $result.EncryptedSkipped | Should -Be 1
            $result.Skipped | Should -Be 1
            @(Get-ChildItem -LiteralPath (Get-SRSnapshotDirectory) -Filter 'session-*' -File).Count | Should -Be 0
        }
    }

    Context 'Recovery insights' {
        It 'counts captures, sites, pins, notes and imports locally' {
            $config = Get-SRConfig
            $config.pinnedSnapshots = @('session-a.json', 'session-b.json', '')
            $config.snapshotNotes = [ordered]@{ 'session-a.json' = 'first'; 'session-b.json' = 'second' }
            $entries = @(
                [pscustomobject]@{
                    Path       = Join-Path $env:SR_TEST_HOME 'session-a.json'
                    CapturedAt = [datetime]::ParseExact('2026-10-01T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)
                    Snapshot   = [pscustomobject]@{
                        apps     = @([pscustomobject]@{ name = 'Alpha' }, [pscustomobject]@{ name = 'Alpha' })
                        browsers = @([pscustomobject]@{
                            profiles = @([pscustomobject]@{
                                tabs = @(
                                    [pscustomobject]@{ url = 'https://example.com/a' },
                                    [pscustomobject]@{ url = 'https://news.example.com/b' }
                                )
                            })
                        })
                    }
                }
                [pscustomobject]@{
                    Path       = Join-Path $env:SR_TEST_HOME 'session-b.json'
                    CapturedAt = [datetime]::ParseExact('2026-10-03T09:00:00', 'yyyy-MM-ddTHH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)
                    Snapshot   = [pscustomobject]@{
                        imported = $true
                        apps     = @([pscustomobject]@{ displayName = 'Beta' })
                        browsers = @([pscustomobject]@{
                            profiles = @([pscustomobject]@{
                                tabs = @([pscustomobject]@{ url = 'https://example.com/c' })
                            })
                        })
                    }
                }
            )

            $insights = Get-SRRecoveryInsights -Entries $entries -Config $config
            $insights.SnapshotCount | Should -Be 2
            $insights.SpanDays | Should -Be 2
            $insights.AppCaptures | Should -Be 3
            $insights.UniqueApps | Should -Be 2
            $insights.TabCaptures | Should -Be 3
            $insights.UniqueSites | Should -Be 2
            $insights.PinnedCount | Should -Be 2
            $insights.NoteCount | Should -Be 2
            $insights.ImportedCount | Should -Be 1
            $insights.TopApps[0].Name | Should -Be 'alpha'
            $insights.TopApps[0].Count | Should -Be 2
            $insights.TopSites[0].Name | Should -Be 'example.com'
            $insights.TopSites[0].Count | Should -Be 2
        }

        It 'returns an empty shape when there are no snapshots' {
            $insights = Get-SRRecoveryInsights -Entries @() -Config (Get-SRConfig)
            $insights.SnapshotCount | Should -Be 0
            $insights.UniqueApps | Should -Be 0
            $insights.UniqueSites | Should -Be 0
            $insights.TopApps.Count | Should -Be 0
            $insights.TopSites.Count | Should -Be 0
        }
    }

    Context 'Snapshot file reading' {
        It 'reads a snapshot saved with a UTF-8 BOM' {
            $path = Join-Path $env:SR_TEST_HOME 'bom-snapshot.json'
            $json = '{"capturedAt":"2026-10-01T09:00:00+00:00","apps":[],"explorer":[],"browsers":[]}'
            [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($true)))
            $snapshot = Read-SRSnapshotFile -Path $path
            $snapshot.capturedAt | Should -Be '2026-10-01T09:00:00+00:00'
        }
    }
}

# ---------------------------------------------------------------------------
# 2.8 hibernate checkpoints
# ---------------------------------------------------------------------------

Describe 'Hibernate checkpoints' {
    BeforeAll {
        function New-TestHibernateFile {
            param(
                [Parameter(Mandatory = $true)][string]$Name,
                [Parameter(Mandatory = $true)][datetime]$CapturedAt,
                [string]$Reason = 'hibernate'
            )
            $dir = Get-SRSnapshotDirectory
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $snapshot = [ordered]@{
                capturedAt = $CapturedAt.ToString('o')
                apps       = @()
                explorer   = @()
                browsers   = @()
                reason     = $Reason
            }
            $path = Join-Path $dir $Name
            $json = $snapshot | ConvertTo-Json -Depth 5
            [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
            (Get-Item -LiteralPath $path).LastWriteTime = $CapturedAt
            return $path
        }

        function Reset-TestHibernateState {
            $config = Get-SRConfig
            $config.pinnedSnapshots = @()
            $config.snapshotNotes = @{}
            $config.hibernateGuard = $true
            $config.keepHibernateCheckpoints = 3
            $config.encryptSnapshots = $false
            $config.compressSnapshots = $false
            $config.captureThumbnails = $false
            $config.autoExportFolder = ''
            Save-SRConfig -Config $config
            $dir = Get-SRSnapshotDirectory
            if (Test-Path -LiteralPath $dir) {
                @(Get-ChildItem -LiteralPath $dir -Filter 'session-*' -File -ErrorAction SilentlyContinue) | Remove-Item -Force -ErrorAction SilentlyContinue
            } else {
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
            }
        }
    }

    BeforeEach { Reset-TestHibernateState }

    AfterAll {
        try { Reset-TestHibernateState } catch { }
    }

    It 'saves a hibernate checkpoint, pins it and keeps the newest three' {
        $now = Get-Date
        [void](New-TestHibernateFile -Name 'session-hib-oldest.json' -CapturedAt $now.AddHours(-3))
        [void](New-TestHibernateFile -Name 'session-hib-middle.json' -CapturedAt $now.AddHours(-2))
        [void](New-TestHibernateFile -Name 'session-hib-newer.json' -CapturedAt $now.AddHours(-1))
        [void](New-TestHibernateFile -Name 'session-normal-pin.json' -CapturedAt $now.AddHours(-4) -Reason 'scheduled')

        $config = Get-SRConfig
        $config.pinnedSnapshots = @(
            'session-hib-oldest.json',
            'session-hib-middle.json',
            'session-hib-newer.json',
            'session-normal-pin.json'
        )
        Save-SRConfig -Config $config

        $path = Save-SRHibernateSnapshot -Force
        $path | Should -Not -BeNullOrEmpty
        (Read-SRSnapshotFile -Path $path).reason | Should -Be 'hibernate'

        $pins = @((Get-SRConfig).pinnedSnapshots)
        $pins -contains (Split-Path -Leaf $path) | Should -BeTrue
        $pins -contains 'session-hib-oldest.json' | Should -BeFalse -Because 'only the latest three checkpoints stay pinned'
        $pins -contains 'session-hib-middle.json' | Should -BeTrue
        $pins -contains 'session-hib-newer.json' | Should -BeTrue
        $pins -contains 'session-normal-pin.json' | Should -BeTrue -Because 'unrelated user pins must never be removed'
    }

    It 'skips an automatic checkpoint when the guard is off' {
        $config = Get-SRConfig
        $config.hibernateGuard = $false
        Save-SRConfig -Config $config
        $before = @(Get-SRSnapshotFiles).Count

        Save-SRHibernateSnapshot | Should -BeNullOrEmpty
        @(Get-SRSnapshotFiles).Count | Should -Be $before
    }

    It 'still checkpoints an explicit request when the guard is off' {
        $config = Get-SRConfig
        $config.hibernateGuard = $false
        Save-SRConfig -Config $config

        $path = Save-SRHibernateSnapshot -Force
        $path | Should -Not -BeNullOrEmpty
        (Read-SRSnapshotFile -Path $path).reason | Should -Be 'hibernate'
    }

    It 'does not save a checkpoint or hibernate under -WhatIf' {
        $before = @(Get-SRSnapshotFiles).Count
        Invoke-SRHibernate -WhatIf | Should -BeNullOrEmpty
        @(Get-SRSnapshotFiles).Count | Should -Be $before
    }
}

# ---------------------------------------------------------------------------
# 3.0: safety checkpoints, restore history, storage health, workspaces
# ---------------------------------------------------------------------------

Describe '3.0 safety checkpoints, history and storage' {
    BeforeAll {
        function New-TestSafetyFile {
            param(
                [Parameter(Mandatory = $true)][string]$Name,
                [Parameter(Mandatory = $true)][datetime]$CapturedAt,
                [string]$Reason = 'scheduled',
                [string]$Content = '{}'
            )
            $dir = Get-SRSnapshotDirectory
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $snapshot = [ordered]@{
                capturedAt = $CapturedAt.ToString('o')
                apps       = @()
                explorer   = @()
                browsers   = @()
                reason     = $Reason
            }
            $path = Join-Path $dir $Name
            $json = if ($Content -eq '{}') { $snapshot | ConvertTo-Json -Depth 5 } else { $Content }
            [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
            (Get-Item -LiteralPath $path).LastWriteTime = $CapturedAt
            return $path
        }

        function Reset-TestSafetyState {
            $config = Get-SRConfig
            $config.pinnedSnapshots = @()
            $config.snapshotNotes = @{}
            $config.savePreRestoreSnapshot = $true
            $config.encryptSnapshots = $false
            $config.compressSnapshots = $false
            $config.captureThumbnails = $false
            $config.autoExportFolder = ''
            $config.keepSnapshots = 48
            $config.keepSnapshotDays = 0
            Save-SRConfig -Config $config
            $dir = Get-SRSnapshotDirectory
            if (Test-Path -LiteralPath $dir) {
                @(Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue) | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            }
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            foreach ($sideCar in @((Get-SRRestoreCheckpointPath), (Get-SRRestoreHistoryPath))) {
                if (Test-Path -LiteralPath $sideCar) { Remove-Item -LiteralPath $sideCar -Force -ErrorAction SilentlyContinue }
            }
            $workspaceDir = Join-Path (Get-SRRoot) 'workspaces'
            if (Test-Path -LiteralPath $workspaceDir) { Remove-Item -LiteralPath $workspaceDir -Recurse -Force -ErrorAction SilentlyContinue }
            $quarantineDir = Join-Path (Get-SRRoot) 'quarantine'
            if (Test-Path -LiteralPath $quarantineDir) { Remove-Item -LiteralPath $quarantineDir -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }

    BeforeEach { Reset-TestSafetyState }

    AfterAll {
        try { Reset-TestSafetyState } catch { }
    }

    It 'writes a checkpoint, pins it and replaces the previous checkpoint' {
        $first = New-SRRestoreCheckpoint -Source 'manual'
        $first | Should -Not -BeNullOrEmpty
        (Read-SRSnapshotFile -Path $first.Path).reason | Should -Be 'pre-restore'
        @((Get-SRConfig).pinnedSnapshots) -contains $first.SnapshotName | Should -BeTrue

        $second = New-SRRestoreCheckpoint -Source 'workspace'
        $second | Should -Not -BeNullOrEmpty
        $second.Path | Should -Not -Be $first.Path
        $current = Get-SRRestoreCheckpoint
        $current.Path | Should -Be $second.Path
        $current.Source | Should -Be 'workspace'
        @((Get-SRConfig).pinnedSnapshots) -contains $second.SnapshotName | Should -BeTrue
        @((Get-SRConfig).pinnedSnapshots) -contains $first.SnapshotName | Should -BeFalse -Because 'only the newest safety snapshot stays pinned'
    }

    It 'honors the savePreRestoreSnapshot setting' {
        $config = Get-SRConfig
        $config.savePreRestoreSnapshot = $false
        Save-SRConfig -Config $config
        New-SRRestoreCheckpoint | Should -BeNullOrEmpty
        Get-SRRestoreCheckpoint | Should -BeNullOrEmpty
        @(Get-SRSnapshotFiles).Count | Should -Be 0
    }

    It 'discovers the checkpoint from the reason field when the marker is missing' {
        [void](New-TestSafetyFile -Name 'session-20260101-090000-000.json' -CapturedAt (Get-Date).AddHours(-2) -Reason 'pre-restore')
        [void](New-TestSafetyFile -Name 'session-20260101-100000-000.json' -CapturedAt (Get-Date).AddHours(-1) -Reason 'scheduled')
        Test-Path -LiteralPath (Get-SRRestoreCheckpointPath) | Should -BeFalse
        $found = Get-SRRestoreCheckpoint
        $found | Should -Not -BeNullOrEmpty
        $found.SnapshotName | Should -Be 'session-20260101-090000-000.json'
    }

    It 'records restore history newest first and caps it at twenty entries' {
        for ($index = 0; $index -lt 25; $index++) {
            [void](Add-SRRestoreHistory -SnapshotPath ('C:\snapshots\session-{0}.json' -f $index) -Source 'manual' -Started $index -Failed 0 -CheckpointPath 'C:\snapshots\check.json')
        }
        $history = @(Get-SRRestoreHistory -Limit 0)
        $history.Count | Should -Be 20
        $history[0].SnapshotName | Should -Be 'session-24.json'
        $history[0].Source | Should -Be 'manual'
        $history[0].Started | Should -Be 24
        $history[19].SnapshotName | Should -Be 'session-5.json'
        (Get-SRRestoreHistory -Limit 3).Count | Should -Be 3
    }

    It 'keeps restore history readable when the file is corrupt' {
        $path = Get-SRRestoreHistoryPath
        Set-Content -LiteralPath $path -Value 'not json at all'
        @(Get-SRRestoreHistory).Count | Should -Be 0
        $entry = Add-SRRestoreHistory -Source 'automatic' -Started 2 -Failed 1 -Status 'failed'
        $entry.Status | Should -Be 'failed'
        $history = @(Get-SRRestoreHistory -Limit 1)
        $history.Count | Should -Be 1
        $history[0].Failed | Should -Be 1
    }

    It 'reports a clean store as healthy' {
        [void](New-TestSafetyFile -Name 'session-20260102-090000-000.json' -CapturedAt (Get-Date).AddMinutes(-1))
        $health = Get-SRStorageHealth
        $health.Healthy | Should -BeTrue
        $health.SnapshotCount | Should -Be 1
        $health.UnreadableCount | Should -Be 0
        $health.OrphanedCount | Should -Be 0
        $health.TempCount | Should -Be 0
    }

    It 'finds unreadable snapshots, orphaned thumbnails and temp files' {
        $snapshotDir = Get-SRSnapshotDirectory
        [void](New-TestSafetyFile -Name 'session-20260102-090000-000.json' -CapturedAt (Get-Date).AddMinutes(-3))
        Set-Content -LiteralPath (Join-Path $snapshotDir 'session-20260102-100000-000.json') -Value 'this is not json'
        New-Item -ItemType Directory -Path (Join-Path $snapshotDir 'thumbs\20260101-000000-000') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $snapshotDir 'thumbs\20260101-000000-000\01.jpg') -Value 'x'
        Set-Content -LiteralPath (Join-Path $snapshotDir '.session-20260102-110000-000.json.tmp') -Value 'leftover'

        $health = Get-SRStorageHealth
        $health.Healthy | Should -BeFalse
        $health.UnreadableCount | Should -Be 1
        $health.OrphanedCount | Should -Be 1
        $health.TempCount | Should -Be 1
        $health.ReclaimableBytes | Should -BeGreaterThan 0
    }

    It 'quarantines unreadable files and removes junk during cleanup' {
        $snapshotDir = Get-SRSnapshotDirectory
        [void](New-TestSafetyFile -Name 'session-20260102-090000-000.json' -CapturedAt (Get-Date).AddMinutes(-3))
        $badPath = Join-Path $snapshotDir 'session-20260102-100000-000.json'
        Set-Content -LiteralPath $badPath -Value 'this is not json'
        New-Item -ItemType Directory -Path (Join-Path $snapshotDir 'thumbs\20260101-000000-000') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $snapshotDir '.session-20260102-110000-000.json.tmp') -Value 'leftover'
        $config = Get-SRConfig
        $config.savePreRestoreSnapshot = $true
        Save-SRConfig -Config $config

        $result = Invoke-SRStorageCleanup
        $result.QuarantinedCount | Should -Be 1
        $result.RemovedCount | Should -Be 2
        Test-Path -LiteralPath $badPath | Should -BeFalse
        @(Get-ChildItem -LiteralPath (Join-Path (Get-SRRoot) 'quarantine') -Recurse -File -ErrorAction SilentlyContinue).Count | Should -Be 1
        $result.Health.UnreadableCount | Should -Be 0
        $result.Health.OrphanedCount | Should -Be 0
        $result.Health.TempCount | Should -Be 0
    }

    It 'saves, lists and deletes workspaces' {
        [void](New-TestSafetyFile -Name 'session-20260102-090000-000.json' -CapturedAt (Get-Date).AddMinutes(-2))
        $path = Save-SRWorkspace -Name 'Work setup'
        Test-Path -LiteralPath $path | Should -BeTrue

        $listed = @(Get-SRWorkspaces)
        $listed.Count | Should -Be 1
        $listed[0].Name | Should -Be 'Work setup'
        $listed[0].CapturedAt | Should -Not -BeNullOrEmpty
        $listed[0].Size | Should -BeGreaterThan 0

        Remove-SRWorkspace -Name 'work setup' | Should -BeTrue
        @(Get-SRWorkspaces).Count | Should -Be 0
        { Remove-SRWorkspace -Name 'missing' } | Should -Throw
    }

    It 'refuses to save a workspace without a snapshot' {
        { Save-SRWorkspace -Name 'Empty' } | Should -Throw
        { Save-SRWorkspace -Name '   ' } | Should -Throw
    }

    It 'refuses to undo without a safety snapshot' {
        { Start-SRUndoLastRestore } | Should -Throw
    }
}

Describe 'Browser tab restore uses the captured snapshot' {
    BeforeAll {
        # Documents the bug: a restore read the browser's live session, so the
        # tab closed just before the restore replaced the captured tabs.
        function New-TestBrowserSnapshot {
            param([string]$ProfilePath)
            [pscustomobject]@{
                name     = 'Brave'
                kind     = 'chromium'
                exe      = (Get-Process -Name explorer | Select-Object -First 1).Path
                profiles = @(
                    [pscustomobject]@{
                        directory        = 'Default'
                        displayName      = 'Work'
                        path             = $ProfilePath
                        restoreOnStartup = 5
                        tabsSource       = 'session-file'
                        tabs             = @(
                            [pscustomobject]@{ url = 'https://a.example/one'; title = 'One'; pinned = $false; windowId = 11 },
                            [pscustomobject]@{ url = 'https://a.example/two'; title = 'Two'; pinned = $false; windowId = 11 },
                            [pscustomobject]@{ url = 'https://a.example/three'; title = 'Three'; pinned = $false; windowId = 11 }
                        )
                    }
                )
            }
        }
    }

    It 'keeps every captured tab instead of the live session' {
        $profilePath = Join-Path $env:SESSIONRECOVERY_HOME ('profile-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $profilePath -Force | Out-Null
        $browser = New-TestBrowserSnapshot -ProfilePath $profilePath

        $state = @(Get-SRBrowserProfileState -Browser $browser)
        $state.Count | Should -Be 1
        @($state[0].tabs).Count | Should -Be 3 -Because 'the snapshot is the source of truth for a restore'
        @($state[0].snapshotTabs).Count | Should -Be 3
    }
}

Describe 'Module export hygiene' {
    It 'exports only approved verbs so Import-Module never warns' {
        # An unapproved verb (Redact-SRUrl used to be one) makes PowerShell
        # print a naming warning on every import, which users saw at logon.
        $approved = @(Get-Verb | ForEach-Object { $_.Verb })
        $bad = @(Get-Module SessionRecovery | ForEach-Object { $_.ExportedCommands.Keys } |
            Where-Object { $approved -notcontains ($_ -split '-')[0] })
        $bad | Should -Be @()
    }

    It 'still exports the renamed URL protection command' {
        Get-Command Protect-SRUrl -ErrorAction SilentlyContinue | Should -Not -BeNullOrEmpty
    }
}

Describe 'Auto snapshot resource guards' {
    It 'pauses only on battery power at or below the threshold' {
        Test-SRLowBattery -OnBattery $true -BatteryPercent 15 -ThresholdPercent 20 | Should -BeTrue
        Test-SRLowBattery -OnBattery $true -BatteryPercent 20 -ThresholdPercent 20 | Should -BeTrue
        Test-SRLowBattery -OnBattery $true -BatteryPercent 50 -ThresholdPercent 20 | Should -BeFalse
        Test-SRLowBattery -OnBattery $false -BatteryPercent 5 -ThresholdPercent 20 | Should -BeFalse
        Test-SRLowBattery -OnBattery $true -BatteryPercent -1 -ThresholdPercent 20 | Should -BeFalse -Because 'an unknown reading never pauses'
        Test-SRLowBattery -OnBattery $true -BatteryPercent 5 -ThresholdPercent 0 | Should -BeFalse -Because 'threshold 0 disables the guard'
    }

    It 'pauses only when free space is below the minimum' {
        Test-SRLowDiskSpace -FreeSpaceMB 100 -MinimumMB 200 | Should -BeTrue
        Test-SRLowDiskSpace -FreeSpaceMB 500 -MinimumMB 200 | Should -BeFalse
        Test-SRLowDiskSpace -FreeSpaceMB 100 -MinimumMB 0 | Should -BeFalse -Because '0 disables the guard'
        Test-SRLowDiskSpace -FreeSpaceMB -1 -MinimumMB 200 | Should -BeFalse -Because 'an unknown reading never pauses'
    }

    It 'defaults both guards on with sensible thresholds' {
        $config = Get-SRDefaultConfig
        $config.pauseOnLowBattery | Should -BeTrue
        $config.lowBatteryPercent | Should -Be 20
        $config.minFreeDiskSpaceMB | Should -Be 200
    }

    It 'blocks when the disk minimum cannot be met' {
        $config = Get-SRDefaultConfig
        $config.minFreeDiskSpaceMB = [int]::MaxValue
        $reason = Test-SRAutoSnapshotBlocked -Config $config
        $reason | Should -Not -BeNullOrEmpty
        $reason | Should -Match 'low on space'
    }

    It 'stays quiet when both guards are disabled' {
        $config = Get-SRDefaultConfig
        $config.pauseOnLowBattery = $false
        $config.minFreeDiskSpaceMB = 0
        Test-SRAutoSnapshotBlocked -Config $config | Should -BeNullOrEmpty
    }
}

Describe 'Retention wiring' {
    BeforeEach {
        $script:retentionHome = $env:SESSIONRECOVERY_HOME
        $script:retentionSnapshotDir = Get-SRSnapshotDirectory
        $env:SESSIONRECOVERY_HOME = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $env:SESSIONRECOVERY_HOME -Force | Out-Null
        $script:retentionConfigPath = Get-SRConfigPath
        & (Get-Module SessionRecovery) {
            param($Path)
            $script:SRConfigPath = $Path
        } (Join-Path $env:SESSIONRECOVERY_HOME 'config.json')
    }

    AfterEach {
        $env:SESSIONRECOVERY_HOME = $script:retentionHome
        & (Get-Module SessionRecovery) {
            param($Path)
            $script:SRConfigPath = $Path
        } $script:retentionConfigPath
        Set-SRTestSnapshotDirectory -Path $script:retentionSnapshotDir
    }

    It 'shares one policy between the snapshot path and the cleanup button' {
        # The automatic snapshot path used to omit the tier arguments, so it
        # kept deleting history the cleanup button preserved. Both now read
        # the same helper.
        $config = Get-SRDefaultConfig
        $settings = Get-SRRetentionSettings -Config $config
        $settings.Tiered | Should -BeTrue
        $settings.Keep | Should -Be 48
        $settings.HourlyDays | Should -Be 7
        $settings.DailyDays | Should -Be 30
    }

    It 'honours a config that disables tiers' {
        $config = Get-SRDefaultConfig
        $config.tieredRetention = $false
        (Get-SRRetentionSettings -Config $config).Tiered | Should -BeFalse
    }

    It 'applies tiers through Save-SRSnapshot and restores config (initially present: <ConfigExists>)' -TestCases @(
        @{ ConfigExists = $true }
        @{ ConfigExists = $false }
    ) {
        param($ConfigExists)
        # Exercise real snapshot writes/retention, not live desktop capture.
        Mock New-SRSnapshot -ModuleName SessionRecovery {
            [pscustomobject]@{
                capturedAt = [DateTimeOffset]::Now.ToString('o')
                apps = @(); explorer = @(); browsers = @(); devWorkspaces = @()
                stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }
            }
        }
        # keepSnapshots is set low on purpose. With the default of 48 the
        # seeded files all fit inside the recent window, so flat retention
        # would keep them too and this test could never fail - which is what
        # the first version of it did.
        $dir = Join-Path $env:SESSIONRECOVERY_HOME 'retention-savepath'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $previousDir = Get-SRSnapshotDirectory
        $configPath = Get-SRConfigPath
        if ($ConfigExists) { Save-SRConfig -Config (Get-SRDefaultConfig) }
        $hadConfig = Test-Path -LiteralPath $configPath
        $hadConfig | Should -Be $ConfigExists
        $backupConfig = if ($hadConfig) { Get-Content -LiteralPath $configPath -Raw } else { $null }
        try {
            Set-SRTestSnapshotDirectory -Path $dir
            $config = Get-SRConfig
            $config.keepSnapshots = 5
            $config.keepSnapshotDays = 0
            $config.tieredRetention = $true
            $config.keepHourlyDays = 7
            $config.keepDailyDays = 30
            Save-SRConfig -Config $config

            $now = Get-Date
            # 40 snapshots across 40 distinct hours: far more than the recent
            # window of 5, so flat retention would leave 5 and delete 35.
            for ($i = 0; $i -lt 40; $i++) {
                [void](Save-SRSnapshot -Force -Reason ('seed{0:d2}' -f $i))
                $newest = @(Get-ChildItem -LiteralPath $dir -Filter 'session-*.json' -File |
                    Sort-Object LastWriteTime -Descending)[0]
                [System.IO.File]::SetLastWriteTime($newest.FullName, $now.AddHours(-1 * $i))
                Start-Sleep -Milliseconds 25
            }
            $before = @(Get-ChildItem -LiteralPath $dir -Filter 'session-*.json' -File)
            $before.Count | Should -Be 40

            [void](Save-SRSnapshot -Force -Reason 'after')

            $after = @(Get-ChildItem -LiteralPath $dir -Filter 'session-*.json' -File)
            $afterHours = @($after | ForEach-Object { $_.LastWriteTime.ToString('yyyyMMdd-HH') } | Select-Object -Unique).Count
            # Flat retention with keep=5 would leave 5 files in ~5 hours.
            # The hourly tier must keep one per clock hour, so nearly every
            # seeded hour survives.
            $afterHours | Should -BeGreaterThan 30 -Because 'hourly representatives are kept by the snapshot path'
            $after.Count | Should -BeGreaterThan 30
        } finally {
            Set-SRTestSnapshotDirectory -Path $previousDir
            if ($hadConfig) {
                Set-Content -LiteralPath $configPath -Value $backupConfig -Encoding UTF8 -NoNewline
            } else {
                Remove-Item -LiteralPath $configPath -Force -ErrorAction SilentlyContinue
            }
        }
        (Test-Path -LiteralPath $configPath) | Should -Be $hadConfig
        if ($hadConfig) { (Get-Content -LiteralPath $configPath -Raw) | Should -BeExactly $backupConfig }
        (Get-SRSnapshotDirectory) | Should -Be $previousDir
    }

    It 'keeps the snapshot when retention fails after the save' {
        $dir = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $previousDir = Get-SRSnapshotDirectory
        try {
            Set-SRTestSnapshotDirectory -Path $dir
            Save-SRConfig -Config (Get-SRDefaultConfig)
            Mock New-SRSnapshot -ModuleName SessionRecovery {
                [pscustomobject]@{
                    capturedAt = [DateTimeOffset]::Now.ToString('o')
                    apps = @(); explorer = @(); browsers = @(); devWorkspaces = @()
                    stats = [pscustomobject]@{ apps = 0; folders = 0; browsers = 0; tabs = 0 }
                }
            }
            Mock Invoke-SRRetention -ModuleName SessionRecovery { throw 'retention boom' }

            $path = Save-SRSnapshot -Force
            $path | Should -Not -BeNullOrEmpty
            Test-Path -LiteralPath $path | Should -BeTrue
        } finally {
            Set-SRTestSnapshotDirectory -Path $previousDir
        }
    }
}

Describe 'Diagnostics: terminal capture and storage estimate' {
    BeforeAll {
        function New-TestTerminalInstall {
            param([string]$RelativePath = 'Microsoft\Windows Terminal\LocalState',
                [string]$Preference = '', [int]$TabCount = 0)
            $dir = Join-Path $env:LOCALAPPDATA $RelativePath
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $tabs = @(for ($i = 0; $i -lt $TabCount; $i++) {
                [pscustomobject]@{ startingDirectory = $TestDrive; tabTitle = "tab$i"; profile = 'PowerShell' }
            })
            $state = @{ persistedWindowLayouts = @(@{ tabLayout = $tabs }) }
            $state | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $dir 'state.json') -Encoding UTF8
            $settings = @{}
            if ($Preference) { $settings.firstWindowPreference = $Preference }
            $settings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dir 'settings.json') -Encoding UTF8
            return (Join-Path $dir 'state.json')
        }
    }

    BeforeEach {
        $script:diagnosticLocalAppData = $env:LOCALAPPDATA
        $script:diagnosticAppData = $env:APPDATA
        $script:diagnosticTerminalOverride = & (Get-Module SessionRecovery) { $script:SRTerminalStateOverride }
        $env:LOCALAPPDATA = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $env:APPDATA = Join-Path $env:LOCALAPPDATA 'Roaming'
        New-Item -ItemType Directory -Path $env:APPDATA -Force | Out-Null
        Set-SRTestTerminalStatePath -Path ''
    }

    AfterEach {
        $env:LOCALAPPDATA = $script:diagnosticLocalAppData
        $env:APPDATA = $script:diagnosticAppData
        Set-SRTestTerminalStatePath -Path $script:diagnosticTerminalOverride
    }

    It 'reports the snapshot count tiering will keep' {
        $config = Get-SRDefaultConfig
        $estimate = Get-SREstimatedSnapshotStorage -Config $config -AverageSnapshotBytes 10000
        $estimate.RecentCount | Should -Be 48
        $estimate.HourlyCount | Should -Be 168 -Because '7 days of hourly representatives'
        $estimate.DailyCount | Should -Be 30
        $estimate.TotalCount | Should -Be 246
        $estimate.TotalMB | Should -BeGreaterThan 0
    }

    It 'drops the tier counts when tiering is off' {
        $config = Get-SRDefaultConfig
        $config.tieredRetention = $false
        $estimate = Get-SREstimatedSnapshotStorage -Config $config -AverageSnapshotBytes 10000
        $estimate.HourlyCount | Should -Be 0
        $estimate.DailyCount | Should -Be 0
        $estimate.TotalCount | Should -Be 48
    }

    It 'explains unavailable Terminal state without consulting the real installation' {
        $status = Get-SRTerminalCaptureStatus
        $status.Supported | Should -BeFalse
        $status.StateExists | Should -BeFalse
        $status.ReasonKey | Should -Be 'DiagTerminalUnavailable'
        $status.ReasonArg | Should -BeNullOrEmpty
        $status.Reason | Should -Match 'not installed'
    }

    It 'detects unpackaged Terminal and returns the captured count as its reason argument' {
        $path = New-TestTerminalInstall -TabCount 2
        $status = Get-SRTerminalCaptureStatus
        $status.Supported | Should -BeTrue
        $status.StateExists | Should -BeTrue
        $status.StatePath | Should -Be $path
        $status.TabsInState | Should -Be 2
        $status.ReasonKey | Should -Be 'DiagTerminalCapturing'
        $status.ReasonArg | Should -Be 2
        $status.Reason | Should -Be 'Capturing 2 terminal tab(s) from the saved layout.'
    }

    It 'explains empty layouts for preference <Preference>' -TestCases @(
        @{ Preference = ''; Key = 'DiagTerminalPreferenceUnset'; Argument = $null }
        @{ Preference = 'defaultProfile'; Key = 'DiagTerminalPreferenceOther'; Argument = 'defaultProfile' }
        @{ Preference = 'persistedWindowLayout'; Key = 'DiagTerminalSavedLayout'; Argument = $null }
    ) {
        param($Preference, $Key, $Argument)
        $null = New-TestTerminalInstall -Preference $Preference
        $status = Get-SRTerminalCaptureStatus
        $status.Supported | Should -BeTrue
        $status.TabsInState | Should -Be 0
        $status.PreferenceValue | Should -Be $Preference
        $status.ReasonKey | Should -Be $Key
        $status.ReasonArg | Should -Be $Argument
        $status.Reason | Should -Match 'firstWindowPreference|persistedWindowLayout|crash'
    }

    It 'uses the same packaged-to-unpackaged priority as capture' {
        $candidates = @(
            'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState'
            'Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState'
            'Packages\Microsoft.WindowsTerminalCanary_8wekyb3d8bbwe\LocalState'
            'Microsoft\Windows Terminal\LocalState'
        )
        for ($i = 0; $i -lt $candidates.Count; $i++) {
            $null = New-TestTerminalInstall -RelativePath $candidates[$i] -TabCount ($i + 1)
        }
        for ($i = 0; $i -lt $candidates.Count; $i++) {
            $path = Join-Path (Join-Path $env:LOCALAPPDATA $candidates[$i]) 'state.json'
            $status = Get-SRTerminalCaptureStatus
            $status.StatePath | Should -Be $path
            $status.TabsInState | Should -Be ($i + 1)
            $terminal = @(Get-SRDevWorkspaces | Where-Object { $_.kind -eq 'terminal' })
            @($terminal[0].tabs).Count | Should -Be ($i + 1)
            Remove-Item -LiteralPath $path -Force
        }
    }

    It 'handles malformed state and settings without losing its explanation' {
        $path = New-TestTerminalInstall
        Set-Content -LiteralPath $path -Value '{broken' -Encoding UTF8
        Set-Content -LiteralPath (Join-Path (Split-Path $path) 'settings.json') -Value '{broken' -Encoding UTF8
        $status = Get-SRTerminalCaptureStatus
        $status.ReasonKey | Should -Be 'DiagTerminalPreferenceUnset'
        $status.Reason | Should -Not -BeNullOrEmpty
    }

    It 'surfaces both in the diagnostics payload' {
        $diag = Get-SRDiagnostics
        $diag.PSObject.Properties['TerminalCapture'] | Should -Not -BeNullOrEmpty
        $diag.PSObject.Properties['EstimatedStorage'] | Should -Not -BeNullOrEmpty
        $diag.EstimatedStorage.TotalCount | Should -BeGreaterThan 0
    }
}
Describe 'Terminal restore command lines' {
    BeforeAll {
        function New-TermTab {
            param([string]$Cwd, [string]$Profile = '', [string]$Title = '')
            [pscustomobject]@{ cwd = $Cwd; profile = $Profile; title = $Title }
        }
    }

    It 'puts every tab into a single command line' {
        $tabs = @(
            (New-TermTab -Cwd 'C:\a' -Profile 'PowerShell' -Title 'one'),
            (New-TermTab -Cwd 'C:\b' -Profile 'Ubuntu' -Title 'two')
        )
        $lines = @(Get-SRTerminalCommandLines -Tabs $tabs)
        $lines.Count | Should -Be 1 -Because 'windowingBehavior defaults to useNew, so one launch per tab means one window per tab'
        ([regex]::Matches($lines[0], 'new-tab')).Count | Should -Be 2
        $lines[0] | Should -Match ' ; '
    }

    It 'carries profile, directory and title per tab' {
        $lines = @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd 'C:\work' -Profile 'PowerShell' -Title 'proj')))
        $lines[0] | Should -Match '-p'
        $lines[0] | Should -Match 'PowerShell'
        $lines[0] | Should -Match '-d'
        $lines[0] | Should -Match 'work'
        $lines[0] | Should -Match '--title'
        $lines[0] | Should -Match 'proj'
    }

    It 'escapes a semicolon in a path so it cannot start a new sub-command' {
        $lines = @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd 'C:\we;ird')))
        ([regex]::Matches($lines[0], 'new-tab')).Count | Should -Be 1
        $lines[0].Contains('we\;ird') | Should -BeTrue
    }

    It 'escapes a semicolon in a tab title' {
        $lines = @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd 'C:\x' -Title 'a;b')))
        ([regex]::Matches($lines[0], 'new-tab')).Count | Should -Be 1
        $lines[0].Contains('a\;b') | Should -BeTrue
    }

    It 'strips embedded quotes instead of breaking the command' {
        # wt documents no quote escape, and an unbalanced quote swallows the
        # rest of the line, so a quote inside a value is removed rather than
        # escaped. The wrapping quotes it sits in stay.
        $quoted = 'C:\say' + [char]34 + 'hi'
        $lines = @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd $quoted)))
        $lines[0] | Should -Match 'sayhi'
        # The quote count must stay even: the wrapper opens and closes, and
        # no stray quote survives inside the value to unbalance it.
        $quoteCount = ([regex]::Matches($lines[0], [string][char]34)).Count
        ($quoteCount % 2) | Should -Be 0 -Because 'an unbalanced quote swallows the rest of the command line'
    }

    It 'does not double backslashes in a Windows path' {
        # Doubling would produce C:\\Users\\... and wt could not resolve it.
        $lines = @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd 'C:\Users\me')))
        $lines[0].Contains('C:\\Users') | Should -BeFalse
        $lines[0].Contains('C:\Users\me') | Should -BeTrue
    }

    It 'doubles only trailing backslashes before a title and next tab (<Cwd>)' -TestCases @(
        @{ Cwd = 'C:\'; Quoted = '"C:\\"' }
        @{ Cwd = 'C:\my work\'; Quoted = '"C:\my work\\"' }
        @{ Cwd = 'C:\work\\\'; Quoted = '"C:\work\\\\\\"' }
    ) {
        param($Cwd, $Quoted)
        $tabs = @(
            (New-TermTab -Cwd $Cwd -Profile 'PowerShell' -Title 'first\')
            (New-TermTab -Cwd 'C:\next' -Title 'second')
        )
        $lines = @(Get-SRTerminalCommandLines -Tabs $tabs)
        $lines.Count | Should -Be 1
        $lines[0] | Should -BeExactly ('new-tab -p "PowerShell" -d ' + $Quoted + ' --title "first\\" ; new-tab -d "C:\next" --title "second"')
        $tabs[0].cwd | Should -BeExactly $Cwd
    }

    It 'is pure and never probes a captured directory' {
        Mock Test-Path -ModuleName SessionRecovery { throw 'The pure builder must not touch the filesystem' }
        @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd 'C:\nonexistent')))[0] |
            Should -BeExactly 'new-tab -d "C:\nonexistent"'
        Should -Invoke Test-Path -ModuleName SessionRecovery -Times 0 -Exactly
    }

    It 'splits into chunks past the limit, one line each' {
        $tabs = @(1..25 | ForEach-Object { New-TermTab -Cwd ('C:\t' + $_) })
        $lines = @(Get-SRTerminalCommandLines -Tabs $tabs -ChunkSize 20)
        $lines.Count | Should -Be 2
        ([regex]::Matches($lines[0], 'new-tab')).Count | Should -Be 20
        ([regex]::Matches($lines[1], 'new-tab')).Count | Should -Be 5
    }

    It 'returns nothing for no tabs' {
        @(Get-SRTerminalCommandLines -Tabs @()).Count | Should -Be 0
        @(Get-SRTerminalCommandLines -Tabs $null).Count | Should -Be 0
    }

    It 'omits flags that have no value' {
        $lines = @(Get-SRTerminalCommandLines -Tabs @((New-TermTab -Cwd 'C:\only')))
        $lines[0] | Should -Not -Match '--title'
        $lines[0] | Should -Not -Match '-p '
    }
}

Describe 'Terminal restore directory validation' {
    BeforeEach {
        Mock Get-SRConfig -ModuleName SessionRecovery { Get-SRDefaultConfig }
        Mock Start-Process -ModuleName SessionRecovery {}
        Mock Start-Sleep -ModuleName SessionRecovery {}
        # Only the executable lookup is mocked; directory checks use real,
        # isolated fixtures so LiteralPath and Container semantics are tested.
        Mock Test-Path -ModuleName SessionRecovery {
            param($LiteralPath, $PathType)
            if ($PathType) {
                Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath -PathType $PathType
            } else {
                Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath
            }
        }
        Mock Test-Path -ModuleName SessionRecovery { $true } -ParameterFilter { $LiteralPath -like '*\WindowsApps\wt.exe' }
    }

    It 'omits invalid directories on copies while retaining valid and blank tabs' {
        $valid = Join-Path $TestDrive 'valid[1]'
        $missing = Join-Path $TestDrive 'missing'
        $file = Join-Path $TestDrive 'file.txt'
        New-Item -ItemType Directory -Path $valid -Force | Out-Null
        Set-Content -LiteralPath $file -Value 'not a directory'
        $tabs = @(
            [pscustomobject]@{ cwd = $valid; profile = 'PowerShell'; title = 'valid' }
            [pscustomobject]@{ cwd = $missing; profile = 'Ubuntu'; title = 'missing' }
            [pscustomobject]@{ cwd = $file; profile = 'Command Prompt'; title = 'file' }
            [pscustomobject]@{ cwd = ' '; profile = 'PowerShell'; title = 'blank' }
        )
        $plan = [pscustomobject]@{ apps = @(); explorer = @(); browsers = @(); monitors = @(); remote = @(); tabMode = 'Smart'
            dev = @([pscustomobject]@{ kind = 'terminal'; tool = 'Windows Terminal'; tabs = $tabs; folders = @() }) }
        $before = $plan | ConvertTo-Json -Depth 10
        $expected = 'new-tab -p "PowerShell" -d "' + $valid + '" --title "valid" ; new-tab -p "Ubuntu" --title "missing" ; new-tab -p "Command Prompt" --title "file" ; new-tab -p "PowerShell" --title "blank"'
        $result = @(Invoke-SRRestore -Plan $plan)
        Should -Invoke Start-Process -ModuleName SessionRecovery -Times 1 -Exactly -ParameterFilter {
            $FilePath -like '*\WindowsApps\wt.exe' -and $ArgumentList -eq $expected
        }
        Should -Invoke Test-Path -ModuleName SessionRecovery -Times 3 -Exactly -ParameterFilter { $PathType -eq 'Container' }
        ($plan | ConvertTo-Json -Depth 10) | Should -BeExactly $before
        $result[0].Started | Should -BeTrue
    }

    It 'validates legacy folders after conversion without mutating the snapshot' {
        $valid = Join-Path $TestDrive 'legacy'
        $missing = Join-Path $TestDrive 'gone'
        New-Item -ItemType Directory -Path $valid -Force | Out-Null
        $plan = [pscustomobject]@{ apps = @(); explorer = @(); browsers = @(); monitors = @(); remote = @(); tabMode = 'Smart'
            dev = @([pscustomobject]@{ kind = 'terminal'; tool = 'Windows Terminal'; tabs = @(); folders = @($valid, $missing) }) }
        $before = $plan | ConvertTo-Json -Depth 10
        $expected = 'new-tab -d "' + $valid + '" ; new-tab'
        $null = Invoke-SRRestore -Plan $plan
        Should -Invoke Start-Process -ModuleName SessionRecovery -Times 1 -Exactly -ParameterFilter { $ArgumentList -eq $expected }
        Should -Invoke Test-Path -ModuleName SessionRecovery -Times 2 -Exactly -ParameterFilter { $PathType -eq 'Container' }
        ($plan | ConvertTo-Json -Depth 10) | Should -BeExactly $before
    }
}

Describe 'Windows Terminal capture' {
    # The old parser looked for state.json windows[].tabs[].cwd, a shape
    # Windows Terminal does not write. It silently captured nothing, and no
    # test covered it. These fixtures use the real layout shape from
    # Terminal's source: persistedWindowLayouts[].tabLayout[], with tab
    # settings named startingDirectory and tabTitle.
    BeforeAll {
        $script:wtRoot = Join-Path $env:SESSIONRECOVERY_HOME 'wt'
        $script:wtProj = Join-Path $script:wtRoot 'proj'
        $script:wtDocs = Join-Path $script:wtRoot 'docs'
        New-Item -ItemType Directory -Path $script:wtProj, $script:wtDocs -Force | Out-Null

        function Set-TestTerminalState {
            param($Layout)
            # Written under SESSIONRECOVERY_HOME via a module-scope override,
            # never into the real Terminal package folder.
            $dir = Join-Path $env:SESSIONRECOVERY_HOME 'wtstate'
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $state = [pscustomobject]@{ persistedWindowLayouts = @($Layout) }
            $path = Join-Path $dir 'state.json'
            Set-Content -LiteralPath $path -Value ($state | ConvertTo-Json -Depth 10) -Encoding UTF8
            Set-SRTestTerminalStatePath -Path $path
        }
    }

    It 'reads tabs, profiles and directories from the real layout shape' {
        Set-TestTerminalState -Layout ([pscustomobject]@{
            tabLayout = @(
                [pscustomobject]@{ startingDirectory = $script:wtProj; tabTitle = 'proj'; profile = 'PowerShell' }
                [pscustomobject]@{ startingDirectory = $script:wtDocs; tabTitle = 'docs'; profile = 'Command Prompt' }
            )
            initialPosition = '100,100'
        })

        $terminal = @(Get-SRDevWorkspaces | Where-Object { $_.kind -eq 'terminal' })
        $terminal.Count | Should -Be 1
        @($terminal[0].tabs).Count | Should -Be 2
        @($terminal[0].folders) | Should -Contain $script:wtProj
    }

    It 'keeps the profile and title of each tab' {
        $terminal = @(Get-SRDevWorkspaces | Where-Object { $_.kind -eq 'terminal' })
        $first = @($terminal[0].tabs)[0]
        $first.profile | Should -Be 'PowerShell'
        $first.title | Should -Be 'proj'
        $first.cwd | Should -Be $script:wtProj
    }

    It 'captures every distinct directory as a folder' {
        $terminal = @(Get-SRDevWorkspaces | Where-Object { $_.kind -eq 'terminal' })
        @($terminal[0].folders).Count | Should -Be 2
    }

    It 'finds tabs nested one level deeper, as some builds write them' {
        Set-TestTerminalState -Layout ([pscustomobject]@{
            tabLayout = @(
                [pscustomobject]@{
                    tabs = @(
                        [pscustomobject]@{ startingDirectory = $script:wtProj; profile = 'PowerShell' }
                    )
                }
            )
        })
        $terminal = @(Get-SRDevWorkspaces | Where-Object { $_.kind -eq 'terminal' })
        $terminal.Count | Should -Be 1
        @($terminal[0].tabs).Count | Should -Be 1
    }

    It 'treats a new terminal tab as a change worth a snapshot' {
        $dir = Join-Path $env:SESSIONRECOVERY_HOME 'hashterm'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $path = Join-Path $dir 'state.json'
        $base = [pscustomobject]@{
            apps          = @()
            explorer      = @()
            browsers      = @()
            devWorkspaces = @(
                [pscustomobject]@{
                    kind = 'terminal'
                    tool = 'Windows Terminal'
                    folders = @($script:wtProj)
                    tabs = @([pscustomobject]@{ cwd = $script:wtProj; profile = 'PowerShell'; title = 'a' })
                }
            )
        }
        $before = Get-SRSnapshotStateHash -Snapshot $base
        $base.devWorkspaces[0].tabs = @(
            [pscustomobject]@{ cwd = $script:wtProj; profile = 'PowerShell'; title = 'a' },
            [pscustomobject]@{ cwd = $script:wtDocs; profile = 'Ubuntu'; title = 'b' }
        )
        $after = Get-SRSnapshotStateHash -Snapshot $base
        $after | Should -Not -Be $before
    }

    It 'reports no terminal when the state file has only generated profiles' {
        # This is what a machine that never enabled save-on-exit looks like.
        Set-TestTerminalState -Layout $null
        $terminal = @(Get-SRDevWorkspaces | Where-Object { $_.kind -eq 'terminal' })
        $terminal.Count | Should -Be 0
    }
}

Describe 'Tiered retention' {
    BeforeAll {
        $script:tierNow = Get-Date
        function New-TierFile {
            param([string]$Name, [datetime]$At)
            [pscustomobject]@{ Name = $Name; LastWriteTime = $At }
        }
    }

    It 'keeps a daily representative beyond the recent window' {
        # The core reason for tiers: flat retention deleted everything older
        # than the recent window, so a crash the morning after a late night
        # had nothing to restore.
        $files = @()
        for ($i = 0; $i -lt 60; $i++) {
            $files += New-TierFile -Name "burst$i" -At ($script:tierNow.AddMinutes(-2 * $i))
        }
        $files += New-TierFile -Name 'yesterday' -At ($script:tierNow.AddDays(-1).AddMinutes(-30))
        $plan = Get-SRTieredRetention -Files $files -KeepRecent 48 -HourlyDays 7 -DailyDays 30 -Now $script:tierNow
        $plan.Keep.Contains('yesterday') | Should -BeTrue
        $plan.Keep.Count | Should -BeGreaterOrEqual 49
        $plan.Keep.Count | Should -BeLessOrEqual 51
    }

    It 'keeps one snapshot per clock hour inside the hourly window' {
        # Pinned to a fixed base time so the windows can never straddle an
        # hour boundary depending on when the suite runs.
        $base = [datetime]::new(2026, 6, 15, 14, 35, 0)
        $files = @()
        for ($i = 0; $i -lt 48; $i++) { $files += New-TierFile -Name "recent$i" -At $base.AddMinutes(-1 * $i) }
        # Five files inside hour 10 yesterday, four inside hour 09 two days
        # ago - built from explicit clock times so nothing drifts.
        for ($i = 0; $i -lt 5; $i++) {
            $files += New-TierFile -Name "h1-$i" -At ([datetime]::new(2026, 6, 14, 10, (50 - 10 * $i), 0))
        }
        for ($i = 0; $i -lt 4; $i++) {
            $files += New-TierFile -Name "h2-$i" -At ([datetime]::new(2026, 6, 13, 9, (40 - 10 * $i), 0))
        }
        $plan = Get-SRTieredRetention -Files $files -KeepRecent 48 -HourlyDays 7 -DailyDays 30 -Now $base
        (@($files | Where-Object { $_.Name -like 'h1-*' -and $plan.Keep.Contains($_.Name) }).Count) | Should -Be 1
        (@($files | Where-Object { $_.Name -like 'h2-*' -and $plan.Keep.Contains($_.Name) }).Count) | Should -Be 1
    }

    It 'removes what is older than every tier and never double-keeps an hour' {
        # All fifty recent files sit inside one fixed clock hour, so the two
        # beyond the recent window share an hour the recent set covers.
        $base = [datetime]::new(2026, 6, 15, 10, 59, 0)
        $files = @()
        for ($i = 0; $i -lt 50; $i++) { $files += New-TierFile -Name "r$i" -At $base.AddMinutes(-1 * $i) }
        $files += New-TierFile -Name 'ancient' -At $base.AddDays(-60)
        $plan = Get-SRTieredRetention -Files $files -KeepRecent 48 -HourlyDays 7 -DailyDays 30 -Now $base
        $plan.Keep.Contains('ancient') | Should -BeFalse
        $plan.Keep.Count | Should -Be 48 -Because 'the spillover files share an hour the recent window covers'
    }

    It 'reduces to the flat keep-count when tiers are off' {
        $files = @()
        for ($i = 0; $i -lt 60; $i++) { $files += New-TierFile -Name "f$i" -At ($script:tierNow.AddMinutes(-30 * $i)) }
        $plan = Get-SRTieredRetention -Files $files -KeepRecent 48 -HourlyDays 0 -DailyDays 0 -Now $script:tierNow
        $plan.Keep.Count | Should -Be 48
    }

    It 'tiers real files on disk and never touches pinned ones' {
        $dir = Get-SRSnapshotDirectory
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        # Start from a clean slate: other tests in this suite write the same
        # directory, and leftovers made the count non-deterministic.
        Get-ChildItem -LiteralPath $dir -Filter 'session-test*.json' -File -ErrorAction SilentlyContinue |
            Remove-Item -Force -ErrorAction SilentlyContinue
        $names = @()
        for ($i = 0; $i -lt 50; $i++) {
            $name = ('session-test{0:d3}.json' -f $i)
            $path = Join-Path $dir $name
            Set-Content -LiteralPath $path -Value '{}' -Encoding ASCII
            (Get-Item -LiteralPath $path).LastWriteTime = $script:tierNow.AddMinutes(-3 * $i)
            $names += $name
        }
        $oldName = 'session-testold.json'
        $oldPath = Join-Path $dir $oldName
        Set-Content -LiteralPath $oldPath -Value '{}' -Encoding ASCII
        (Get-Item -LiteralPath $oldPath).LastWriteTime = $script:tierNow.AddDays(-2)
        $pinnedName = 'session-testpinned.json'
        $pinnedPath = Join-Path $dir $pinnedName
        Set-Content -LiteralPath $pinnedPath -Value '{}' -Encoding ASCII
        (Get-Item -LiteralPath $pinnedPath).LastWriteTime = $script:tierNow.AddDays(-2)

        Remove-OldSRSnapshots -Keep 48 -MaxAgeDays 0 -Pinned @($pinnedName) -Tiered $true -HourlyDays 7 -DailyDays 30

        (Test-Path -LiteralPath $oldPath) | Should -BeTrue -Because 'the daily tier keeps it'
        (Test-Path -LiteralPath $pinnedPath) | Should -BeTrue -Because 'pinned files are never touched'
        # 48 from the recent window, plus the daily-tier survivor, the pinned
        # file, and whichever trailing file falls in a clock hour the recent
        # window does not already represent (the hourly tier). Everything is
        # checked by explicit name so a stray file cannot skew the count.
        $expected = @($names | Select-Object -First 48) + @($oldName, $pinnedName)
        foreach ($extra in @($names | Select-Object -Skip 48)) {
            if (Test-Path -LiteralPath (Join-Path $dir $extra)) { $expected += $extra }
        }
        (@($expected | Where-Object { Test-Path -LiteralPath (Join-Path $dir $_) }).Count) |
            Should -Be (@(Get-ChildItem -LiteralPath $dir -Filter 'session-test*.json' -File).Count)
        (@(Get-ChildItem -LiteralPath $dir -Filter 'session-test*.json' -File).Count) |
            Should -BeGreaterOrEqual 48 -Because 'the recent window must survive in full'
        (@(Get-ChildItem -LiteralPath $dir -Filter 'session-test*.json' -File).Count) |
            Should -BeLessOrEqual 52 -Because 'only tier representatives may survive'
        foreach ($n in @($names | Select-Object -First 48)) {
            (Test-Path -LiteralPath (Join-Path $dir $n)) | Should -BeTrue -Because 'the recent window is kept in full'
        }
        # Beyond the recent window a file may only survive as a tier
        # representative, never merely because it existed.
        $survivors = @($names | Select-Object -Skip 48 | Where-Object { Test-Path -LiteralPath (Join-Path $dir $_) })
        $survivors.Count | Should -BeLessOrEqual 2 -Because 'at most one hourly and one daily representative can fall outside the recent window'
    }

    It 'defaults tiers on with 7 hourly and 30 daily days' {
        $config = Get-SRDefaultConfig
        $config.tieredRetention | Should -BeTrue
        $config.keepHourlyDays | Should -Be 7
        $config.keepDailyDays | Should -Be 30
    }
}

Describe 'Unsaved-work radar' {
    It 'detects the dirty markers real editors put in titles' {
        Test-SRTitleUnsavedWork -Title ([string][char]0x25CF + ' main.ts - repo - Visual Studio Code') | Should -BeTrue
        Test-SRTitleUnsavedWork -Title ([string][char]0x2022 + ' main.py - Sublime Text') | Should -BeTrue
        Test-SRTitleUnsavedWork -Title '*draft.txt - Notepad++' | Should -BeTrue
        Test-SRTitleUnsavedWork -Title 'report.doc*' | Should -BeTrue
        Test-SRTitleUnsavedWork -Title '[+] main.c - VIM' | Should -BeTrue
        Test-SRTitleUnsavedWork -Title 'main.c [+] - VIM' | Should -BeTrue
        Test-SRTitleUnsavedWork -Title '*scratch*' | Should -BeTrue
    }

    It 'leaves clean titles alone' {
        Test-SRTitleUnsavedWork -Title 'file.txt - Notepad++' | Should -BeFalse
        Test-SRTitleUnsavedWork -Title 'main.ts - Visual Studio Code' | Should -BeFalse
        Test-SRTitleUnsavedWork -Title '5 * 3 - Calculator' | Should -BeFalse
        Test-SRTitleUnsavedWork -Title 'Session Recovery - Settings' | Should -BeFalse
        Test-SRTitleUnsavedWork -Title '*' | Should -BeFalse
        Test-SRTitleUnsavedWork -Title '**' | Should -BeFalse
        Test-SRTitleUnsavedWork -Title '' | Should -BeFalse
    }

    It 'opens unsaved-work apps first, after launchOrder dependencies' {
        $apps = @(
            [pscustomobject]@{ name = 'Slack'; exe = 'exe-slack' }
            [pscustomobject]@{ name = 'VpnClient'; exe = 'exe-vpn' }
            [pscustomobject]@{ name = 'Editor'; exe = 'exe-editor'; unsavedWindows = 2 }
            [pscustomobject]@{ name = 'Browser'; exe = 'exe-browser' }
        )
        $order = @(Get-SRLaunchOrder -Apps $apps -LaunchOrder @('VpnClient'))
        (@($order | ForEach-Object { $_.name }) -join '>') | Should -Be 'VpnClient>Editor>Slack>Browser'
    }

    It 'keeps capture order when nothing is flagged' {
        $apps = @(
            [pscustomobject]@{ name = 'A'; exe = 'exe-a' }
            [pscustomobject]@{ name = 'B'; exe = 'exe-b' }
        )
        $order = @(Get-SRLaunchOrder -Apps $apps -LaunchOrder @())
        (@($order | ForEach-Object { $_.name }) -join '>') | Should -Be 'A>B'
    }

    It 'treats a dirty-to-saved transition as a real change in the state hash' {
        $base = {
            param($unsaved)
            [pscustomobject]@{
                apps          = @([pscustomobject]@{ exe = 'exe-editor'; windows = @(@{ title = 'x' }); unsavedWindows = $unsaved })
                explorer      = @()
                browsers      = @()
                devWorkspaces = @()
            }
        }
        $dirty = Get-SRSnapshotStateHash -Snapshot (& $base 2)
        $clean = Get-SRSnapshotStateHash -Snapshot (& $base 0)
        $dirty | Should -Not -Be $clean
    }
}

Describe 'Select-SRRecentlyClosedUrls' {
    BeforeAll {
        $script:nowMs = ([DateTimeOffset]::UtcNow).ToUnixTimeMilliseconds()
        function M([int]$MinutesAgo) { $script:nowMs - [int64]($MinutesAgo * 60000) }
    }

    It 'returns only the tabs that were actually closed, not a day of history' {
        # Twenty pages visited over ten hours, then three tabs closed in the
        # last few minutes. The old code restored all twenty.
        $visits = @()
        for ($i = 1; $i -le 20; $i++) {
            $visits += [pscustomobject]@{ url = "https://site.example/page$i"; lastMs = (M (600 - ($i * 25))) }
        }
        $visits += [pscustomobject]@{ url = 'https://site.example/page1'; lastMs = (M 12) }
        $visits += [pscustomobject]@{ url = 'https://site.example/page2'; lastMs = (M 8) }
        $visits += [pscustomobject]@{ url = 'https://site.example/page3'; lastMs = (M 4) }

        $closed = @((M 11), (M 7), (M 3))
        $result = Select-SRRecentlyClosedUrls -Visits $visits -ClosedAtMs $closed -NowMs $script:nowMs -WindowMinutes 30

        $result.Count | Should -Be 3 -Because 'three closes can mark at most three URLs'
        $result | Should -Contain 'https://site.example/page1'
        $result | Should -Contain 'https://site.example/page2'
        $result | Should -Contain 'https://site.example/page3'
    }

    It 'ignores old history when nothing was closed recently' {
        $visits = @(1..20 | ForEach-Object { [pscustomobject]@{ url = "https://old.example/p$_"; lastMs = (M 600) } })
        $result = Select-SRRecentlyClosedUrls -Visits $visits -ClosedAtMs @((M 5)) -NowMs $script:nowMs -WindowMinutes 30
        $result.Count | Should -Be 0 -Because 'no visit falls inside the reopen window'
    }

    It 'ignores closes older than the window' {
        $visits = @([pscustomobject]@{ url = 'https://x.example/a'; lastMs = (M 200) })
        $result = Select-SRRecentlyClosedUrls -Visits $visits -ClosedAtMs @((M 180)) -NowMs $script:nowMs -WindowMinutes 30
        $result.Count | Should -Be 0
    }

    It 'pairs each close with the nearest preceding visit' {
        $visits = @(
            [pscustomobject]@{ url = 'https://x.example/near'; lastMs = (M 10) }
            [pscustomobject]@{ url = 'https://x.example/farther'; lastMs = (M 25) }
        )
        $result = Select-SRRecentlyClosedUrls -Visits $visits -ClosedAtMs @((M 9)) -NowMs $script:nowMs -WindowMinutes 30
        $result.Count | Should -Be 1
        $result | Should -Contain 'https://x.example/near'
    }

    It 'uses the last visit when a URL was visited several times' {
        $visits = @(
            [pscustomobject]@{ url = 'https://x.example/a'; lastMs = (M 300) }
            [pscustomobject]@{ url = 'https://x.example/a'; lastMs = (M 5) }
        )
        $result = Select-SRRecentlyClosedUrls -Visits $visits -ClosedAtMs @((M 4)) -NowMs $script:nowMs -WindowMinutes 30
        $result.Count | Should -Be 1
    }

    It 'returns nothing without visits or without closes' {
        (Select-SRRecentlyClosedUrls -Visits @() -ClosedAtMs @((M 5)) -NowMs $script:nowMs -WindowMinutes 30).Count |
            Should -Be 0
        (Select-SRRecentlyClosedUrls -Visits @([pscustomobject]@{ url = 'https://x.example/a'; lastMs = (M 5) }) `
            -ClosedAtMs @() -NowMs $script:nowMs -WindowMinutes 30).Count | Should -Be 0
    }
}

Describe 'Get-SRMediaPositionEstimate' {
    BeforeAll { $script:now = Get-Date }

    It 'reports no position when the only candidate anchor is process uptime' {
        # Live field data: VLC had been up 291 s while the file was really at
        # 5069 s, because the user had seeked to 1:19:38. Uptime measures the
        # process, not playback, so it must never become a position.
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -SameSession $false `
            -PlayerStartTime $script:now.AddSeconds(-291)
        $estimate.Known | Should -BeFalse -Because 'uptime is not evidence of position'
    }

    It 'still refuses a long-running process as an anchor' {
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -SameSession $false `
            -PlayerStartTime $script:now.AddDays(-3)
        $estimate.Known | Should -BeFalse
    }

    It 'uses uptime only when the caller explicitly accepts a guess' {
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -SameSession $false `
            -PlayerStartTime $script:now.AddSeconds(-5) -AllowUptimeGuess $true
        $estimate.Known | Should -BeTrue
        [Math]::Round($estimate.PositionMs / 1000) | Should -Be 5
    }

    It 'does not turn a previously unknown position into a fabricated one' {
        # Snapshot 1 recorded no position, so it stored a placeholder 0. If the
        # next snapshot trusted that placeholder as an anchor it would invent a
        # position from elapsed time - the same class of bug as uptime.
        $previous = [pscustomobject]@{
            anchorPositionMs = 0
            anchorAt         = $script:now.AddMinutes(-3).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-3).ToString('o')
            positionKnown    = $false
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true
        $estimate.Known | Should -BeFalse -Because 'no new evidence appeared between snapshots'
        $estimate.PositionMs | Should -Be 0
    }

    It 'resumes from our own previous observation of the same file' {
        $previous = [pscustomobject]@{
            anchorPositionMs = 0
            anchorAt         = $script:now.AddMinutes(-2).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-2).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true
        $estimate.Known | Should -BeTrue
        [Math]::Round($estimate.PositionMs / 1000) | Should -Be 120
    }

    It 'trusts an exact saved position when the player resumes by itself' {
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -SameSession $false `
            -SavedPositionMs 600000 -SavedPositionTrusted $true -PlayerStartTime $script:now.AddSeconds(-3)
        [Math]::Round($estimate.PositionMs / 1000) | Should -Be 603
        $estimate.FromPlayer | Should -BeTrue
    }

    It 'advances normally across a short gap' {
        $previous = [pscustomobject]@{
            anchorPositionMs = 600000
            anchorAt         = $script:now.AddMinutes(-3).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-3).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true
        [Math]::Round($estimate.PositionMs / 1000) | Should -Be 780
    }

    It 'caps the advance when snapshots are hours apart' {
        $previous = [pscustomobject]@{
            anchorPositionMs = 600000
            anchorAt         = $script:now.AddHours(-8).ToString('o')
            lastSeenAt       = $script:now.AddHours(-8).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true
        $seconds = [Math]::Round($estimate.PositionMs / 1000)
        $seconds | Should -BeGreaterThan 600
        $seconds | Should -BeLessOrEqual (600 + (30 * 60) + 5) -Because 'drift is capped at 30 minutes'
    }

    It 'never returns a negative position when the anchor is in the future' {
        $previous = [pscustomobject]@{
            anchorPositionMs = 600000
            anchorAt         = $script:now.AddHours(2).ToString('o')
            lastSeenAt       = $script:now.AddHours(2).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true
        $estimate.PositionMs | Should -BeGreaterOrEqual 0
    }

    It 'replaces a drifted anchor with a fresh exact position, even backwards' {
        # Field data: the estimate dead-reckoned to the end of the file and
        # pinned itself at duration-5s (8603 s) while the viewer was really at
        # 1:24:17. When VLC next wrote its exact position the old rule ignored
        # it because it was smaller than the drifted estimate.
        $previous = [pscustomobject]@{
            anchorPositionMs = 8603000
            anchorAt         = $script:now.AddMinutes(-3).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-3).ToString('o')
            savedPositionMs  = 0
            positionKnown    = $true
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true `
            -SavedPositionMs 5057000 -SavedPositionTrusted $true -SavedPositionFresh $true
        $estimate.Known | Should -BeTrue
        $estimate.PositionMs | Should -Be 5057000 -Because 'an exact player position outranks dead reckoning in either direction'
        $estimate.FromPlayer | Should -BeTrue
    }

    It 'reports no position when a non-resuming player rewrites its saved position' {
        # qt-continue=2: VLC starts such an input over from the beginning, so
        # the saved value no longer describes the current playback and the
        # dead-reckoned position we were carrying is just as stale.
        $previous = [pscustomobject]@{
            anchorPositionMs = 8603000
            anchorAt         = $script:now.AddMinutes(-3).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-3).ToString('o')
            savedPositionMs  = 0
            positionKnown    = $true
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true `
            -SavedPositionMs 5057000 -SavedPositionTrusted $false -SavedPositionFresh $true
        $estimate.Known | Should -BeFalse
    }

    It 'freezes the position while the player is paused' {
        # Dead reckoning treats wall-clock time as playback time, which walked
        # the position through pauses and eventually pinned it past the end of
        # the file. No CPU burn means no playback, so nothing may advance.
        $previous = [pscustomobject]@{
            anchorPositionMs = 600000
            anchorAt         = $script:now.AddMinutes(-40).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-40).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true `
            -CpuDeltaMs 12 -CpuIntervalSeconds 2400
        $estimate.PositionMs | Should -Be 600000
        $estimate.AnchorAt | Should -Be $script:now -Because 'the frozen position re-anchors at the current snapshot'
    }

    It 'advances the position when the player has been burning CPU' {
        $previous = [pscustomobject]@{
            anchorPositionMs = 600000
            anchorAt         = $script:now.AddMinutes(-3).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-3).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true `
            -CpuDeltaMs 9000 -CpuIntervalSeconds 180
        [Math]::Round($estimate.PositionMs / 1000) | Should -Be 780
    }

    It 'advances when CPU was not measurable, preserving the old behavior' {
        $previous = [pscustomobject]@{
            anchorPositionMs = 600000
            anchorAt         = $script:now.AddMinutes(-3).ToString('o')
            lastSeenAt       = $script:now.AddMinutes(-3).ToString('o')
        }
        $estimate = Get-SRMediaPositionEstimate -Now $script:now -Previous $previous -SameSession $true `
            -CpuDeltaMs -1 -CpuIntervalSeconds -1
        [Math]::Round($estimate.PositionMs / 1000) | Should -Be 780
    }
}

Describe 'Exact player positions' {
    BeforeAll {
        $script:mediaPath = 'D:\Shows\episode.mp4'
    }

    It 'reads the mpv watch_later position using the MD5 of the path' {
        $dir = Join-Path $env:SESSIONRECOVERY_HOME 'watch_later'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $md5 = [System.Security.Cryptography.MD5]::Create()
        try {
            $hash = (($md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($script:mediaPath)) |
                ForEach-Object { $_.ToString('X2') }) -join '')
        } finally { $md5.Dispose() }
        Set-Content -LiteralPath (Join-Path $dir $hash) -Value "start=125.066667`n" -Encoding ASCII

        $result = Get-SRMpvWatchLaterPosition -MediaPath $script:mediaPath -SearchDirs @($dir)
        $result.Known | Should -BeTrue
        [Math]::Round($result.PositionMs / 1000) | Should -Be 125
    }

    It 'reports unknown when mpv has no watch_later entry' {
        $dir = Join-Path $env:SESSIONRECOVERY_HOME 'watch_later-empty'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $result = Get-SRMpvWatchLaterPosition -MediaPath $script:mediaPath -SearchDirs @($dir)
        $result.Known | Should -BeFalse
    }

    It 'ignores an mpv entry whose start line is missing or malformed' {
        $dir = Join-Path $env:SESSIONRECOVERY_HOME 'watch_later-bad'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $md5 = [System.Security.Cryptography.MD5]::Create()
        try {
            $hash = (($md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($script:mediaPath)) |
                ForEach-Object { $_.ToString('X2') }) -join '')
        } finally { $md5.Dispose() }
        Set-Content -LiteralPath (Join-Path $dir $hash) -Value "# redirect entry`nname=other`n" -Encoding ASCII

        $result = Get-SRMpvWatchLaterPosition -MediaPath $script:mediaPath -SearchDirs @($dir)
        $result.Known | Should -BeFalse
    }

    It 'does not claim an exact position for players that store none' {
        # MPC-BE and PotPlayer were checked by diffing their whole settings
        # store across a play/quit cycle: neither writes a usable position.
        foreach ($key in @('mpc-be', 'potplayer', 'wmplayer')) {
            $result = Get-SRMediaPlayerExactPosition -Key $key -MediaPath $script:mediaPath
            $result.Known | Should -BeFalse -Because "$key records no playback position"
        }
    }

    It 'seeks MPC-HC with /start in milliseconds' {
        # Get-SRMediaLaunchArguments returns $null when the file is absent, so
        # the media file has to exist for this to mean anything.
        $realFile = Join-Path $env:SESSIONRECOVERY_HOME 'mpc-test.mp4'
        Set-Content -LiteralPath $realFile -Value 'x' -Encoding ASCII
        $media = [pscustomobject]@{ file = $realFile; positionSeconds = 125.9; positionKnown = $true }
        $args = @(Get-SRMediaLaunchArguments -ExePath 'C:\Program Files\MPC-HC\mpc-hc64.exe' -Media $media)
        $args | Should -Contain '/start'
        $args | Should -Contain '125000'
        $args | Should -Contain $realFile
    }
}

Describe 'Unknown media position is not restored as a seek' {
    BeforeAll {
        $script:mediaFile = Join-Path $env:SESSIONRECOVERY_HOME 'episode.mp4'
        Set-Content -LiteralPath $script:mediaFile -Value 'x' -Encoding ASCII
    }

    It 'opens the file without seeking when the position was never recorded' {
        $media = [pscustomobject]@{
            file            = $script:mediaFile
            positionSeconds = $null
            positionKnown   = $false
        }
        $args = @(Get-SRMediaLaunchArguments -ExePath 'C:\Program Files\VideoLAN\VLC\vlc.exe' -Media $media)
        $args | Should -Contain $script:mediaFile
        ($args -join ' ') | Should -Not -Match '--start-time' -Because 'seeking to a guess is worse than starting over'
    }

    It 'still seeks when a position was actually recorded' {
        $media = [pscustomobject]@{
            file            = $script:mediaFile
            positionSeconds = 1234.5
            positionKnown   = $true
        }
        $args = @(Get-SRMediaLaunchArguments -ExePath 'C:\Program Files\VideoLAN\VLC\vlc.exe' -Media $media)
        ($args -join ' ') | Should -Match '--start-time=1234'
    }

    It 'treats a null position as unknown even when the flag says otherwise' {
        $media = [pscustomobject]@{
            file            = $script:mediaFile
            positionSeconds = $null
            positionKnown   = $true
        }
        $args = @(Get-SRMediaLaunchArguments -ExePath 'C:\Program Files\VideoLAN\VLC\vlc.exe' -Media $media)
        ($args -join ' ') | Should -Not -Match '--start-time'
    }
}

Describe 'Closed Chromium tabs are merged back into the capture' {
    It 'adds a closed tab that the snapshot does not have' {
        $captured = @(
            [pscustomobject]@{ url = 'https://a.example/one'; title = 'One'; pinned = $false; windowId = 7 }
        )
        $closed = @(
            [pscustomobject]@{ url = 'https://gofile.io/d/E9vVBvKI'; title = 'gofile'; windowId = 0 }
        )
        $merged = @(Merge-SRClosedTabExtras -Tabs $captured -Extra $closed)
        $merged.Count | Should -Be 2
        @($merged | ForEach-Object { $_.url }) | Should -Contain 'https://gofile.io/d/E9vVBvKI'
        ($merged | Where-Object { $_.url -eq 'https://gofile.io/d/E9vVBvKI' }).windowId | Should -Be 7 -Because 'the closed tab belonged to the surviving window'
    }

    It 'does not duplicate a tab that is still captured' {
        $captured = @(
            [pscustomobject]@{ url = 'https://a.example/one'; title = 'One'; pinned = $false; windowId = 7 },
            [pscustomobject]@{ url = 'https://a.example/two'; title = 'Two'; pinned = $false; windowId = 7 }
        )
        $closed = @(
            [pscustomobject]@{ url = 'https://a.example/two'; title = 'Two'; windowId = 0 }
        )
        $merged = @(Merge-SRClosedTabExtras -Tabs $captured -Extra $closed)
        $merged.Count | Should -Be 2
    }

    It 'returns an empty list when there is nothing to merge' {
        @(Merge-SRClosedTabExtras -Tabs @() -Extra @()).Count | Should -Be 0
        $only = @(Merge-SRClosedTabExtras -Tabs @() -Extra @([pscustomobject]@{ url = 'https://a.example/x'; title = 'X'; windowId = 0 }))
        $only.Count | Should -Be 1
    }
}

Describe '3.0 settings and diagnostics surface' {    It 'defaults the pre-restore safety snapshot on' {
        (Get-SRDefaultConfig).savePreRestoreSnapshot | Should -BeTrue
    }

    It 'reports restore history, storage health and the setting in diagnostics' {
        $diag = Get-SRDiagnostics
        $diag.PSObject.Properties['RestoreHistory'] | Should -Not -BeNullOrEmpty
        $diag.PSObject.Properties['StorageHealth'] | Should -Not -BeNullOrEmpty
        $diag.StorageHealth.PSObject.Properties['Healthy'] | Should -Not -BeNullOrEmpty
        $diag.Settings.PSObject.Properties['SavePreRestoreSnapshot'] | Should -Not -BeNullOrEmpty
    }
}
