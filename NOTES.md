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

## A theme test must first prove it changed something

Studio has its own theme setting (System / Light / Dark), the session has one too, and
the fourteen colour palettes override both: any palette other than Default decides the
theme itself. Leave the palette on Aurora and every "combination" renders identically,
the test passes, and the conclusion is that the theme holds everywhere when in fact it
was never exercised.

So a theme run resets the palette to Default first, and then proves the setting did
something: measure the content area of each picture and fail if the app-light and
app-dark captures under the same system theme are the same picture. The `surfaces` job
photographs system light and dark each with app Light and Dark, prints the luminance of
each, and refuses to pass if a pair does not differ.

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

## The rail follows the design, not the session theme

A theme-dictionary lookup taken while the window is being built follows the session
theme, not the theme the app has been set to. That produced a pale rail with pale ink in
one of the four combinations and a dark one in another, so the same build looked right
and wrong depending on which picture you were shown. Both themes define the rail dark
(`#0B1119` in Dark, `#1B2752` in Light), so the rail now carries that pair itself and
only high contrast hands the choice back to Windows.

The four-combination pictures in the `surfaces` job are what caught it: system light and
dark each with app Light and Dark, with the app theme proved to change the picture.
