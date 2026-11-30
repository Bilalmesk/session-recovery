# Session Recovery 4.0 — Recovery Confidence Design

- **Date:** 2026-11-29
- **Status:** Approved (2026-11-29)
- **Owner:** Bilal
- **Baseline:** 3.1.0, 381/381 Pester tests green

## Intent and why

Session Recovery already reopens apps, folders, browser tabs, terminals, dev workspaces and media. The missing layer is **trust**. A user cannot currently answer:

- Is my newest snapshot readable and complete?
- If I crashed right now, how much work would I lose?
- Which parts of this snapshot will actually come back on *this* PC?
- Did the restore I just ran really bring my desktop back?

The upgrade moves the product from **"we captured something"** to **"we can prove what will come back, what will not, and why."** It also deepens what a verified restore contains by reopening open documents in two popular editors.

## Goals

1. **Snapshot verification.** Every snapshot can be checked for readability, structural validity, and a stable SHA-256 fingerprint. The newest snapshot is verified after every save.
2. **One recovery score.** A 0–100 score with named, explainable findings and fixes. The same score appears on the Dashboard, in Diagnostics, and in the CLI.
3. **Recovery drill.** A dry run of the newest snapshot that reports exactly which apps, folders, documents, tabs and dev workspaces are restorable on this PC, without launching anything.
4. **Crash forensics.** Correlate the last unexpected shutdown with the newest snapshot taken before it, and show the recovery point and estimated data-loss window.
5. **Restore receipts.** After a restore, record what was expected, what was observed, and what is missing. Show it in restore history, Diagnostics and the CLI.
6. **Capture depth.** Reopen open documents in Notepad++ and Sublime Text, with privacy exclusions and honest "launched, not verified" labeling.
7. **Product experience.** The Dashboard ring becomes the recovery score; Diagnostics gets a confidence panel and a recovery-drill card; the CLI gains `confidence`, `drill` and `verify`; every new string ships in all nine languages.

## Non-goals

- UWP/Store or elevated app restoration. They remain documented limitations.
- Unsaved editor buffers, passwords, form data or process memory.
- Cloud sync, telemetry, AI features or network calls.
- Browser tab groups, pinned-tab restoration, or new browser engines.
- A full Studio visual redesign or a new top-level page.
- Guaranteed recovery. The score is evidence-based, not a promise.

## Anti-goals

- A score that turns green because a file exists even though its targets cannot restore.
- A drill that launches apps, opens windows, or changes the desktop.
- Parsing the whole snapshot store on every Dashboard refresh or Studio start **for the new confidence probes**. The existing Studio data load and Diagnostics storage scan stay as they are in 4.0; this release does not refactor the storage layer.
- New unlocalized strings, clipped layouts, or silently swallowed verification errors.
- Treating "process started" as proof that documents or tabs came back.

## Constraints

- Windows PowerShell 5.1 only; no external modules, no network.
- Snapshot schema stays backwards compatible (`schemaVersion` 1; new fields optional).
- All UI strings must exist in English, Arabic, French, Spanish, German, Portuguese, Russian, Chinese and Turkish.
- CI must keep passing: parse check, Pester suite, nine-language layout audit at 1024×661 and 1160×680, MSI build and installer smoke test.
- Per-user, no admin, no scheduled-task changes.
- Privacy: document paths are sensitive and must obey `excludeFolders`; nothing new leaves the PC.
- Performance: Dashboard refresh may verify the newest snapshot only; full-store verification is explicit; no new background scanning.

## Approaches considered

| Approach | What it delivers | Trade-off |
|---|---|---|
| **A. Recovery Confidence (chosen)** | Verification, score, drill, forensics, receipts, plus document capture and a confidence UX | One coherent release; more integration points, but every piece reinforces trust |
| B. Capture Depth first | UWP/elevated apps, document sessions, tab groups | Deepens what can return, but users still cannot tell whether it will work |
| C. Product Experience first | New navigation, onboarding, command palette, animations | Feels newer without making recovery more trustworthy or deeper |

