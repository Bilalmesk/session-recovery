# Native snapshot reader and dry review

This is an isolated read-only port, not an installer replacement or a restore
executor. Nothing in the existing launcher, Studio, tray, logon tasks or MSI
uses it. Build the core and run the contracts with the .NET 10 SDK:

```text
dotnet restore native/SessionRecovery.Contracts --locked-mode
dotnet run --project native/SessionRecovery.Contracts -c Release --no-restore
```

The test executable accepts **no user paths**. It creates one private synthetic
temporary folder and removes only that folder. On Windows, it also checks an
in-memory CurrentUser DPAPI round trip; elsewhere it explicitly skips that
one check. A warm-process synthetic scan time is diagnostic, not a comparison
with the Windows release.

## Contracts with 4.0.1 and the current PowerShell module

* `SnapshotReader.LoadAsync` receives a caller-selected directory and optional
  previously read installation ID. No default profile discovery, creating an
  installation ID, adopting old snapshots, or filesystem writes. Its background
  scan handles one source at a time; callers must cancel old loads, reject late
  replies and drop the prior catalog when switching homes.
* The reader fingerprints **stored** bytes with SHA-256, recognizes the five-byte
  SRDP1 envelope, unwraps with CurrentUser DPAPI and the legacy entropy, then
  detects gzip magic and UTF-8 BOM independently of extension. Unreadable,
  malformed, locked and unsupported files have explicit states; they do not
  disappear or hide the last readable session. Current preview limits: 64 MiB
  stored or expanded per capture, single gzip member, no linked files or linked
  snapshot directory. This assumes a trusted directory supplied by the app,
  not a sandbox for opening arbitrary user-supplied paths.
* The timeline uses capture time rather than file time. Login candidates are
  within the inclusive age limit and strictly earlier than logon minus two
  seconds. Names, paths, titles and URLs are searched locally in memory;
  no external URLs are resolved and no search cache is saved. Date and note
  matching are separate presentation/configuration responsibilities.
* A verified shape is not proof of a safe restore. Missing or contradictory
  provenance, explicit imports and warning rows require review. The hash is
  a change detector, not a signature. Unknown fields are untouched because
  there is no reserialization or migration.
* `ReadPreviewAsync` requests details only for the selected summary and rejects
  changed bytes. It projects counts, unsaved-work flags, supported window
  metadata, priority order, browser mode and workspace/remote types. It
  never probes any captured path, URL, remote service, registry or process.
  Duplicate launch preferences rank a target once; distinct captures retain
  their own indices. Priorities are exact names or executable leaves only.
  Selection/filtering, live availability, document resolution, browser dedupe,
  process waits and actual launch behavior are not implemented here.
* `CapturePause.Parse` interprets a marker supplied in memory, without cleaning
  up even an expired marker. Older markers can have no start time. A malformed
  expiry on a true pause is flagged, not treated as permission to resume.

Do not use these metadata rows as launch authorization. A future executor must
independently revalidate the selected source and current installation, validate
exact paths and parameters before probing or launching, present the full
confirmation for imported snapshots, and preserve recovery checkpoints and undo.
Run native desktop, accessibility, DPI, all-language, DPAPI, migration,
installer and rollback checks in a disposable Windows environment before any
cutover.
