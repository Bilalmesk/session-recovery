# Notes from the C# port

Short lessons that cost real time. Each one is here because it changed how the work
is done, not because it is interesting.

## A screenshot is evidence of one machine, not of the app

The same build showed a pale left rail on one Windows runner and a dark one on
another, and two people looking at the two pictures disagreed about what was on
screen. Neither picture was wrong: the rail took its background from the session's
system theme while the rest of the window took it from the app's own theme.

Two rules come out of it:

- A picture of a themed surface means nothing alone. Take it under both system
  themes (`HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`,
  `AppsUseLightTheme`) and keep both, which is what the `surfaces` job does.
- A surface that inherits its background from one theme and its ink from another
  will always be able to disagree with itself. Take both from the same pair
  (`StudioRail` and `StudioOnRail`), including the pane toggle and item states.

## A row is proved by a test that ran, not by code that looks right

`native/PARITY.md` marks a row green only when its test has run on a Windows runner.
Four rows sat unproven for hours because no contract can reach a tray icon, a global
hotkey or a Run key: they needed UI Automation against the desktop-test build, driven
by `--surface-fixture` in the smoke harness.

## The harness fails far more often than the app does

Four failures in the portable check in one evening were all harness: an exit code
that belonged to an earlier command, an elevation check that cannot mean anything on
a hosted runner (which signs in as an administrator), a missing checkout, and a step
long enough to hide all three. The fix was to move the whole check into
`installer/Test-Portable.ps1`, which prints one PASS line per step, checks each native
call's own exit code where it happens, refuses a stale extraction, and runs on a
desktop with a different `-Zip` path. A row that cannot be proved is worth less than
a row that does not exist.

## Look for the behaviour before building it

Two features were built twice because the behaviour already existed under another
name (`ArchivePlan` for storage health, `QuarantineUnavailable` for retention). Search
the codebase for what the old product did, under every name it could have, before
adding anything.