A wins because the trust gap is the product's weakest link. It also lets capture depth and product experience land as visible parts of the same story rather than three unrelated efforts.

## How it works

### 1. Snapshot verification

**Pure shape check — `Test-SRSnapshotShape`**

Input: a parsed snapshot object. Output:

```
Status   : 'verified' | 'warning' | 'corrupt'
Issues   : [{ Code, Severity, Detail }]
Counts   : { Apps, Folders, Browsers, Tabs, Documents }
```

Checks:

- non-null object; `capturedAt` parses; not more than 5 minutes in the future
- `schemaVersion` present (warning if absent)
- `apps`, `explorer`, `browsers` are arrays
- app entries have a non-empty `exe`; browser profiles have tab arrays
- `stats` counts match the actual arrays where present (warning, not corrupt)
- `stateHash` present (warning if absent)
- `apps[].documents`, when present, is an array of strings

A structurally readable snapshot with warnings is `warning`; an unparseable/missing file or an object without a usable `capturedAt` is `corrupt`.

**File verification — `Get-SRSnapshotVerification -Path`**

- Reads bytes, computes SHA-256, handles plain, gzip and DPAPI-encrypted snapshots through the existing `Read-SRSnapshotFile`.
- Returns `Path`, `Name`, `Bytes`, `Sha256`, `CapturedAt`, `Status`, `Issues`, `Counts`, `VerifiedAt`.
- DPAPI failure on another Windows account is `corrupt` with a clear reason; it is never silently skipped.
- Missing file is `corrupt`.

**Store verification — `Get-SRSnapshotStoreVerification -MaxFiles 0`**

- `0` verifies every snapshot; a positive value verifies the newest N.
- Returns `Total`, `Verified`, `Warnings`, `Corrupt`, `Bytes`, `Items`, `VerifiedAt`.
- Used by the CLI `verify`, the Diagnostics "Verify snapshots" action, and the read-back after save.

**Newest snapshot authority**

"Newest" must never hide a broken file. The confidence layer uses a file-level inventory (`Get-SRSnapshotFiles`, ordered by `LastWriteTime` descending) for the newest file, and the parsed `capturedAt` values only for content ordering and age.

- `SnapshotFileCount` counts every `session-*.json*` file, readable or not.
- If the newest file is unreadable, the finding is `CorruptLatest`, even when older readable snapshots exist. The score is capped at 40 in that state.
- If files exist but none parse, the finding is `CorruptLatest` (not `NoSnapshots`) and the score is 0.
- `NoSnapshots` fires only when there are zero snapshot files.
- Age and staleness use the newest **readable** snapshot, found by walking newest-first only until a file parses; the newest readable lookup never parses the whole store.
- The drill defaults to the newest readable snapshot. If a newer unreadable file exists, the drill reports `Source = 'newest-readable'`, `NewerUnreadable = true`, and names the skipped file; it never silently pretends to have checked the broken newest file.

**Save read-back**

`Save-SRSnapshot` verifies the published file after the atomic move. A failure is logged at ERROR with the specific reason; the snapshot file is not deleted, because a partially readable file may still be salvageable and the user must see it. The save still returns the path so existing callers do not break; the readiness score will flag the file on the next refresh.

### 2. Recovery readiness score

**Pure calculation — `Get-SRRecoveryReadiness`**

Inputs are explicit so tests never depend on the live PC:

```
SnapshotFileCount, NewestSnapshotUnreadable,
LatestSnapshotAt, IntervalMinutes, MaxRestoreAgeHours,
Paused, ScheduleMode, ConfigValid, LatestVerificationStatus,
StorageIssues, FreeDiskMB, LastRestore, Now
```

Starts at 100 and applies deductions:

