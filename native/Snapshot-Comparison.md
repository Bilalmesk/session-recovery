# Compare two saved snapshots

The native core can compare two exact, already-loaded legacy previews. It
returns the number of distinct applications, Explorer folders, browser URLs
and developer-workspace folders added to or removed from the older capture.
These are differences in captured records, not live application or tab activity.

This is a core capability, not a visible Studio feature. The
[v4.0.1 picker](https://github.com/Bilalmesk/session-recovery/blob/b4fb7e4be4018389e5ed0174831fc64894f48d0e/src/Studio-SessionRecovery.ps1#L2233-L2303)
selects an older reference. Its
[helper](https://github.com/Bilalmesk/session-recovery/blob/b4fb7e4be4018389e5ed0174831fc64894f48d0e/src/SessionRecovery.psm1#L4953-L5019)
uses app display names first and reports workspace folders under different
field names than the old picker expects. The native result uses one typed
workspace field and intentionally does not reproduce names or paths.

## Data and limits

- Opt in with ReadComparablePreviewAsync, which uses the existing exact preview reader. The same parsed
  content and stored SHA-256 determine which bytes belong to the selected
  preview, not which objects to trust or restore. Comparison itself performs
  no I/O. The default preview path does not build comparison identities.
- Both snapshots must pass existing local preview checks without warnings, have
  the same installation stamp, and have strictly ordered capture instants.
  Comparison requires an ISO timestamp with seconds ending in explicit Z or ±HH:mm. A
  missing or unknown offset is unavailable, even if ordinary preview still
  displays a date. Different offsets representing the same instant are not
  earlier or later. The
  stamp is a comparison namespace, not proof of authenticity; a copied or
  modified capture is not authenticated by this service. A changed selection,
  import, or rejected preview cannot produce a comparison.
- App and folder membership uses literal qualified drive paths or conventional
  Windows UNC paths. The validator does not probe them. It rejects malformed
  server/share or path segments, relative paths, alternate data streams, device
  or IPC namespaces, reserved DOS names, forbidden characters, and segments ending in
  a dot or space. It uses a conservative 255 UTF-16-unit component limit, not
  a filesystem volume check. This follows a conservative subset of the
  [Windows naming rules](https://learn.microsoft.com/en-us/windows/win32/fileio/naming-a-file);
  it does not prove that Windows can open a path. Tab membership
  uses the literal stored absolute URL across all browsers, rejecting malformed
  original URL text rather than accepting the parser's repaired version. It ignores captured
  titles, profiles and order. Developer workspaces use literal recorded folder
  paths. Duplicates within each category count once. Nothing resolves paths or
  URLs, compares filenames or redacted labels, folds case, or tries to link
  aliases. A casing change can therefore count as a change, and URLs already
  redacted to the same value are indistinguishable. A difference does not mean
  a program, tab or folder actually opened or closed between the two captures.
- Membership keys are private, in-memory and keyed per process; only counts
  reach the comparison result. A missing, malformed, ambiguous or over-budget
  category is unavailable, not empty. Each category visits at most 10,000
  entries, hashes at most 1,048,576 characters in total, and allows individual
  identities of up to 8,192 characters. Empty arrays are valid and can report
  zero changes.

## Studio follow-up

Provide an English/Arabic **Compare with an older snapshot** action in the
timeline details. Do not select a reference automatically. Use the already
selected catalog rows and the exact preview reader for only that selected pair.
Cancel and discard an old request when either selection changes or the panel
closes. Present a compact four-row added/removed grid; show **Unavailable**
instead of zero for unknown categories. Keep focus in the comparison panel
and return it to the originating action on Escape. Before exposing the action,
verify English and Arabic on native WinUI, including replaced sources, late
responses, keyboard flow, and the source bytes remaining unchanged.
