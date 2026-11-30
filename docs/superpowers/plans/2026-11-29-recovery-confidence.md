# Recovery Confidence 4.0 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Session Recovery prove what it can restore: verified snapshots, a transparent recovery score, a no-launch drill, crash context, restore receipts, and open-document capture for Notepad++ and Sublime Text.

**Architecture:** Add pure, testable functions to `src/SessionRecovery.psm1` for verification, readiness, crash insight, drill, document readers and launch arguments; integrate them into save, diagnostics, restore and history. Surface the same readiness result in the Studio Dashboard, Diagnostics and the existing control CLI. Snapshot JSON stays schema 1 with optional fields.

**Tech Stack:** Windows PowerShell 5.1, Pester 5, WinForms Studio, WiX MSI, existing native C# helpers.

**Spec:** `docs/superpowers/specs/2026-11-29-recovery-confidence-design.md`

## Global Constraints

- Windows PowerShell 5.1 only; no external modules and no network calls.
- Snapshot schema stays `schemaVersion = 1`; new fields are optional and old snapshots/configs must keep working.
- Every new UI string must exist in English, Arabic, French, Spanish, German, Portuguese, Russian, Chinese and Turkish.
- UI must pass the layout audit at 1024×661 and 1160×680, scrolled top and bottom.
- Per-user, no admin rights, no scheduled-task changes.
- Never read document contents, browser page content or process memory.
- Document paths are sensitive; `excludeFolders` must be applied before a snapshot is written.
- The confidence path must not add a full-store parse to Dashboard refresh; verify the newest snapshot only.
- `Invoke-SRRestore` keeps its existing `Target`, `Started` and `Message` fields; new fields are additive.
- Keep the existing 381 Pester tests green.
- No UWP/elevated restore, tab groups or unsaved-buffer recovery in this release.

## Review Focus

- **A corrupt or foreign-account snapshot must never look healthy.** If the newest file is unreadable, the score says `CorruptLatest` even when older readable snapshots exist.
- **A stale snapshot must not be called ready.** Age, pause and background state must produce honest findings instead of a green score.
- **A folder-only or tab-only restore must not be called failed.** Zero process targets is `no-targets`, not "unverified" or a failure.
- **Unsafe or excluded document paths must never launch or leak.** Document paths are validated before launch and filtered before write.
- **Crash timestamps are boot-time upper bounds.** The UI says "up to N minutes" and never claims an exact crash instant.

---

### Task 1: Snapshot shape, verification, store verification and inventory

**Files:**
- Modify: `src/SessionRecovery.psm1` (near `Read-SRSnapshotFile` / `Get-SRSnapshotFiles`, around lines 5262-5295)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: `Read-SRSnapshotFile`, `Get-SRSnapshotFiles`, `Get-SRSnapshotDirectory`
- Produces:
  - `Test-SRSnapshotShape -Snapshot <object>` → `[pscustomobject]@{ Status; Issues; Counts }`
  - `Get-SRSnapshotVerification -Path <string>` → `[pscustomobject]@{ Path; Name; Bytes; Sha256; CapturedAt; Status; Issues; Counts; VerifiedAt }`
  - `Get-SRSnapshotStoreVerification [-MaxFiles <int>]` → `[pscustomobject]@{ Total; Verified; Warnings; Corrupt; Bytes; Items; VerifiedAt }`
  - `Get-SRSnapshotInventory [-Files <object[]>]` → `[pscustomobject]@{ FileCount; NewestFile; NewestVerification; NewestReadable; NewestReadableAt; NewerUnreadable; SkippedFile }`
  - `Reset-SRVerificationCache` (test seam, no return)

- [ ] **Step 1: Write the failing tests**

Add to `tests/RecoveryConfidence.Tests.ps1`:

```powershell
#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

$env:SR_CONFIDENCE_HOME = Join-Path ([System.IO.Path]::GetTempPath()) ('sr-confidence-' + [guid]::NewGuid().ToString('N'))

BeforeAll {
    $env:SESSIONRECOVERY_HOME = $env:SR_CONFIDENCE_HOME
    New-Item -ItemType Directory -Path $env:SESSIONRECOVERY_HOME -Force | Out-Null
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
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `powershell -NoProfile -ExecutionPolicy Bypass -Command "Import-Module Pester -MinimumVersion 5.5; Invoke-Pester -Path tests\RecoveryConfidence.Tests.ps1 -Output Detailed"`

Expected: FAIL because `Test-SRSnapshotShape`, `Get-SRSnapshotVerification`, `Get-SRSnapshotStoreVerification`, `Get-SRSnapshotInventory` and `Reset-SRVerificationCache` do not exist.

- [ ] **Step 3: Implement the functions**

Add these functions before `Get-SRDevWorkspaces` in `src/SessionRecovery.psm1`:

```powershell
$script:SRVerificationCache = @{}

function Reset-SRVerificationCache {
    $script:SRVerificationCache = @{}
}

function Test-SRSnapshotShape {
    param([Parameter(Mandatory = $true)]$Snapshot)
    # Returns Status, Issues and Counts. A missing/invalid capturedAt is corrupt;
    # every other structural problem is a warning.
}

function Get-SRSnapshotVerification {
    param([Parameter(Mandatory = $true)][string]$Path)
    # Reads bytes once, hashes them, parses through Read-SRSnapshotFile, merges
    # Test-SRSnapshotShape issues, and caches by Path + LastWriteTimeUtc + Length.
}

function Get-SRSnapshotStoreVerification {
    param([int]$MaxFiles = 0)
    # Verifies newest-first; 0 means all. Bytes is the sum of file lengths.
}

function Get-SRSnapshotInventory {
    param([object[]]$Files = $null)
    # Walks newest-first only until the newest readable snapshot is found.
    # Never parses the whole store.
}
```

Implementation rules:

- Issue objects are `[pscustomobject]@{ Code; Severity; Detail }` with severity `warning` or `corrupt`.
- Codes: `MissingSnapshot`, `MissingFile`, `UnreadableFile`, `InvalidJson`, `MissingCapturedAt`, `InvalidCapturedAt`, `FutureCapturedAt`, `MissingSchemaVersion`, `MissingApps`, `MissingExplorer`, `MissingBrowsers`, `AppWithoutExe`, `ProfileWithoutTabs`, `StatsMismatch`, `MissingStateHash`, `InvalidDocuments`.
- `Test-SRSnapshotShape` counts `Apps`, `Folders`, `Browsers`, `Tabs`, `Documents`.
- `Get-SRSnapshotVerification` uses `Get-FileHash -LiteralPath $Path -Algorithm SHA256` or one SHA-256 object over the bytes; returns lowercase hex.
- DPAPI/gzip failures become `InvalidJson` or `UnreadableFile` with the exception message; they never throw out of the function.
- `Get-SRSnapshotInventory` returns `NewestReadable = $null` when no file parses; `NewerUnreadable` is true when the newest file is corrupt; `SkippedFile` is the newest file path in that case, otherwise `''`.

- [ ] **Step 4: Run the tests to verify they pass**

Run the same Pester command.
Expected: PASS for `RecoveryConfidence.Tests.ps1`.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: verify snapshot shape, files and store"
```

---

### Task 2: Recovery readiness score and context

**Files:**
- Modify: `src/SessionRecovery.psm1` (after Task 1 functions)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: `Get-SRSnapshotInventory`, `Get-SRConfig`, `Get-SRSnapshotPause`, `Get-SRRestoreHistory`, `Get-SRFreeDiskSpaceMB`, `Get-SRLastShutdownReason`, `Get-SRCrashInsight` (Task 3)
- Produces:
  - `Get-SRRecoveryReadiness` with the explicit parameters in the spec → `[pscustomobject]@{ Score; Grade; Findings; EvaluatedAt }`
  - `Get-SRRecoveryReadinessContext` with optional inputs → `[pscustomobject]@{ Readiness; Inventory; CrashInsight; LatestVerification; Inputs }`

- [ ] **Step 1: Write the failing readiness tests**

Append to `tests/RecoveryConfidence.Tests.ps1`:

```powershell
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
```

- [ ] **Step 2: Run the tests to verify they fail**

Run the same Pester file.
Expected: FAIL because `Get-SRRecoveryReadiness` does not exist.