| Finding | Severity | Points |
|---|---|---|
| `NoSnapshots` | critical | score becomes 0 |
| `CorruptLatest` | critical | −60 |
| `SnapshotWarning` | warning | −15 |
| `StaleSnapshot` (older than 2.5× interval) | warning | −20 |
| `VeryStaleSnapshot` (older than 24 h) | critical | additional −20 |
| `BeyondRestoreAge` (older than `maxRestoreAgeHours`) | critical | additional −20 |
| `Paused` | critical | −35 |
| `BackgroundStopped` | warning | −25 |
| `ConfigInvalid` | warning | −20 |
| `StorageIssues` | warning | −10 |
| `LowDisk` (< 200 MB) | warning | −15 |
| `LowDiskCritical` (< 50 MB) | critical | additional −15 |
| `LastRestoreFailed` | warning | −15 |
| `RestoreIncomplete` | warning | −10 |
| `NoRestoreTest` | info | 0 |
| `CrashNoRecoveryPoint` | info | 0 |
| `CrashRecoveryPoint` | info | 0 |

Crash findings are **context, not deductions**. The score answers "if I crashed right now", so an old crash must not permanently lower a setup that has since been fixed. Unknown inputs (for example storage health not loaded yet) are not penalized. The score is clamped to 0–100.

**Score interaction rules**

- `NoSnapshots` applies only when the snapshot folder contains zero snapshot files.
- `CorruptLatest` applies when the newest file is unreadable, or when files exist but none are readable. In the first case the score is capped at 40; in the second it is 0.
- `Paused` suppresses `BackgroundStopped` and all staleness findings. The user chose to pause; the score should say "paused", not punish the same choice three times.
- `BackgroundStopped` applies only when `ScheduleMode` is `Not running`. `Scheduled tasks + tray`, `Scheduled tasks`, `Background tray` and `Startup watcher` count as running. `Unknown` produces no finding.
- Staleness is evaluated only while a background driver is running. In `Not running` mode, `BackgroundStopped` is the finding; comparing against `snapshotIntervalMinutes` would be misleading because no interval is active.
- `StorageIssues` is evaluated only when storage health is known. An unknown value is not a pass and not a failure.
- `LowDisk` uses the snapshot drive's free space; less than 200 MB is a warning, less than 50 MB is critical (additional −15).
- `LastRestoreFailed` and `RestoreIncomplete` look at the newest restore-history entry only.


Grades:

- 90–100 **Excellent** — ready to recover
- 75–89 **Good** — mostly ready
- 55–74 **Fair** — recovery needs attention
- 30–54 **Poor** — recovery is at risk
- 0–29 **Critical** — not ready

Output:

```
Score, Grade, Findings[{ Code, Severity, Points, Arg }], EvaluatedAt
```

**Context wrapper — `Get-SRRecoveryReadinessContext`**

Gathers the live values for Studio/Diagnostics/CLI:

- snapshot file inventory (`Get-SRSnapshotFiles`) and the newest readable snapshot, without a full-store parse
- pause marker
- tray/task state (`Get-StudioTrayState` in Studio, `Get-SRDiagnostics` data elsewhere)
- config validity
- latest verification (cached by path + last-write time)
- storage health only when already available, otherwise unknown
- free disk space
- latest restore history entry
- crash insight for the latest unexpected shutdown

The wrapper takes explicit optional inputs (`SnapshotFileCount`, `LatestSnapshotAt`, `NewestSnapshotUnreadable`, `Config`, `Paused`, `ScheduleMode`, `ConfigValid`, `StorageHealth`, `LastRestore`, `Shutdown`, `FreeDiskMB`, `LatestVerification`) so Diagnostics can reuse the work it already did instead of reading the store twice. A null `StorageHealth` means "unknown" and must not be scored. Verification is cached in memory by `Path + LastWriteTimeUtc + Length`; the cache is invalidated when the file changes and never persisted.

`LatestVerificationStatus` is `verified`, `warning`, `corrupt` or `unknown`. `unknown` means the newest file has not been checked yet, not that it is bad.

**One score, one algorithm**

All three surfaces call `Get-SRRecoveryReadiness` with explicit inputs; no surface reimplements the arithmetic.

