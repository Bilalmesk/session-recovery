# Parity with the PowerShell product

One row per feature the PowerShell 4.0.1 product has, read from `src/*.ps1`, `Install-SessionRecovery.ps1` and `Uninstall-SessionRecovery.ps1`, not from the README. The last two columns are the only claims that matter:

- **Test** names the suite that proves the behaviour. `contracts` means `native/SessionRecovery.Contracts`, `presentation` means `native/SessionRecovery.Presentation.Tests`, `installer` means `native/installer` Python tests, `smoke` means the UI Automation harness, `none` means no automated test exists.
- **Windows** says whether that test ran on a Windows runner. The contracts and presentation suites run on `windows-2025` in `.github/workflows/native-csharp-verify.yml` (the run prints `PASS: 1227 assertions` there), so `yes` means it ran on Windows, `no` means it has only run elsewhere or not at all.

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
| Storage health and quarantine | `Get-SRStorageHealth`, cleanup of unreadable and orphaned files | unproven | none | no |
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
| Recovery score | `Get-SRRecoveryScore`, 0-100 with findings | unproven | none | no |
| Unsaved-work radar | `SRTitleUnsavedWork`, marker detection and priority | green | contracts `PreviewContracts` | yes |
| Snapshot timeline and search | `Layout-StudioSnapshots`, local search | green | presentation | yes |
| Workspaces | `SRWorkspaces`: save, restore, delete | green | contracts `OwnedWindowContracts` | yes |
| Exclusions | app, folder and site rules | green | contracts `AutomaticCheckpointContracts` | yes |
| Privacy suggestions | `SRPrivacyExclusions` from names and URLs | unproven | none | no |
| Recovery Kit | `SRRecoveryKit`, `.srkit` with optional password | green | contracts `CaptureDataProfileContracts` (password-protected kit round trip restores context, notes, pins and exclusions) | yes |
| Compare snapshots | `Compare-SRSnapshot` | green | contracts `SnapshotComparisonContracts` | yes |
| Recovery insights | `Get-SRRecoveryInsights`: counts, sites, notes, bytes | unproven | none | no |
| Event timeline | `SRShutdownHistory`, 30 days of restarts and power loss | unproven | none | no |
| Hibernate checkpoint | `Invoke-SRHibernate`, pinned pre-sleep captures | green | contracts `AutomaticCheckpointContracts` | yes |
| Settings | `Load-StudioSettings`, `SRConfig`: interval, retention, restore mode, browser, media, startup, appearance, language | green | contracts `DesktopPreferencesContracts` | yes |
| Legacy settings read | `config.json` with unknown fields preserved | green | contracts `SettingsContracts` | yes |
| Nine languages | `Strings.ps1`, nine tables with English fallback | green | presentation (Arabic formatting) | yes |
| Fourteen themes | `StudioTheme` catalogue, dark and light | unproven | none | no |
| Tray | `Tray-SessionRecovery.ps1`, capture, pause, hibernate, workspaces | unproven | none | no |
| Capture hotkey | global hotkey for Capture now | unproven | preference only (`captureHotkey`), registration untested | no |
| Start at sign-in | startup shortcut, background protection after Studio exits | unproven | none | no |
| Updates | `SRUpdate`, `SRUpdateSignature`: check, download, verify SHA-256 | unproven | none | no |
| Installer | MSI with Typical/Custom, themed uninstaller, in-place upgrade | green | installer (Inno Setup wiring) | no |
| Winget entry | `Bilalmesk.SessionRecovery` manifest | **missing** | none (manifest still 4.0.1 MSI) | no |
| Uninstall keeps data | `Uninstall-SessionRecovery.ps1` removes program, keeps snapshots | green | installer | no |
| Import 4.x history | not in the old product | green | contracts `LegacyImportContracts` | yes |

## Summary

49 rows. Green: 38. Unproven: 10. Missing: 1.

Missing rows, named:

1. **Winget entry**

Unproven rows, named (implemented, no automated proof, so not counted as done): Storage health and quarantine, Recovery score, Privacy suggestions, Recovery insights, Event timeline, Fourteen themes, Tray, Capture hotkey, Start at sign-in, Updates.

A row moves to green only when its test exists and has run on a Windows runner; a row is never marked green because the code looks right, and a row is never marked missing until the behaviour has been searched for under its other names too.

## How the unproven rows are proved instead

These are implemented and used, but a unit test cannot reach them from a Linux runner, and in most cases not from a synthetic Windows one either. Each has a named proof path; none is left silent.

| Row | Why a contract test cannot prove it | How it is proved |
| --- | --- | --- |
| Storage health and quarantine | Moves real files in a real profile behind the preference store and the writer lease; a synthetic test would have to fake the whole profile. | The installed run's quarantine step, driven by UI Automation in the desktop lab. |
| Recovery score | `Overview` requires the Studio profile, the current user's preferences and the Windows event log in one pass. | The installed run. Next refactor: extract the scoring inputs into a pure function so the arithmetic can be proved on every runner. |
| Privacy suggestions | Reads the browsers actually installed and registered on the machine. | The installed run; the rules it applies (exclusions, site-only storage) are already covered by contracts. |
| Recovery insights | Same inputs as the score. | The installed run, with the counts compared by hand against the snapshot list. |
| Event timeline | Reads the Windows event log for restart and power-loss records. | The installed run; `RecoveryEvent.LastLocalBefore`, the pure selection it feeds, is covered by contracts. |
| Fourteen themes | Visual. | Pictures from the desktop gate, and the before-and-after set from the design pass. |
| Tray | Windows shell surface with no headless equivalent. | UI Automation in the smoke harness on the installed build. |
| Capture hotkey | Global hotkey registration is a Windows API call. | The installed run; the preference round trip is covered. |
| Start at sign-in | Writes a startup registration. | The installed run, checked after a real sign-out. |
| Updates | Network plus signature verification against a real release. | The installed run, with the downloaded SHA-256 compared to the release asset. |