- [ ] **Step 3: Implement `Get-SRRecoveryReadiness` and `Get-SRRecoveryReadinessContext`**

Use the exact parameter names and table from the spec. Implementation rules:

- Build `Findings` in a `Generic.List[object]`; each finding has `Code`, `Severity`, `Points`, `Arg`.
- Apply the score interactions from the spec: pause suppresses background/staleness, background-stopped suppresses staleness, unknown storage is not scored, corrupt latest caps at 40, zero files is 0, files-but-no-readable is 0.
- Grades: `Excellent` 90-100, `Good` 75-89, `Fair` 55-74, `Poor` 30-54, `Critical` 0-29.
- `Get-SRRecoveryReadinessContext` loads only what the caller did not pass; use `Get-SRSnapshotInventory` for snapshot facts, `Get-SRLastShutdownReason` for crash, and `Get-SRCrashInsight` for the context object. Do not call `Get-SRDiagnostics` from the context wrapper. Until Task 3 adds `Get-SRCrashInsight`, the context's `CrashInsight` field is `$null`; Task 3 wires it in.

- [ ] **Step 4: Run the tests to verify they pass**

Run the same Pester file.
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: add recovery readiness score"
```

---

### Task 3: Crash insight

**Files:**
- Modify: `src/SessionRecovery.psm1` (after `Get-SRLastShutdownReason`)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: `Get-SRLastShutdownReason`, `Get-SRSnapshotFiles`, `Read-SRSnapshotFile`
- Produces: `Get-SRCrashInsight -Crash <object> [-Files <object[]>] [-Now <datetime>]` → `[pscustomobject]@{ Kind; At; Basis; RecoveryPointAt; RecoverySnapshot; LossMinutes; LossIsUpperBound; Available; NewerSnapshotAt; IsRecent; Reason }`

- [ ] **Step 1: Write the failing tests**

```powershell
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
        $crash = [pscustomobject]@{ Kind = 'crash'; At = [datetime]'2026-11-29T11:00:00'; Reason = 'Power loss'; ReasonKey = 'ShutdownPowerLoss'; ReasonArg = '' }
        $insight = Get-SRCrashInsight -Crash $crash -Files @(Get-ChildItem -LiteralPath $dir -Filter 'session-*.json') -Now ([datetime]'2026-11-29T13:00:00')
        $insight.Available | Should -BeFalse
        $insight.Reason | Should -Be 'NoSnapshotBeforeCrash'
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because `Get-SRCrashInsight` does not exist.

- [ ] **Step 3: Implement `Get-SRCrashInsight`**

Walk `Files` newest-first by `LastWriteTime`; parse each until `capturedAt <= Crash.At`. Record the first parsed snapshot after the crash as `NewerSnapshotAt`. Return `Basis = 'event-time'`, `LossIsUpperBound = $true`, `LossMinutes` rounded to one decimal, `IsRecent` within 7 days. Do not parse the whole store after the recovery point is found.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: add crash recovery-point insight"
```

---

### Task 4: Recovery drill

**Files:**
- Modify: `src/SessionRecovery.psm1` (after `Get-SRRestorePreview` or `New-SRRestorePlan`)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: `Get-SRSnapshotInventory`, `New-SRRestorePlan`, `Test-SRRestoreExecutable`, `Test-SRRestoreArgumentList`, `Test-SRImportedSnapshot`, `Get-SRConfig`
- Produces:
  - `Test-SRDocumentPaths -Documents <string[]> [-PathTest <scriptblock>]` → `[pscustomobject]@{ Valid; Missing; Blocked }`
  - `Get-SRRecoveryDrill [-Entry <object>] [-Config <object>] [-RunningCheck <scriptblock>] [-Now <datetime>]` → the shape in the spec, including `Ready`, `Total`, `Restorable`, `Blocked`, `Warnings`, `Items`, `Blockers`, `DataLossMinutes`, `SnapshotAt`, `Source`, `NewerUnreadable`, `SkippedFile`, `GeneratedAt`.

- [ ] **Step 1: Write the failing drill tests**

Create temp exe/folder fixtures inside `$env:SR_CONFIDENCE_HOME`. Test:
- ready app + folder + browser → `Ready = true`, `Restorable >= 3`.
- missing app exe + a folder → `Ready = true` with `Blocked = 1` (folder survives).
- every captured app missing + no folders/browsers → `Ready = false`, blocker `AllApplicationsMissing`.
- folders-only → `Ready = true` and summary/flag `FoldersOnly = true`.
- `restoreBrowsers = $false` removes the browser from `Items`.
- `defaultTabMode = 'None'` removes the browser.
- a snapshot older than `maxRestoreAgeHours` → `Ready = false`, blocker `SnapshotTooOld`.
- `RunningCheck` is invoked at most once per app and no launch function is called.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because `Get-SRRecoveryDrill` does not exist.

- [ ] **Step 3: Implement `Get-SRRecoveryDrill` and `Test-SRDocumentPaths`**

Apply the spec's gates and verdict rules. `Test-SRDocumentPaths` validates local fixed paths and existence, returns valid/missing/blocked lists, and is reused by `Get-SRDocumentLaunchArguments` in Task 6. Do not call `Start-Process`, `Start-SRDetached`, `Open-SRFolder` or `Restore-SRBrowser`.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: add no-launch recovery drill"
```