- Diagnostics and CLI pass the storage health they already computed, the latest restore entry and the verification result.
- Dashboard passes storage health only from a loaded Diagnostics result; otherwise it is `unknown` and the score is marked **provisional** in the UI. When Diagnostics finishes loading, the Dashboard refreshes the score and removes the provisional marker.
- Dashboard uses `Get-StudioTrayState`, whose cache is 30 seconds. Diagnostics may see a newer tray/task state. That can change the score between surfaces for at most one cache window; the algorithm and findings are identical.
- A probe that is unknown is never scored. Tests assert identical output for identical inputs, not identical live probes.

### 3. Recovery drill

**`Get-SRRecoveryDrill`**

Input: one snapshot entry (defaults to newest readable), optional `Config`, optional `RunningCheck` scriptblock for tests.

Builds a restore plan with `New-SRRestorePlan -All` and applies the same gates as a real restore:

- `restoreBrowsers = false` removes browsers.
- `defaultTabMode = None` removes browsers; other tab modes are reported.
- A snapshot older than `maxRestoreAgeHours` is a fatal blocker (`SnapshotTooOld`).
- An imported snapshot is a warning (`ImportedSnapshotNeedsConfirmation`); it is not a silent pass, and headless restore would require `-AllowImportedSnapshot`.
- Pause, background state and the current desktop's running processes do not change what the snapshot contains; they are not drill gates.

It checks:

- **Apps:** executable exists, passes `Test-SRRestoreExecutable`, arguments pass `Test-SRRestoreArgumentList` **unless valid documents replace them**, documents (when present) exist and pass local-path validation; classify `ready`, `already-running`, `missing` or `blocked`.
- **Folders:** exists → `ready`; missing → `warning`.
- **Browsers:** executable exists → `ready`; missing → `warning`; tab count reported.
- **Dev workspaces:** folders exist; terminal is installed → `ready` / `warning`.
- **Remote sessions:** PuTTY/RDP target present → `ready` / `warning`.

Output:

```
Ready            : bool
Total            : int
Restorable       : int
Blocked          : int
Warnings         : int
Items            : [{ Kind, Name, State, Reason, Documents }]
Blockers         : [{ Kind, Name, Reason }]
DataLossMinutes  : now − snapshot.capturedAt
SnapshotAt       : ISO timestamp
Source           : 'newest-readable' | 'explicit'
NewerUnreadable  : bool
SkippedFile      : string
GeneratedAt      : ISO timestamp
```

**Verdict rules**

- A **fatal blocker** is one of: unreadable selected snapshot, `SnapshotTooOld`, no restorable targets at all, or every captured app is `blocked`/`missing` while the snapshot contained at least one app.
- A single missing app, folder, document or browser executable is an item-level `blocked`/`missing`/`warning`, not a fatal blocker by itself.
- `Ready` is true only when there is at least one restorable target and zero fatal blockers.
- `Blockers` holds fatal blockers only. `Blocked` counts item-level blocked/missing apps, so a snapshot can be `Ready = true` with `Blocked = 2` when other apps, folders or tabs survive. The UI must show both numbers; it must not hide the missing items behind a green verdict.
- A snapshot containing only folders can be `Ready` (the folders are restorable), but the summary says "folders only" so it is not mistaken for a full desktop restore.
- The drill never launches anything.

### 4. Crash forensics

**`Get-SRCrashInsight`**

Input: `Crash` (from `Get-SRLastShutdownReason`) and snapshot file entries.

The function walks snapshot files newest-first and parses only until it finds the recovery point; it does not parse the whole store just to render a crash line.

Output:

```
Kind                : 'crash' | 'clean' | 'unknown'
At                  : event timestamp
Basis               : 'event-time'
RecoveryPointAt     : newest snapshot at or before the crash event
RecoverySnapshot    : file name
LossMinutes         : crash event − recovery point, rounded
LossIsUpperBound    : true
Available           : bool
NewerSnapshotAt     : newest snapshot after the crash, or null
IsRecent            : within 7 days
```

