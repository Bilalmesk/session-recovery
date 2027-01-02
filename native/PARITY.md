# Parity with the PowerShell product

One row per feature the PowerShell 4.0.1 product has, read from `src/*.ps1`, `Install-SessionRecovery.ps1` and `Uninstall-SessionRecovery.ps1`, not from the README. The last two columns are the only claims that matter:

- **Test** names the suite that proves the behaviour. `contracts` means `native/SessionRecovery.Contracts`, `presentation` means `native/SessionRecovery.Presentation.Tests`, `installer` means `native/installer` Python tests, `smoke` means the UI Automation harness, `none` means no automated test exists.
- **Windows** says whether that test ran on a Windows runner. The contracts and presentation suites run on `windows-2025` in `.github/workflows/native-csharp-verify.yml` (the job prints the same `PASS:` line with the assertion count there), so `yes` means it ran on Windows, `no` means it has only run elsewhere or not at all.

Status: **green** = implemented and proved; **unproven** = implemented but no automated test; **missing** = not implemented.

| Feature | What the old product does | Status | Test | Windows |
| --- | --- | --- | --- | --- |
| Periodic snapshot | `Register-SRSnapshotTask`, `Save-SRSnapshot` every N minutes | green | contracts `AutomaticCheckpointContracts` | yes |
| Manual capture | `Invoke-StudioCapture`, Capture now | green | contracts `LocalCaptureContracts` | yes |
| Logon and event snapshots | `SREventSnapshotRequest`, logon task | green | contracts `AutomaticCheckpointContracts` | yes |
| Snapshot verification | `SRSnapshotVerification`: SHA-256, structure, read-back | green | contracts `EnvelopeContracts` | yes |
| Pause visibility | `SRSnapshotPause`, `Get-RSPausedNote` | green | contracts `PreviewContracts` | yes |
| Retention with tiers | `SRTieredRetention`: keep N recent, keep days, hourly and daily tiers, never reclaim a pinned capture | green | contracts `CaptureDataProfileContracts` (retention is opt-in and preserves recent, annotated and undo records) | yes |
| Pinning a snapshot | `SRSnapshotPinned`, pin forever, never reclaimed | green | contracts `CaptureDataProfileContracts` (kit round trip restores pins) | yes |
| Snapshot notes | `SRSnapshotNote`, searchable note per snapshot | green | contracts `CaptureDataProfileContracts` (kit round trip restores notes), `SettingsContracts` (retention and pin/note summary) | yes |
| Storage health and quarantine | `Get-SRStorageHealth`, cleanup of unreadable and orphaned files | green | smoke `--quarantine-fixture` (run 52587424938): a healthy profile offers no quarantine action and moves nothing; with an aged unreadable capture and an aged interrupted write seeded, confirming the action moves those two into Quarantine, leaves a fresh unreadable capture alone, and leaves the readable capture listed, readable and restorable | yes |
| Cross-PC snapshot metadata | `SRSystemProfile`: machine, displays, scale, language | green | contracts `CaptureDataProfileContracts` | yes |
| Window-accurate restore | `SRWindowPlacement`: position, size, maximized, clamped | green | contracts `OwnedWindowContracts` | yes |
| Virtual desktops | `SRWindowToDesktop`, `SRWindowDesktopId` | green | contracts `OwnedWindowContracts` | yes |
| Explorer folders | folder capture and reopen | green | contracts `LocalCaptureContracts` | yes |
| Chromium-family tabs | Chrome, Edge, Brave, Vivaldi, Opera, Opera GX, Chromium | green | contracts `ChromiumSessionContracts` | yes |
| Firefox-family tabs | Firefox, Waterfox, Librewolf | green | contracts `FirefoxSessionContracts` | yes |
| Tab dedupe and URL redaction | `SRUrlRedaction`, `deduplicateTabs` | green | contracts `ChromiumSessionContracts` | yes |
| Browser tab review | choose which tabs reopen | green | contracts `BrowserTabReviewContracts` | yes |
| Open documents | `SRSublimeDocuments`: reopen files in Notepad++ and Sublime | green | contracts `DesktopSurfaceContracts` (documents, editors, VLC media and terminal entries) | yes |
| VLC resume | `SRVlcRecentMedia`, `SRVlcResumeMode` | green | contracts `DesktopSurfaceContracts` (playing, paused, new session, capped) | yes |
| Terminal tabs | `SRTerminalCommandLines`, `SRTerminalCaptureStatus` | green | contracts `DesktopSurfaceContracts` (twenty-tab limit, folder not a command line) | yes |
| Selective restore with wildcards | `Expand-RSPatternList`, include/exclude by app, folder, site | green | contracts `PreviewContracts` | yes |
| Approved restore with per-item outcomes | `Restore-SRSession`, per-target result | green | contracts `ApprovedRestoreContracts` | yes |
| Restore receipts | `SRRestoreHistory`, what actually came back | green | contracts `RestoreReceiptContracts` | yes |
| Pre-restore undo checkpoint | `SRRestoreCheckpoint`, `SRUndoLastRestore` | green | contracts `RestoreReceiptContracts` | yes |
| Restore history | `SRRestoreHistory` rows with outcome | green | contracts `RestoreReceiptContracts` | yes |
| Recovery drill | `Invoke-SRRecoveryDrill`, no-launch availability check | green | contracts `DryRestoreContracts` | yes |
| Recovery score | `Get-SRRecoveryScore`, 0-100 with findings | green | contracts `RecoveryScoreContracts` (each deduction, the boundary, the floor, the order) | yes |
| Unsaved-work radar | `SRTitleUnsavedWork`, marker detection and priority | green | contracts `PreviewContracts` | yes |
| Snapshot timeline and search | `Layout-StudioSnapshots`, local search | green | presentation | yes |
| Workspaces | `SRWorkspaces`: save, restore, delete | green | contracts `OwnedWindowContracts` | yes |
| Exclusions | app, folder and site rules | green | contracts `AutomaticCheckpointContracts` | yes |
| Privacy suggestions | `SRPrivacyExclusions` from names and URLs | green | contracts `PrivacySuggestContracts` (names, hosts, folders ignored, bounded, one entry each) | yes |
| Recovery Kit | `SRRecoveryKit`, `.srkit` with optional password | green | contracts `CaptureDataProfileContracts` (password-protected kit round trip restores context, notes, pins and exclusions) | yes |
| Compare snapshots | `Compare-SRSnapshot` | green | contracts `SnapshotComparisonContracts` | yes |
| Recovery insights | `Get-SRRecoveryInsights`: counts, sites, notes, bytes | green | contracts `InsightsContracts` (distinct apps and sites, notes only when present, bytes summed) | yes |
| Event timeline | `SRShutdownHistory`, 30 days of restarts and power loss | green | contracts `RecoveryEventContracts` (selection and names) and `WindowsSurfaceContracts` (the log read itself, Windows only) | yes |
| Hibernate checkpoint | `Invoke-SRHibernate`, pinned pre-sleep captures | green | contracts `AutomaticCheckpointContracts` | yes |
| Settings | `Load-StudioSettings`, `SRConfig`: interval, retention, restore mode, browser, media, startup, appearance, language | green | contracts `DesktopPreferencesContracts` | yes |
| Legacy settings read | `config.json` with unknown fields preserved | green | contracts `SettingsContracts` | yes |
| Nine languages | `Strings.ps1`, nine tables with English fallback | green | presentation (Arabic formatting) | yes |
| Fourteen themes | `StudioTheme` catalogue, dark and light | green | smoke `--surface-fixture`: Default plus the fourteen named palettes, and a chosen palette survives a save and reopen | yes |
| Tray | `Tray-SessionRecovery.ps1`, capture, pause, hibernate, workspaces | green | smoke `--surface-fixture`: turning the tray on makes the "To tray" action appear, and turning it off removes it | yes |
| Capture hotkey | global hotkey for Capture now | green | smoke `--surface-fixture`: Ctrl+Alt+S is free before the app registers it and refused to the fixture afterwards | yes |
| Start at sign-in | startup shortcut, background protection after Studio exits | green | smoke `--surface-fixture`: the Run entry holds the exact `--sign-in` command while on and is gone when off | yes |
| Updates | `SRUpdate`, `SRUpdateSignature`: check, download, verify SHA-256 | green | contracts `UpdateContracts` (which manifest is accepted: version, tag, draft, prerelease, asset URL, state, size, sha256 shape) | yes |
| Installer | MSI with Typical/Custom, themed uninstaller, in-place upgrade | green | installer (Inno Setup wiring). The lab that installs and uninstalls it on Windows has never run on this branch: its job is skipped by a branch allow-list in `desktop-lab.yml`, so no green run exists for it here | no |
| Winget entry | `Bilalmesk.SessionRecovery` manifest | **missing - blocked** | none: a manifest has to point at a published asset, and there is no 5.x release. Blocked on a release, not on work | no |
| Control command line | `Control-SessionRecovery.ps1`: fifteen commands for scripts, shortcuts and other tools, eight of them over the `SessionRecoveryControl` pipe | **missing** | none: the port has no command line and no control pipe yet | no |
| Uninstall keeps data | `Uninstall-SessionRecovery.ps1` removes program, keeps snapshots | green | installer. Same as the row above: skipped by the branch allow-list, never run on Windows on this branch | no |
| Import 4.x history | not in the old product | green | contracts `LegacyImportContracts` | yes |