---

### Task 5: Document capture readers

**Files:**
- Modify: `src/SessionRecovery.psm1` (near `Get-SRDevWorkspaces` or before `Get-SRApplications`)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: none beyond `Test-SRLocalFixedPath`
- Produces:
  - `Get-SRNotepadPlusDocuments [-Path <string>] [-ProcessCheck <scriptblock>]` → `string[]`
  - `Get-SRSublimeDocuments [-Paths <string[]>] [-ProcessCheck <scriptblock>]` → `string[]`

- [ ] **Step 1: Write the failing tests**

Create a Notepad++ `session.xml` fixture with two `<File filename="...">` entries, one empty filename and one missing file; expect two existing paths, deduped. Create a Sublime session fixture with `"file": "C:\\Work\\a.txt"` and `"file": "C:/Work/b.txt"`; expect normalized paths. Test that `-ProcessCheck { $false }` returns an empty array and never reads the file.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because the readers do not exist.

- [ ] **Step 3: Implement the readers**

- Notepad++: read XML with `[xml](Get-Content -Raw)`, select `//File[@filename]`, skip empty/untitled names, keep `Test-Path` files, dedupe case-insensitively, cap 50.
- Sublime: read each path, regex `"file"\s*:\s*"((?:[^"\\]|\\.)*)"`, unescape with `[regex]::Unescape`, keep existing local fixed paths, dedupe, cap 50.
- Missing file, malformed XML/JSON, or process not running returns `@()` and logs at DEBUG only.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: capture open Notepad++ and Sublime documents"
```

---

### Task 6: Document launch arguments and restore integration

**Files:**
- Modify: `src/SessionRecovery.psm1` (`Get-SRApplications`, `Start-SRApplication`, `New-SRSnapshot`)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: `Get-SRNotepadPlusDocuments`, `Get-SRSublimeDocuments`, `Test-SRDocumentPaths`
- Produces: `Get-SRDocumentLaunchArguments -App <object> [-BaseArguments <string[]>] [-PathTest <scriptblock>]` → `[pscustomobject]@{ Supported; HasDocuments; Arguments; DocumentCount; MissingCount }`

- [ ] **Step 1: Write the failing tests**

- `Get-SRDocumentLaunchArguments` on a `notepad++` app with two existing documents returns `HasDocuments = $true`, `DocumentCount = 2`, and arguments equal to the document paths.
- A non-editor app returns `HasDocuments = $false` and the base arguments unchanged.
- An unsafe UNC/network document path is skipped and counted in `MissingCount`.
- The command-line budget stops before 7,000 characters.
- `New-SRSnapshot` filtering removes a document under `excludeFolders` (test the helper directly if a full capture is not practical).
- `Start-SRApplication` bypasses the already-running skip when valid documents exist; it does not call `Start-Process` in the test, so assert the returned `Disposition = 'already-running'` with `DocumentCount` in the message.
- `Get-SRApplications` attaches documents to a `notepad++` entry using a mocked reader.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because `Get-SRDocumentLaunchArguments` does not exist and `documents` is not attached.

- [ ] **Step 3: Implement**

- `Get-SRDocumentLaunchArguments` validates each document with `Test-SRLocalFixedPath` and `Test-Path`, dedupes, caps at 50, and respects the ~7,000-character budget.
- In `Get-SRApplications`, lazily read the Notepad++/Sublime document lists once per capture and attach `documents` to the matching app.
- In `New-SRSnapshot`, after `Get-SRApplications`, remove document paths matching `excludeFolders`.
- In `Start-SRApplication`, compute document arguments before argument validation. When `HasDocuments`, skip the captured-argument rejection and the already-running skip; launch with documents. When no valid documents remain, keep the existing behavior. Add `Disposition` to every result.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: reopen captured editor documents"
```