- Kernel-Power 41 and event 6008 are written at the **next boot**, so `At` can be later than the real power loss. The result is therefore labeled "up to N minutes" in UI/CLI; it never claims an exact crash time.
- `Get-SRCrashInsight` does not try to parse localized event messages for a shutdown timestamp. That would be fragile across languages and is out of scope.
- No crash or no crash timestamp → `Available = false`.
- No snapshot before the crash → `Available = false` with `Reason = 'NoSnapshotBeforeCrash'`.
- The Dashboard shows a short crash line only when the crash is recent; Diagnostics and CLI show the full result, including the "up to" qualifier.
- Crash findings are context, not score deductions. The readiness input does not include `ShutdownCapture`; shutdown-capture history remains an informational Diagnostics row.
- The event-log reading stays local and read-only.

### 5. Restore receipts

**`Wait-SRRestoreVerification -Plan -Results -TimeoutSeconds 12`**

`Invoke-SRRestore` gains one internal result field, `Disposition`, without changing `Target`, `Started` or `Message`:

- `started` — the process was launched
- `already-running` — the target process was already present
- `skipped` — console, unsafe, or configuration skip
- `failed` — launch failed
- `no-process` — folder, terminal tab, document-only or other non-process target

- Expected targets: apps and browsers whose result disposition is `started` or `already-running`.
- Polls `Test-SRExeRunning` every 1 second until all expected processes are present or the timeout expires.
- Returns:

```
Expected            : int
Verified            : int
Missing             : [names]
VerifiedAt          : ISO timestamp
DurationMs          : int
Status              : 'verified' | 'partial' | 'unverified' | 'no-targets'
```

- `Expected = 0` → `Status = 'no-targets'`. This is normal for folder-only snapshots or a restore where every target was already present and no new process was needed.
- `Status = 'unverified'` means the check could not run (for example, an unexpected error), not that nothing came back.
- Folders, tabs, terminal tabs and documents are reported as **launched** based on the restore result, not as verified. The UI must not claim more than process presence proves.
- Called by the interactive and headless restore paths after `Invoke-SRRestore`; `Invoke-SRRestore` itself keeps its current return shape.
- The receipt is passed to `Save-RSRestoreHistory` and stored via extended `Add-SRRestoreHistory` fields: `Verified` (bool), `VerificationStatus` (string), `Expected`, `VerifiedCount`, `MissingTargets`, `VerifiedAt`.
- Old history entries without these fields are shown as "Not checked", never as failures. A checked restore with `Expected = 0` is shown as "No process targets", not as "Not checked".

### 6. Document capture

**Notepad++ — `Get-SRNotepadPlusDocuments`**

- Reads `%APPDATA%\Notepad++\session.xml` only when a `notepad++` process is running.
- Extracts `File/@filename` values, skips empty/untitled entries, resolves paths, keeps existing files, deduplicates, caps at 50.
- Missing session file → empty list, debug log only.

**Sublime Text — `Get-SRSublimeDocuments`**

- Searches `%APPDATA%\Sublime Text*\Local\Auto Save Session.sublime_session` and `Session.sublime_session`, only when `sublime_text` is running.
- Extracts `"file": "..."` values, unescapes JSON path separators, keeps existing files, deduplicates, caps at 50.
- Missing session file → empty list, debug log only.

**Attachment**

- `Get-SRApplications` attaches `documents = @('C:\...')` to a captured app when its executable leaf is `notepad++` or `sublime_text`. Readers run at most once per capture.
- `New-SRSnapshot` removes any document path matching `excludeFolders` before writing, so excluded work never reaches disk.
- Old snapshots without `documents` behave exactly as before.

**Restore**