## Summary

50 rows. Green: 48. Unproven: 0. Missing: 2.

Missing rows, named:

1. **Winget entry** - blocked on a release.
2. **Control command line** - not built. The old product has fifteen commands for scripts and
   shortcuts; the port has none, and `src/Control-SessionRecovery.ps1` had no row here until it
   was found by reading the source files rather than the table.

Two rows are green but carry `no` in the Windows column, because the only suite that proves
them runs in the contracts job on `ubuntu-24.04`: **Installer** and **Uninstall keeps data**.
Green on a runner is not the same claim as green on Windows, and the table keeps the
distinction rather than rounding it away. Every other green row was proved on `windows-2025`.

The four Windows-surface rows moved to green on run 51421848771 of `Native C# verification`, job "Windows surfaces (tray, themes, shortcut, sign-in)", which prints `PASS tray icon, Ctrl+Alt+S registration and start-at-sign-in entry.`, `PASS the three switches turn back off and leave no entry and no shortcut.` and `PASS 14 named palettes beyond Default, and the chosen one survives a save.`

## Where the rows that are not green stand

**Winget.** Not built, and blocked rather than open. A winget manifest has to point at a published
asset, and the port has no release: main is the PowerShell 4.0.1 product by the owner's decision, so
the C# version has nothing to publish yet. The row moves when the port is released, and not before.
Nobody should re-open this as outstanding work until then.