---

### Task 7: Restore dispositions, receipts and history schema

**Files:**
- Modify: `src/SessionRecovery.psm1` (`Start-SRApplication`, `Open-SRFolder`, `Restore-SRBrowser`, `Invoke-SRRestore`, `Add-SRRestoreHistory`, `Get-SRRestoreHistoryEntry`)
- Modify: `src/Restore-Session.ps1` (`Save-RSRestoreHistory`)
- Test: `tests/RecoveryConfidence.Tests.ps1`

**Interfaces:**
- Consumes: Task 6 `Disposition` on app results
- Produces:
  - `Wait-SRRestoreVerification -Plan <object> -Results <object[]> [-TimeoutSeconds 12] [-RunningCheck <scriptblock>] [-Progress <scriptblock>]` → `[pscustomobject]@{ Expected; Verified; Missing; VerifiedAt; DurationMs; Status }`
  - `Add-SRRestoreHistory` new optional parameters: `-Verified`, `-VerificationStatus`, `-Expected`, `-VerifiedCount`, `-MissingTargets`, `-VerifiedAt`
  - `Get-SRRestoreHistoryEntry` returns those fields with safe defaults for old entries.

- [ ] **Step 1: Write the failing tests**

- `Wait-SRRestoreVerification` with two started apps and `-RunningCheck { $true }` returns `Status = 'verified'`, `Expected = 2`, `Verified = 2`.
- One true, one false with `-TimeoutSeconds 0` returns `partial`, `Verified = 1`, missing name.
- Empty results returns `no-targets`.
- A running check that throws returns `unverified`.
- `Add-SRRestoreHistory` with verification fields round-trips through `Get-SRRestoreHistory`.
- A legacy history object without new fields normalizes to `VerificationStatus = ''` and `Verified = $false`.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because the fields/functions do not exist.

- [ ] **Step 3: Implement**

- Add `Disposition` to app, folder, browser and terminal results. In `Invoke-SRRestore`, for browser results without a disposition, set it from `Started` and `Test-SRExeRunning`.
- `Wait-SRRestoreVerification` expected targets are results with `Disposition` `started`/`already-running`; dedupe by exe/name. Poll every 1 second, optionally call `-Progress` each poll, and honor the timeout.
- Extend history write/read. Old entries get `VerificationStatus = ''`; do not synthesize `verified`.
- Update `Save-RSRestoreHistory` to accept a `-Verification` object and pass the new fields.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 src/Restore-Session.ps1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: record restore receipts"
```

---

### Task 8: Save read-back and diagnostics enrichment

**Files:**
- Modify: `src/SessionRecovery.psm1` (`Save-SRSnapshot`, `Get-SRDiagnostics`)
- Test: `tests/RecoveryConfidence.Tests.ps1` and existing diagnostics tests

**Interfaces:**
- Consumes: `Get-SRSnapshotVerification`, `Get-SRRecoveryReadinessContext`, `Get-SRCrashInsight`
- Produces: `Get-SRDiagnostics` adds `RecoveryReadiness`, `LatestVerification`, `CrashInsight`, `FreeDiskMB`; `Save-SRSnapshot` logs a read-back failure.

- [ ] **Step 1: Write the failing tests**

- With an empty isolated store, `Get-SRDiagnostics` includes `RecoveryReadiness.Score = 0` and `RecoveryReadiness.Grade = 'Critical'`.
- With a verified snapshot file and a paused marker, diagnostics includes the `Paused` finding and `LatestVerification.Status = 'verified'`.
- `Save-SRSnapshot` read-back calls `Get-SRSnapshotVerification` at least once (mock or assert the log line on a forced corrupt write is not practical; test the helper contract instead).

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because diagnostics lacks the new fields.

- [ ] **Step 3: Implement**

- In `Get-SRDiagnostics`, compute storage health once, latest verification once, last restore once, and call `Get-SRRecoveryReadinessContext`; add the new properties.
- Compute `FreeDiskMB` with `Get-SRFreeDiskSpaceMB -Path $snapshotDir`.
- In `Save-SRSnapshot`, after the atomic move, verify the published file and log a WARN/ERROR with the reason if it is not `verified`; never delete the file and never change the return value.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/SessionRecovery.psm1 tests/RecoveryConfidence.Tests.ps1 tests/SessionRecovery.Tests.ps1
git commit -m "feat: verify saved snapshots and enrich diagnostics"
```

