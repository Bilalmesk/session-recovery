# Windows timeline preview

An isolated, unpackaged WinUI 3 preview. This is **not** a migration or a replacement
for Studio. It reads four synthetic v1 snapshots copied alongside this executable.
Keep that folder synthetic. It never selects the installed recovery home, loads user
settings, writes a snapshot, invokes a restore, starts the tray, or registers a task.

## Reproduce

Run from the repository root with .NET SDK 10.0.405 or compatible .NET 10 SDK.
The presentation tests run on Linux and Windows. They exercise the actual v1
reader with the preview files, not an imitation of its return values.

~~~powershell
dotnet restore native/SessionRecovery.Presentation.Tests --locked-mode
dotnet run --project native/SessionRecovery.Presentation.Tests -c Release --no-restore
~~~

**Windows gate:** use an interactive x64 Windows test VM with WinUI development
tools (including x64 Visual Studio MSBuild), Windows SDK, .NET 10 Desktop Runtime
for the UI Automation harness, and the VC++ x64 runtime. Do not point the
preview at an existing installation. The gate does a locked restore,
publishes through the installed desktop MSBuild WinUI compiler, and checks
the local standalone runtime payload, app resource index (PRI), and sample
hashes. MSIX tooling generates XAML resources here; the app is still
unpackaged and the gate rejects packaged installer output.

~~~powershell
pwsh -NoProfile -File native/Verify-Preview.ps1 -Mode WindowsDesktop
~~~

The harness starts only the test executable in its own preview folder and only
inspects the UI Automation tree for that process. It checks initial selection,
rapid searches, empty results, clearing and sample hash equality in English and
Arabic, then requests normal window closure. It never kills a process. The
unpackaged app is set to carry its own Windows App SDK and .NET runtimes.
The runtime footprint and installer size still need measurement.

## Manual and timing gates

- Launch `SessionRecovery.Preview.exe` directly. Ctrl+F, type *timetable*, clear it,
  Tab to the timeline, use arrows, Home/End, Page Up/Down. The newest sample
  comes first, a damaged one last. No activation can launch a restored app.
- Check Narrator reading order, the system light/dark and contrast themes,
  motion disabled, 1024×661 and smaller, plus dragging across displays at
  100%, 150%, 200%, and 250%. Repeat with `--preview-ar` (RTL). Only English and
  Arabic are wired for this prototype. Verify scale, focus, wrapping and clipping
  visually; a platform manifest alone cannot establish any of them.
- `--preview-stress` expands the four examples into **2,000 distinct view rows**
  to exercise virtualized layout. It does not simulate 2,000 individual reads.
  Compare realized containers and memory while scrolling with a normal launch.
  Check that recycling never confuses a row's text or focus.
- Optional local ETW provider `SessionRecovery-Preview`: event 1 App constructor,
  2 shell Loaded, 3 catalog ready, 4 results bound, 5 first container prepared.
  Markers carry counts only. Container preparation is **not** first presented
  frame. Use process start and actual presentation in a Windows performance
  trace for startup, input, scrolling and resize. UI Automation polling times
  are readiness smoke diagnostics, not native frame or speed comparisons.
- Benchmark comparable **complete** workflows against the published 4.0.1 MSI
  and the separate current-main baseline, with identical synthetic workloads,
  hardware, power mode, display scaling and instrumentation. Keep cold and
  warm launches separate. Capture p50/p95 interaction latency, missed frame
  intervals and steady private working set. A reader prototype cannot support
  a claim of parity, migration safety or speedup.

## Platform references

[Unpackaged WinUI](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app),
[Windows App SDK 2.7.2](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.2),
[bounded ListView virtualization](https://learn.microsoft.com/en-us/windows/apps/develop/performance/optimize-gridview-and-listview).

## Non-executing restore review

The timeline's **Preview snapshot** button reads only the exact selected sample.
Preview shows categories and plain display metadata, including unsaved-work hints.
Choose whether to include browsers and saved window positions, then **Review
restore choices** to re-read and verify the same capture before showing the
filtered review. The review has no forward/restore action. Back or Escape
returns to the timeline, without modifying the snapshot. A missing or altered
source displays no stale items. No raw executable arguments, clickable paths,
URLs or remote endpoints appear in either panel.

Use `--preview-paused`, `--preview-pause-expired`, or `--preview-pause-invalid` to
see synthetic pause notices. Pause never disables review. This preview does not
read or write the installed app's pause marker. The portable contract deliberately
replaces a **temporary test copy** to prove change detection. The Windows UIA
harness checks the English timeline and compact mirrored Arabic timeline,
search, review exclusions, snapshot damage, Escape, and restored focus. The
Escape key is enqueued only to the focused window of the exact synthetic preview
process. The harness requires a visible UI Automation tree and nonblank,
in-memory rendering of that app's synthetic timeline and review surface. It
captures no desktop or other window, and saves no pixels. A runner without an
interactive desktop fails this gate rather than skipping it. This is not a
screen-reader, physical display or frame-timing benchmark. Existing snapshot
read compatibility and in-memory synthetic source replacements are tested;
installed-data migration and rollback remain outside the preview.

### Skip an app for one review

Open a timeline sample or choose one local snapshot. In **Snapshot preview**,
check **Skip this time** on any app you want to leave out, then choose
**Review restore choices**. Your review shows the remaining items and the
number of apps skipped. This only removes the selected app row, not separate
workspace, browser or folder entries. Back keeps the checkboxes so you can
revise the plan. Leaving the preview resets them. No snapshot or setting is
changed, and this preview cannot launch anything.
