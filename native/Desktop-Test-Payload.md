# Private desktop-test payload

This is the fresh C# test channel, not the stable product or the synthetic
preview installer. Its separate executable is
**SessionRecovery.DesktopTest.exe**. The window identifies it as
**Session Recovery · Desktop Test**. It starts in the existing manual Capture
page instead of a fictional timeline. It does not accept arguments, import
old snapshots, discover browser profiles, or restore anything on startup. Sign-in launch requires explicit opt-in. The current stable MSI and its data stay
where they are.

On first run, the protected capture list is empty unless there are already
captures from this same test channel. After explicitly saving a selection,
review that exact saved capture and explicitly confirm the chosen local
apps or folders. The existing guard still opens only those reviewed items;
it does not reopen documents or move windows. A request to Windows is not
evidence that the item became visible.

## Data and install identities

Capture records and restore-request receipts use this one separate root:

    %LOCALAPPDATA%\Bilalmesk\Session Recovery Desktop Test Data

The existing Preview Data and PowerShell data roots are not read as
fallbacks or deleted. The desktop test also uses its own authenticated
manual capture scope inside the current-account protected envelope. A
preview capture copied verbatim into this directory is not a valid,
restorable desktop-test capture. The optional periodic writer uses a distinct desktop scope. Preview records remain separate.

### Periodic saves in an open window

In Capture now, review the items, check **Repeat selected items while open**,
choose an interval and save. This choice starts off. The default interval is
three minutes. Only items from the reviewed list that remain visible at the
next inspection can be saved. A new app or folder needs a new review.
No checkpoint is written if none of the selected items is open.
Pause, Resume and Stop control this window's schedule. Closing Studio stops it.
Changing the selection requires stopping the current schedule first.
The separate Protection dialog controls wider automatic capture. It starts off.
Opening Studio at sign-in, showing a tray icon, recording all eligible apps
and folders, pre-restore undo and tiered archiving each require explicit
opt-in. Sign-in uses the exact installed executable under the current account
and only opens Studio. The latest readable capture is selected for review
by default. No launch requests are sent until confirmation.

Use To tray to keep recording with the window hidden. Close or Quit exits.
A timed or indefinite pause survives restart. Foreground changes trigger
a debounced inspection, and suspend notification requests a best-effort
check. No suspend checkpoint is guaranteed. App and folder discovery observes
exclusions. A pre-restore checkpoint must be saved and reopened successfully
before dispatch when enabled. Review undo lets you select items to reopen.
No existing window is closed. Tiered archiving keeps recent captures,
hourly samples for seven days and daily samples for thirty days. Only
unannotated automatic captures may move into Archive. Files are never erased.

The writer checks the input desktop, available space and power state before
discovery and publication. It preserves the manual reserve and reopens the
saved record to verify the digest. An uncertain outcome stops scheduling
until history is checked. The installed test uses a real three-minute wait,
then checks the protected manual and periodic files after normal uninstall.

The separate [Desktop Test Setup](installer/DesktopTestSetup.md) source uses a
new per-user AppId and installs executables to a different folder, not this
data folder, the preview path, or the stable MSI path. Do not run the
existing preview Setup as the desktop-test Setup.

## Windows build and acceptance

From a clean, isolated checkout on an authorized x64 Windows build machine
with the pinned .NET SDK and the x64 Visual Studio MSBuild/WinUI tools:

~~~powershell
$project = 'native/SessionRecovery.Preview/SessionRecovery.Preview.csproj'
dotnet restore $project --locked-mode -p:SessionRecoveryDesktopTest=true
# Use x64 Visual Studio MSBuild and a new empty directory outside the checkout.
msbuild $project /t:Publish /m:1 /nr:false /p:Configuration=Release /p:SessionRecoveryDesktopTest=true "/p:PublishDir=$desktopTestOutput"
~~~

A valid output has the distinct desktop-test EXE, matching DLL/deps/runtime
config, its WinUI resource index and the self-contained Windows App SDK
and .NET binaries. Reject a payload with the preview executable, sample
capture files, PowerShell launcher files or another project's installer.
Check the actual output instead of trusting the project name. The portable check does not build, package, run or sign a Windows installer.

The published SDK's documented Windows floor is not an installed test.
Before calling the package ready, verify the exact Setup and payload on
the intended Windows 10 x64 build: clean install, unchecked Finish starts
nothing, checked Finish opens the real Capture page once without
elevation, and silent install opens nothing. Confirm both older installs
and their files are untouched, and test removal before distribution.
The owner chose to verify real recovery themselves; do not describe a
successful build or synthetic control as their recovery result.

Platform references:
[Windows App SDK supported systems](https://learn.microsoft.com/windows/apps/windows-app-sdk/support),
[.NET on Windows](https://learn.microsoft.com/dotnet/core/install/windows).

## Capture exclusions and disposable restore checks

Under Settings or Edit capture, enter an executable filename or a full local
folder path on each line. Names match the entire executable filename across
folders. A folder rule covers that folder and its descendants. Matching
ignores case and uses the observed path. Wildcards, network locations and
relative folders are unsupported. The protected settings support 64 rules.
A review shows the number of matches omitted. Captures already saved are
unchanged. Removing a rule makes matching items eligible again, including
items still covered by an active schedule. Stop that schedule first to revoke
its selection. Unreadable settings block a new capture.

The installed Windows lab uses an isolated, disposable process with an empty
window. It checks the exclusion, removes it, captures the fixture manually
and on a timer, closes it, cancels a restore review and then confirms a
second review. The harness checks the path and observes a new window
independently. Studio also watches the direct app processes it started for up to six
seconds after the last acknowledged request. It checks the process, account,
session, executable path and visible uncloaked main window without reading
the window title. Each app can count once. A splash window can count, and a
slow launch or handoff to a different process can go unobserved. The report
shows only whether every direct app, some apps (R07) or no apps (R08) had
a window during that check. No conclusion about document contents, folders
or lasting availability follows. Cancelling observation leaves the original
acknowledgement intact. No automatic retry follows. This check does not exercise a reboot, browser recovery or loss
of power.