---

### Task 9: CLI commands

**Files:**
- Modify: `src/Control-SessionRecovery.ps1`
- Test: `tests/RecoveryConfidence.Tests.ps1` or a small CLI integration test

**Interfaces:**
- Consumes: `Get-SRDiagnostics`, `Get-SRSnapshotInventory`, `Get-SRRecoveryDrill`, `Get-SRSnapshotStoreVerification`
- Produces: new `ValidateSet` values `confidence`, `drill`, `verify`; text output only.

- [ ] **Step 1: Write the failing tests**

- Invoke the control script with `-Command confidence` against an isolated home; exit 0 and output contains `Score:` and `Grade:`.
- `-Command drill` with no snapshots exits 0 and says no readable snapshot.
- `-Command verify` with an empty store exits 0 and reports `0 verified`.
- `-Command status` still works.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because the commands are rejected by `ValidateSet`.

- [ ] **Step 3: Implement**

Add the commands and update the help block. Keep outputs plain text and stable for scripts. `confidence` prints score, grade and each finding. `drill` prints readiness, counts, blockers and warnings. `verify` prints store counts and each corrupt/warning item.

- [ ] **Step 4: Run the tests to verify they pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/Control-SessionRecovery.ps1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: expose confidence, drill and verify commands"
```

---

### Task 10: Strings and Dashboard score

**Files:**
- Modify: `src/Strings.ps1` (English master + eight translations)
- Modify: `src/Studio-SessionRecovery.ps1` (`Refresh-StudioDashboard`, hero)
- Test: `tests/SessionRecovery.Tests.ps1` string-table tests

**Interfaces:**
- Consumes: `Get-SRRecoveryReadinessContext`, `Get-SRCrashInsight`
- Produces: Dashboard hero score; new string keys.

- [ ] **Step 1: Write the failing string tests**

Add a test that all new keys exist in all nine languages and that `HeroScoreCaption`, `DiagConfidenceTitle`, `DiagDrillTitle`, `RestoreVerified`, `RestoreNoTargets`, `RestoreNotChecked`, `CrashRecoveryPoint`, `CrashNoRecoveryPoint` are non-empty. Assert placeholders `{0}`/`{1}` where required.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because the keys are missing.

- [ ] **Step 3: Implement strings and Dashboard**

Add the English keys and translations. In `Refresh-StudioDashboard`:

- Build a readiness context from `$script:Snapshots`, `$script:Config`, `Get-StudioTrayState`, `Get-SRSnapshotInventory`, `$script:Diagnostics.StorageHealth` when available, `Get-SRRestoreHistory -Limit 1`, and `Get-SRLastShutdownReason`.
- Set `HeroRing.Value`, `CenterText`, `Caption = 'RECOVERY SCORE'`, and colors by grade.
- Set badge/title from grade (`PROTECTED`, `ATTENTION`, `AT RISK`).
- Set `HeroSub` from the highest-priority finding; use the crash line for a recent crash; append a provisional marker when storage health is unknown.
- Keep the existing pause override so a paused setup still says `PAUSED`.
- Do not parse the whole store; use the inventory and cached diagnostics.

- [ ] **Step 4: Run the tests and a UI audit**

Run: `powershell -File tests\Invoke-UiAudit.ps1 -Size 1024x661 -Scroll both -OutputRoot .\ui-audit\confidence`
Expected: no clipped or overlapping controls in any language.

- [ ] **Step 5: Commit**

```powershell
git add src/Strings.ps1 src/Studio-SessionRecovery.ps1 tests/SessionRecovery.Tests.ps1
git commit -m "feat: show recovery score on the dashboard"
```

---

### Task 11: Diagnostics confidence and drill cards

**Files:**
- Modify: `src/Studio-SessionRecovery.ps1` (`diagHealthCard`, new `diagDrillCard`, `Render-StudioDiagnostics`, `Layout-StudioDiagnostics`, history rows)
- Modify: `src/Strings.ps1` if additional labels are needed
- Test: `tests/RecoveryConfidence.Tests.ps1` for pure formatting; UI audit

**Interfaces:**
- Consumes: `Get-SRRecoveryReadiness`, `Get-SRRecoveryDrill`, `Get-SRSnapshotStoreVerification`
- Produces: confidence card title/ring/findings; drill card summary and buttons; verified history badges.

- [ ] **Step 1: Write failing tests for the text helpers**

Add pure helpers or test the existing ones:
- `Get-StudioReadinessFindingText` maps `NoSnapshots`, `CorruptLatest`, `Paused`, `StaleSnapshot`, `BackgroundStopped` to translated strings.
- `Get-StudioRestoreVerificationText` maps `verified`, `partial`, `no-targets`, `unverified`, and empty (old) to the right labels.
- Drill summary formatting handles 0, 1 and 5 blockers without throwing.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because the helpers/keys do not exist.

- [ ] **Step 3: Implement the Diagnostics UI**

- Turn `diagHealthCard` into the recovery confidence card: ring score, grade title, top finding, `Run checks` button.
- Add `diagDrillCard` with a summary label and `Run recovery drill` / `Verify snapshots` buttons.
- `Run-StudioRecoveryDrill` calls `Get-SRRecoveryDrill` with the newest readable entry, updates the summary, and never launches anything.
- `Verify-StudioSnapshots` calls `Get-SRSnapshotStoreVerification`, shows a toast with counts, and updates the storage card.
- Add the drill card to `Layout-StudioDiagnostics`; keep long translations readable.
- Append verification status to each restore-history detail line.

- [ ] **Step 4: Run the UI audit**

Run both sizes:
`powershell -File tests\Invoke-UiAudit.ps1 -Size 1024x661 -Scroll both -OutputRoot .\ui-audit\confidence-min`
`powershell -File tests\Invoke-UiAudit.ps1 -Size 1160x680 -Scroll both -OutputRoot .\ui-audit\confidence-normal`
Expected: no clipped/overlapping controls.

- [ ] **Step 5: Commit**

```powershell
git add src/Studio-SessionRecovery.ps1 src/Strings.ps1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: add confidence and drill cards to diagnostics"
```

---

### Task 12: Restore window and headless receipts

**Files:**
- Modify: `src/Restore-Session.ps1` (headless and interactive restore paths)
- Modify: `src/Strings.ps1` if needed
- Test: `tests/RecoveryConfidence.Tests.ps1` for `Save-RSRestoreHistory`; manual dry run

**Interfaces:**
- Consumes: `Wait-SRRestoreVerification`, extended `Save-RSRestoreHistory`
- Produces: receipts in history and a summary row in the restore result list.

- [ ] **Step 1: Write failing tests**

- `Save-RSRestoreHistory` with a verification object writes `Verified`, `VerificationStatus`, `Expected`, `VerifiedCount`, `MissingTargets`, `VerifiedAt`.
- A `no-targets` receipt is stored as checked, not as an empty failure.

- [ ] **Step 2: Run the tests to verify they fail**

Expected: FAIL because the parameters are missing.

- [ ] **Step 3: Implement**

- In the headless path, after `Invoke-SRRestore`, call `Wait-SRRestoreVerification` with a 12-second cap, print a receipt line, and pass it to `Save-RSRestoreHistory`.
- In the interactive path, call the same function with a progress callback that updates the status label and pumps `DoEvents`; add a result row with `RestoreVerified`, `RestoreNoTargets` or `RestoreNotChecked`.
- Keep the existing unsaved-work and Office AutoRecover notes after the receipt.

- [ ] **Step 4: Run the dry run and tests**

Run:
`powershell -NoProfile -ExecutionPolicy Bypass -File src\Restore-Session.ps1 -DryRun`
Expected: the plan prints and exits 0.
Run the Pester file.
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/Restore-Session.ps1 src/Strings.ps1 tests/RecoveryConfidence.Tests.ps1
git commit -m "feat: verify restores and record receipts"
```