- `Get-SRDocumentLaunchArguments -App -BaseArguments` returns document paths for supported editors after validating each path stays on a local fixed drive and exists; it deduplicates, caps at 50 paths, and stops before the Windows command-line budget (about 7,000 characters total).
- When at least one captured document still exists, those documents replace the captured command line for Notepad++ and Sublime Text. Captured switches/project arguments are not replayed, because the document set is the payload and replaying both can duplicate files or drop the wrong ones.
- When documents were captured but none still exist, restore falls back to the captured arguments when they pass validation; otherwise it launches the editor bare so the app still returns. The result message says how many documents were reopened and how many were missing.
- If the editor is already running and valid documents exist, restore bypasses the normal "already running" skip so the files open in the existing instance. If no valid documents exist, the normal already-running behavior applies and nothing is launched.
- `Start-SRApplication` must not fail the app merely because the original captured arguments contain a switch that `Test-SRRestoreArgumentList` would reject when valid documents replace them. Unsafe document paths still block the app.
- Non-editor apps are unchanged.
- The drill reports missing documents as warnings; the receipt marks documents as launched, not verified.


### 7. Product experience

**Dashboard**

- The hero ring becomes the recovery score: center text = score, caption = `RECOVERY SCORE`, color by grade.
- Badge/title follow the grade: `PROTECTED` / `ATTENTION` / `AT RISK`.
- Hero subtitle shows the highest-priority finding; the last-snapshot and next-snapshot lines stay.
- A recent crash replaces the subtitle with the recovery point and loss window.
- No full-store parse on refresh: verify the newest snapshot only; cache by path + last-write time. Storage health is used only if Diagnostics already loaded it.

**Diagnostics**

- The existing health card becomes the **Recovery confidence** card: score ring, grade, top findings, and a `Verify snapshots` action.
- A new **Recovery drill** card below it: summary, up to five blockers/warnings, and a `Run recovery drill` button. Running it never launches anything.
- The restore history rows show `Verified X/Y` or `Not verified`.
- The timeline remains; a recent crash line uses the crash insight.

**CLI**

```
Control-SessionRecovery.ps1 -Command confidence
Control-SessionRecovery.ps1 -Command drill
Control-SessionRecovery.ps1 -Command verify
```

- `confidence`: score, grade, findings.
- `drill`: readiness, counts, blockers, warnings, data-loss exposure.
- `verify`: store counts and each corrupt/warning file.
- Commands are local, read-only and safe in scripts.

**Localization**

All new strings are added to the English master table and all eight translations. Dynamic paths and app names are not translated. UI audit at both standard sizes is the gate.

## Test strategy

New `tests/RecoveryConfidence.Tests.ps1` with Pester 5:

1. **Shape:** valid, missing fields, bad/future timestamps, stats mismatch, unreadable object.
2. **Verification:** plain JSON, gzip, malformed JSON, missing file, DPAPI failure (mocked), SHA-256 stability.
3. **Store verification:** mixed good/warning/corrupt files, `MaxFiles` limit, counts and bytes.
4. **Readiness:** no files vs unreadable newest vs all unreadable; fresh, stale, very stale, beyond age; paused + background stopped interaction; background stopped suppresses staleness; config invalid, corrupt latest, warning latest, storage issues, low/critical disk, last restore failed/incomplete; crash findings are informational only; score bounds, cap and grade thresholds.
5. **Drill:** temp executables/folders/documents; missing exe; blocked exe; missing folder; missing document; browser; terminal; imported snapshot warning; `restoreBrowsers=false`; `defaultTabMode=None`; `maxRestoreAgeHours`; all apps missing but folders survive; folders-only snapshot; no launching (assert `RunningCheck` mock only).
6. **Crash insight:** before/after snapshots, no crash, no snapshot before, recent flag, loss minutes, event-time upper-bound labeling.
7. **Document capture:** Notepad++ XML fixture, Sublime session fixture, dedupe, missing files, cap, exclusion filtering.
8. **Document launch args:** supported editors, unsafe path rejection, cap, command-line budget, all-documents-missing fallback, already-running bypass, non-editor unchanged.
9. **Restore verification:** all present, partial, timeout/unverified, expected 0 → `no-targets`, already-running app, old history without fields vs checked-zero.
10. **History round-trip:** extended `VerificationStatus` fields persist and old entries still parse as "not checked".