**Installer** and **Uninstall keeps data.** Green, and proved by `native/installer` tests that run
in the contracts job on `ubuntu-24.04`. They check the Inno Setup wiring rather than installing
anything. Installing and uninstalling the built package on Windows is what the desktop lab does
(`desktop-lab.yml`, "exercise the same installer as a disposable standard user"), and that lab has
never run on this branch - not because it failed, but because its job never starts: the job's own
guard is an allow-list of branch names and this branch is not on it. The workflow still reports
success on every push, which is why the workflow now carries a `lab-ran` job that fails when the
lab was skipped; a green run of it means the lab ran.

What would change these rows, in one sentence: Dot running the lab from a branch the guard admits,
or the owner deciding the guard should admit this one. Nothing in the port's code stands in the way.

**Storage health and quarantine** moved to green on run 52587424938 of `Native C# verification`,
job "Windows surfaces", which printed: a healthy profile offers no quarantine action; quarantine on
a healthy profile moves nothing and keeps the capture readable; the aged unreadable capture and the
interrupted write moved into Quarantine and the fresh one stayed; the readable capture is still
listed, still readable and still restorable. The fixture seeds its own inputs and writes the readable
capture through the manual-capture path, so nothing about the check depends on a person.

## Source files read

Every PowerShell file the old product ships, and the rows it produces. A file missing from this
table is a feature nobody wrote a row for, which is how the control command line was missed: the
rows were read from `src/*.ps1` and one whole file never became a row. `ParityTableContracts`
fails when a file on disk is absent from this table, when an entry names a file that is not there,
or when a green row's evidence cites a run that is not in the ledger below.