---

### Task 13: Documentation, version and release notes

**Files:**
- Modify: `README.md`
- Modify: `src/SessionRecoveryLauncher.cs` (assembly versions)
- Modify: `installer/Build-MSI.ps1` (default version)
- Modify: `installer/SessionRecovery.Installer.wixproj` (default version)
- Modify: any packaging/winget version manifests that exist

**Interfaces:**
- Consumes: completed features
- Produces: 4.0.0 version references and user documentation.

- [ ] **Step 1: Update version references**

Set `4.0.0` in the launcher assembly/file version, `Build-MSI.ps1`, the WiX project default and the README badge. Keep `.sha256` release instructions unchanged.

- [ ] **Step 2: Update README**

Add:
- a Recovery confidence section: score grades, verification, drill, no-launch guarantee
- a Restore receipts section: verified vs launched, no-targets
- crash "up to N minutes" wording
- Notepad++ and Sublime open-document capture, including exclusions and limits
- new CLI commands in the command table
- 4.0.0 release notes at the top or release section

- [ ] **Step 3: Run the version consistency test**

Run: `Invoke-Pester -Path tests\SessionRecovery.Tests.ps1 -Output Detailed`
Expected: PASS, including `Release version consistency`.

- [ ] **Step 4: Commit**

```powershell
git add README.md src/SessionRecoveryLauncher.cs installer/Build-MSI.ps1 installer/SessionRecovery.Installer.wixproj packaging
git commit -m "docs: release recovery confidence 4.0"
```