Existing 381 tests must remain green. Additional checks:

- `Invoke-Pester -Path tests` all green.
- Nine-language layout audit at 1024×661 and 1160×680.
- `Restore-Session.ps1 -DryRun` still prints a plan.
- `Control-SessionRecovery.ps1 -Command status` still answers.
- New CLI commands run against isolated test data.
- MSI build if the toolchain is available.

## Rollout

1. **Pure core + tests** — shape, verification, readiness, crash insight, drill, document readers, launch args, restore verification matcher.
2. **Integration** — save read-back, diagnostics enrichment, history fields, restore callers.
3. **UI** — Dashboard score, Diagnostics confidence + drill cards, strings in nine languages, layout audit.
4. **CLI/docs/version** — commands, README, version 4.0.0, release notes.
5. **Verification** — full suite, UI audit, dry-run, smoke test where possible.

No feature flag. The new fields are optional; old snapshots and configs keep working.

## Decisions made during design review

These were the open questions a builder would otherwise have to guess:

1. **Newest snapshot authority.** File inventory by `LastWriteTime` decides "newest" for verification; a corrupt newest is `CorruptLatest`, never hidden behind an older readable snapshot.
2. **Storage refactor scope.** The "no full-store parse" rule applies to the new confidence probes, not to the existing Studio data load or Diagnostics storage scan. No storage-layer refactor in 4.0.
3. **Drill verdict.** `Ready` requires at least one restorable target and zero fatal blockers. Missing individual apps are item-level `Blocked`, not fatal, unless every captured app is gone. Folders-only snapshots can be ready and are labeled as such.
4. **Pause/background/staleness.** `Paused` suppresses `BackgroundStopped` and staleness. `BackgroundStopped` applies only to `Not running`; staleness is evaluated only while a background driver runs.
5. **Receipts.** `Invoke-SRRestore` adds a `Disposition` field. Expected targets are `started`/`already-running`; zero expected is `no-targets`; old history is "not checked", not "failed".
6. **Crash time.** Event timestamps are upper bounds written at next boot; the UI says "up to N minutes" and never claims an exact crash instant.
7. **Drill gates.** The drill applies the real restore gates (`restoreBrowsers`, `defaultTabMode`, `maxRestoreAgeHours`) and warns about imported snapshots.
8. **One score.** All surfaces use the same algorithm and explicit inputs. Dashboard may show a provisional score until storage health is known; it never invents a pass.
9. **Documents.** Valid documents replace captured arguments for the two supported editors; all-missing documents fall back to captured args, then bare launch. An already-running editor receives the documents instead of being skipped. No document content is ever read.

## Risks and mitigations

| Risk | Mitigation |
|---|---|
| Score looks arbitrary | Publish weights, show findings and points, test every branch |
| Verification is slow on a large store | Verify newest by default; full verify only on explicit action |
| Drill false negatives | Missing folders/documents are warnings; a missing executable is item-level blocked, fatal only when it leaves no restorable target |
| Slow apps cause restore receipts to miss | 12-second cap, early exit when all found; label partial honestly |
| Document session files stale | Only read when the editor is running; verify each path exists; cap 50 |
| Privacy leak through document paths | Apply `excludeFolders` before write; never read document contents |
| Long translations overflow | Nine-language audit at both sizes; short labels and wrapping |
| DPAPI snapshots on another account | Report corrupt with a clear "different Windows account" reason; do not quarantine automatically |
| New warnings on every Dashboard refresh | Cache verification by path + last-write time; no full store scan |

## What is left to the builder

- Exact score weights may be tuned after seeing real snapshots, as long as the table and tests stay coherent.
- The drill summary layout may use a label, list, or compact card; the requirement is no launching and at most five visible blockers.
- Verification may cache in memory; no on-disk index is required.
- The 4.0.0 version bump and release notes are part of the release, not the core logic.
- UWP/elevated apps, tab groups and unsaved buffers remain out of scope for this release.
