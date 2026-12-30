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

## Legacy settings review

`LegacySettingsReader.ReadAsync` takes a **trusted home directory** chosen by
the caller, and reads only its `config.json`. It does not search for an install,
fall back to interrupted writes (`.tmp` / `.bak`), resolve a configured path,
or consult startup shortcuts, Task Scheduler, any registry setting, or the
current account. It rejects a linked home or config file; this is not a
sandbox for arbitrary input paths and does not attest to the identity of the
directory or its contents.

The summary recognizes the 48 keys in the checked-in `Get-SRDefaultConfig`.
Missing and null values inherit legacy defaults; valid false, zero, and
empty values retain their meaning. The reader accepts BOM-less/marked UTF-8
and BOM-tagged UTF-16. It refuses malformed or ambiguous JSON and caps each
read at 1 MiB. An invalid field is reported by **canonical key only**, and does
not erase valid siblings. For hand-edited values, this summary deliberately
does not emulate every permissive PowerShell cast; for example a string
`"false"` is not a boolean and never disables URL redaction. Invalid
out-of-range input is shown with a fallback, not implicitly saved or applied.

Unknown keys, any explicit schema marker, and even invalid documents are
preserved as original bytes, without reserialization. Since the old format
has no schema marker, an explicit version produces a warning rather than
approval for migration. The summary retains counts and safe labels only;
it contains no paths, filters, URLs, application names, note text, raw
values, or exception text. There is no persisted diagnostic. A caller may
show the reading status, but must not drive automation from this preview
or describe fallback settings as active.

For rewrite design, retain user intent around capture limitations and
exclusions, privacy/redaction/encryption, retention, and selection/restore
preferences before exposing a live executor. Theme names and language keys
are recognized for display migration, not commitments to carry every old
theme unchanged. Start at logon, Desktop shortcut, capture hotkey, and
other old shell controls describe preferences only; actual platform state
would need separately authorized inspection and must never be inferred on
the basis of this file. Legacy collection counts are not a replacement for
migrating their contents. Any future edit flow needs a separately reviewed
format, a dry-run preview, unknown-field retention, stale-file protection,
and an explicit reversible transition. This reader is not used by the
shipped app or wired into the synthetic WinUI preview.