---

### Task 14: Full verification and branch handoff

**Files:**
- No product files unless verification finds a defect.
- Test: all

- [ ] **Step 1: Run the full Pester suite**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -Command "Import-Module Pester -MinimumVersion 5.5; Invoke-Pester -Path tests -Output Detailed"
```

Expected: all tests pass, including the original 381.

- [ ] **Step 2: Run the nine-language UI audit at both sizes**

```powershell
powershell -File tests\Invoke-UiAudit.ps1 -Size 1024x661 -Scroll both -OutputRoot .\ui-audit\release-min
powershell -File tests\Invoke-UiAudit.ps1 -Size 1160x680 -Scroll both -OutputRoot .\ui-audit\release-normal
```

Expected: every page clean in all nine languages.

- [ ] **Step 3: Run the CLI smoke checks**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File src\Control-SessionRecovery.ps1 -Command status
powershell -NoProfile -ExecutionPolicy Bypass -File src\Control-SessionRecovery.ps1 -Command confidence
powershell -NoProfile -ExecutionPolicy Bypass -File src\Control-SessionRecovery.ps1 -Command drill
powershell -NoProfile -ExecutionPolicy Bypass -File src\Control-SessionRecovery.ps1 -Command verify
```

Expected: exit 0 and readable output.

- [ ] **Step 4: Build the MSI if the toolchain is available**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-MSI.ps1 -Version 4.0.0
```

Expected: `dist\SessionRecovery-4.0.0.msi` is produced. If .NET/WiX is unavailable, report it explicitly; do not claim the MSI passed.

- [ ] **Step 5: Review and commit any fixes**

Run `git status` and `git diff --check`. Commit only intended source, tests and docs. Do not commit `dist/`, `ui-audit/`, `test-data/` or screenshots unless they are intentional fixtures.

- [ ] **Step 6: Report**

Report the branch name, commits, test counts, UI audit results and any unverified check (for example MSI toolchain missing). Do not push or release unless the user asks.
