# Synthetic restore workflow contract

This is an internal simulation exercised by the same portable contract runner
as the viewer and format tests. No shipped caller or UI is wired to it. The
planner receives only a disposable fixture home supplied by the test, the
selected snapshot summary and caller-known synthetic installation ID. Ordinary
captures are refused. There is no process, file-opening, browser, network,
registry, scheduling or capture adapter. The recorder receives enums for a
fixed fictional test catalog, not command lines, paths, URLs or credentials.

- Review requires an exact byte fingerprint, a structurally verified source,
  no import or mismatched provenance, and a fixture marker. These are local
  consistency checks, not proof of authenticity. The fingerprint is checked
  again at admission, so replacing a file under the same name and timestamp
  defeats its old approval.
- Selection is exact: separate indices name an app, its selected documents,
  a folder, a browser profile or selected captured tabs within the profile.
  Invalid, unallowlisted, unsupported and partially mapped selections produce
  no runnable plan. Duplicate app/folder/document actions collapse; tabs
  deduplicate within the same profile unless the preference is off.
- Apps follow the existing preview's explicit launch priority, then unsaved
  work, then original order. Selected document actions follow their app;
  selected folders then selected browser profiles follow in capture order.
  Smart/Captured act only on explicitly selected captured tabs. Native is
  a separate choice, limited in the simulator to a single named profile per
  step. Neither mode silently falls back to more data.
- The plan is immutable. Explicit acceptance of its review ID must be bound
  to that exact review object and is single-use, including concurrent calls.
  The recorder stops at pause, cancellation, or the first false/exception
  outcome. Results distinguish completed from attempted mock steps and do
  not preserve exception text. No retries, rollback or compensation are
  inferred. Capture pause is shown separately from a simulation stop: the
  former never invalidates old captures or clears its marker.

Baseline comparison: the common PowerShell module in exact main
[`955b31a`](https://github.com/Bilalmesk/session-recovery/blob/955b31a51351937edb00b3ba3c62e8f369ece813/src/SessionRecovery.psm1)
and the published v4.0.1 commit
[`b4fb7e4`](https://github.com/Bilalmesk/session-recovery/blob/b4fb7e4be4018389e5ed0174831fc64894f48d0e/src/SessionRecovery.psm1)
provides the order and tab-dedup reference in `Get-SRLaunchOrder`,
`Restore-SRBrowser` and `Invoke-SRRestore`. This contract deliberately does
not reproduce forced relaunch, live-browser scanning, native fallback,
timed process waits or continuing dependent work after errors. It is not
verification of operating-system behavior. A real executor would require
a separately approved design with exact launch/file policy, current live
target verification and rollback before any integration.