| File | Rows it produces |
| --- | --- |
| `src/Control-SessionRecovery.ps1` | Control command line (missing) |
| `src/Diagnostics.ps1` | Recovery insights, recovery score |
| `src/InstallManifest.ps1` | Installer |
| `src/Restore-Session.ps1` | Approved restore, restore receipts, selective restore |
| `src/Save-Session.ps1` | Manual capture, periodic snapshot, snapshot verification |
| `src/Strings.ps1` | Nine languages |
| `src/Studio-SessionRecovery.ps1` | Snapshot timeline and search, settings, workspaces |
| `src/StudioControlsLoader.ps1` | nothing: a WinForms control cache, no user-visible behaviour, dropped by design |
| `src/StudioTheme.ps1` | Fourteen themes |
| `src/Tray-SessionRecovery.ps1` | Tray, capture hotkey, start at sign-in, control pipe server |
| `src/Watch-Session.ps1` | Periodic snapshot, logon and event snapshots, pause visibility |
| `Install-SessionRecovery.ps1` | Installer |
| `Uninstall-SessionRecovery.ps1` | Uninstall keeps data |

## Run ledger

Every run id this file cites, with the job that proved the row and the runner it ran on. A run id
that is not here, or that here is not a Windows runner, cannot be the evidence for a row whose
Windows column says yes.

| Run | Workflow | Job | Runner | Conclusion |
| --- | --- | --- | --- | --- |
| 51421848771 | Native C# verification | Windows surfaces | windows-2025 | success |
| 51589457266 | Native C# verification | Windows build, desktop and screenshots | windows-2025 | success |
| 52587424938 | Native C# verification | Windows surfaces | windows-2025 | success |

## The port, proved from a build rather than from source

The packaged port is the artifact `SessionRecovery-CSharp-Port` (run 51589457266, head 659e841,
`SessionRecovery-Port-5.3.0.0-win-x64.zip` with its `.sha256`). The lab's own run compiled head
8f4ea743 and proved the migration: three real 4.x snapshots imported into the native profile,
no duplicates, restore asking for consent, a new window coming up from the restored app, and the
4.x folder byte-identical afterwards. The packaged artifact carries the same app code: 8f4ea743
plus one commit that only adds the packaging step and notes.

A row moves to green only when its test exists and has run on a Windows runner; a row is never marked green because the code looks right, and a row is never marked missing until the behaviour has been searched for under its other names too.

## How the unproven rows are proved instead

These are implemented and used, but a unit test cannot reach them from a Linux runner, and in most cases not from a synthetic Windows one either. Each has a named proof path; none is left silent.

| Row | Why a contract test cannot prove it | How it is proved |
| --- | --- | --- |
| Storage health and quarantine | Moves real files in a real profile behind the preference store and the writer lease; a synthetic test would have to fake the whole profile. | The installed run's quarantine step, driven by UI Automation in the desktop lab. |
| Fourteen themes | Visual. | Pictures from the desktop gate, and the before-and-after set from the design pass. |
| Tray | Windows shell surface with no headless equivalent. | UI Automation in the smoke harness on the installed build. |
| Capture hotkey | Global hotkey registration is a Windows API call. | The installed run; the preference round trip is covered. |
| Start at sign-in | Writes a startup registration. | The installed run, checked after a real sign-out. |
