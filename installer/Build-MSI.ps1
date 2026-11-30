#requires -Version 5.1
<#
    Build-MSI.ps1
    Builds the per-user Session Recovery MSI with WiX.

    Prerequisites
      .NET SDK 6 or newer. NuGet restore downloads the WiX SDK and UI extension.

    Examples
      powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-MSI.ps1
      powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-MSI.ps1 -Version 2.2.1
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version = '4.0.1',
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $PSScriptRoot 'SessionRecovery.Installer.wixproj'
$dist = Join-Path $root 'dist'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET SDK not found. Install .NET SDK 6 or newer, then run this script again.'
}
if (-not (Test-Path -LiteralPath $project)) {
    throw "Installer project not found: $project"
}

if (-not (Test-Path -LiteralPath $dist)) {
    New-Item -ItemType Directory -Path $dist -Force | Out-Null
}

# The native host is generated, so always make sure the MSI picks up a fresh
# binary before WiX compiles the package.
$launcherBuilder = Join-Path $PSScriptRoot 'Build-Launcher.ps1'
if (-not (Test-Path -LiteralPath $launcherBuilder)) {
    throw "Launcher build script not found: $launcherBuilder"
}
& $launcherBuilder -Force -Version $Version
if ($LASTEXITCODE -ne 0) {
    throw "Launcher build failed with exit code $LASTEXITCODE."
}
# The Studio's update check compares the installed exe's version against the
# latest release. Catch a stale launcher here rather than shipping a release
# that re-offers itself forever.
$launcherVersion = (Get-Item -LiteralPath (Join-Path $dist 'SessionRecovery.exe')).VersionInfo.FileVersion
if ($launcherVersion -notlike "$Version*") {
    throw ("Launcher FileVersion {0} does not match the release version {1}." -f $launcherVersion, $Version)
}

$buildArgs = @(
    'build', $project,
    '-c', 'Release',
    ('-p:ProductVersion={0}' -f $Version)
)
if ($NoRestore) { $buildArgs += '--no-restore' }

# WiX's incremental bind cache has been observed serving a stale payload
# file (a launcher rebuilt seconds before the MSI build) because the .wxs
# inputs were unchanged. A clean bind removes that class of stale release.
$objPath = Join-Path $PSScriptRoot 'obj'
if (Test-Path -LiteralPath $objPath) { Remove-Item -LiteralPath $objPath -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host ("Building Session Recovery {0} MSI..." -f $Version)
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "MSI build failed with exit code $LASTEXITCODE."
}

$msi = Join-Path $dist ("SessionRecovery-{0}.msi" -f $Version)
if (-not (Test-Path -LiteralPath $msi)) {
    throw "Build completed but the expected MSI was not found: $msi"
}

$hash = Get-FileHash -LiteralPath $msi -Algorithm SHA256
$hashFile = "$msi.sha256"
("{0}  {1}" -f $hash.Hash, (Split-Path $msi -Leaf)) | Set-Content -LiteralPath $hashFile -Encoding ASCII

$releaseReadme = Join-Path $dist ("SessionRecovery-{0}-README.txt" -f $Version)
$releaseText = @"
Session Recovery {0}
====================

Reopen the apps, File Explorer folders and browser tabs that were open before
a crash, power cut or unexpected restart.

What's new in 4.0.1
-------------------
- Fixed the in-app updater: the Studio no longer terminates itself before
  msiexec starts. A detached helper waits for the Studio to exit, stops any
  remaining app instances, and then runs the MSI.
- Version 4.0.1.

Also in 4.0.0
--------------
- Recovery confidence: a 0-100 score with named findings, verified snapshot
  files, a no-launch recovery drill, crash recovery-point context and
  restore receipts that record what actually came back.
- The Dashboard ring now shows the recovery score, and Diagnostics has a
  confidence card plus Run recovery drill and Verify snapshots actions.
- Notepad++ and Sublime Text reopen their open documents, not just the app.
  Document paths obey excludeFolders; document contents are never read.
- Control-SessionRecovery.ps1 adds confidence, drill and verify commands.
- Version 4.0.0.

Also in 3.1.0
--------------
- Recovery Kits can now be password-protected. The whole .srkit is sealed
  with PBKDF2-SHA256, AES-256-CBC and HMAC-SHA256; a wrong password or a
  modified kit is rejected before import.
- Moving or resizing a window now counts as a desktop change, so periodic
  capture records the new position instead of skipping it.
- The snapshot timeline, logon prompt and workspace save now use capture
  time rather than file write time, so imported snapshots cannot jump ahead
  of the real desktop.
- A retention failure after a successful save no longer reports the snapshot
  as failed, and snapshot writes are replaced atomically.
- Release asset names are validated before an update is downloaded, and kit
  manifests have a hard decompression limit.
- Studio opens with a native splash, paints its shell before loading
  snapshots, caches its compiled controls, and reuses the existing window
  when opened again.
- Version 3.1.0.

Also in 3.0.9
-------------
- The Studio and restore window no longer come out garbled on high-DPI
  displays. They render their fixed 96-DPI layout as one piece and let
  Windows scale it, so on a 4K monitor at 250% text stays inside its
  controls and the sidebar, cards and buttons stay aligned.
- The custom Studio controls compile cleanly again; an unfinished
  DPI-scaling edit had left them referring to a missing helper.
- Version 3.0.9.

Also in 3.0.8
-------------
- Firefox tabs are captured again. Firefox omits the "pinned" flag for
  unpinned tabs, and one strict-mode read of it aborted the whole session
  file, so no Firefox tab ever reached a snapshot. A regression test with
  a real-format session fixture now guards this.
- Chromium closed-tab records decode at the right offset and epoch, so a
  crash restore again reopens the tabs you closed seconds before it.
- Firefox profiles resolve from profiles.ini correctly (the path doubling
  sent discovery to a folder that does not exist) and 32-bit Windows can
  capture at all again.
- Playing a video keeps producing snapshots: the change fingerprint now
  includes the media position, so a crash mid-episode restores close to
  where you were instead of wherever the desktop last visibly changed.
- Restored apps start in their own folder instead of inheriting the
  Session Recovery install folder, which they held open and blocked
  uninstall cleanup.
- Pausing during playback freezes the position, one idle mpv can no
  longer wedge the snapshot pipeline, VLC recents containing a comma in
  the file name no longer shift every saved position, and snapshot file
  names stay Gregorian and ASCII on Arabic and other non-English locales.
- Restores no longer abort half-way on older snapshots (missing optional
  fields now degrade instead of throwing), a PuTTY/RDP-only restore is no
  longer refused with "Nothing is selected", the restore window stays
  responsive while launch waits run, and RTL layouts toggle the checkbox
  you actually see.
- Media files are screened like program files at restore (no network or
  removable paths), update installs stop every running instance first and
  prune old downloads, Reset settings no longer deletes snapshot pins and
  notes, reinstalling no longer reverts tuned settings, and the signed
  release hash file matches the signed bytes.
- Version 3.0.8.

Also in 3.0.7
-------------
- VLC playback positions recover from drift. VLC 3.x exposes no live
  position, so the estimate between snapshots could walk past the end of
  the file and pin itself there. A position VLC writes when you stop or
  close it now replaces the estimate in either direction, so the capture
  self-corrects at the next natural break instead of staying stuck.
- Paused players no longer drift. The estimate treated wall-clock time as
  playback time, so VLC paused overnight ended up parked at the end of the
  file. The player's CPU use between snapshots now freezes the position
  while it is paused.
- Duplicate tabs are reopened once. The snapshot keeps every copy of a tab
  on purpose, but a crash restore no longer puts three copies of the same
  page back on screen; one copy per URL, window groups intact. Turn it off
  with the new deduplicateTabs setting.
- Version 3.0.7.

Also in 3.0.6
-------------
- Event-driven snapshots: while the tray is running, opening, closing or
  renaming a top-level window, locking or unlocking Windows, resuming from
  sleep and low-battery transitions can trigger a capture instead of waiting
  for the next periodic snapshot. Changes are debounced, and title-only
  changes wait longer so a ticking clock or browser page does not cause a
  capture every few seconds.
- Pause is shared with every automatic driver. Pausing in the tray now writes
  a marker that the scheduled task and legacy watcher honor, survives tray
  restarts, and is shown in the Studio, Diagnostics and restore window.
- Best-effort shutdown capture: Windows sign-out and shutdown get a final
  snapshot attempt. Each attempt is recorded, and Diagnostics shows the last
  20 outcomes so a missing final snapshot is visible instead of assumed.
- Windows Terminal restore is more reliable: tabs reopen in one window with
  the captured profile, folder and title, and large sessions are split into
  safe commands without losing progress when a later chunk fails.
- Diagnostics now explains why Windows Terminal tabs are or are not captured,
  including the firstWindowPreference setting that must be enabled.
- Fixed garbled accented text and bullets in the Studio, restore window and
  RDP title matching on Windows PowerShell 5.1.
- Version 3.0.6.

Also in 3.0.5
-------------
- Restoring a snapshot no longer reopens tabs you closed long ago. Closing
  three tabs used to bring back everything visited that day, because every
  History row in the lookback window was treated as a closed tab. A tab is
  now only added back when a close record proves it was closed in the last
  half hour, and each record can claim at most one tab.
- Media position restore no longer lands a long way from where you were. The
  estimate advanced by the whole time the player had been open, so VLC left
  running for hours put the position days ahead and the duration clamp then
  parked it at the end of the file. Playback is now advanced by at most 30
  minutes across a gap, so a snapshot taken while the app was not running no
  longer turns idle time into watched time.
- The same rule applies to mpv, MPC-HC, MPC-BE, PotPlayer and Windows Media
  Player, and an anchor timestamp from the future can no longer produce a
  negative position.
- Version 3.0.5.

Also in 3.0.4
-------------
- Restore no longer opens every tab twice after a crash. When the browser is
  already running, restore reads its live session, compares it with the
  snapshot, and reopens only the tabs that are genuinely missing. A restore
  where everything is already open now opens nothing instead of duplicating
  the window.
- URL redaction covers application command lines as well as browser tabs, so
  a deep link passed to an app or IDE is no longer written to disk verbatim.
- New optional "keep the rest of the address bar" mode: it keeps ordinary
  parameters so a restore reopens the same page, and blanks only values that
  look like tokens, API keys or passwords. Fragments are always removed.
  The default stays the strict full strip.
- Tab matching ignores tracking parameters, host case and trailing slashes, so
  the same page is recognised even when the snapshot stores a redacted URL.

Also in 3.0.3
-------------
- The About page was rebuilt. It now shows the version, the installation
  folders, current snapshot count, privacy notes, and the update check, each in
  a single card with labels that fit in all nine languages.
- Fixed the About page's update check: its status line no longer stays blank,
  the buttons no longer move the page when clicked, and the release note text
  is gone.
- The wheel now scrolls the page everywhere, not only over the gaps between
  cards, and a click never scrolls the page out from under you.

Also in 3.0.2
-------------
- Pages no longer jump when you click something in them. Windows scrolled a
  control into view as soon as it took focus, which moved Settings and About by
  hundreds of pixels on the first click, including Check for updates.
- The mouse wheel scrolls everywhere on a page, not only over the gaps between
  cards, and each notch moves a smooth 90 px instead of a whole card.
- The Studio no longer polls the background app and redraws itself while it is
  idle, so scrolling and clicks stay responsive.
- Version 3.0.2.

Also in 3.0.1
-------------
- Restore reopens the tabs it captured. If the browser was still running,
  restore used the browser's live session instead: a tab you had just closed
  came back, tabs opened after the snapshot counted as restored, and the
  captured tabs were dropped. The snapshot is now always the source of truth;
  the live session is only read when the snapshot has no tabs at all.
- Tabs closed shortly before a snapshot are kept. Chromium only records a
  "tab closed" event in its session file, so those tabs vanished from the next
  capture. They are now rebuilt from local History and merged back in.
- Smoother Studio scrolling: the scrollable pages paint into a buffer and no
  longer erase themselves before every scroll step, which is what made pages
  jump and feel sticky when clicking a control or using the wheel.
- Version 3.0.1.

Also in 3.0.0
-------------
- Safety snapshot before every restore: right before anything reopens, the
  current desktop is captured and pinned locally, so a restore is never a
  one-way door.
- Undo last restore: one click in the Studio quick actions or the tray menu
  puts the desktop from just before the last restore back. An undo can itself
  be undone.
- Restore history: the Diagnostics page lists the recent restores with the
  time, source (manual, workspace, command line, automatic or undo), how many
  items opened, and an Undo button for each entry whose safety snapshot is
  still on disk.
- Storage health: a new Diagnostics card finds unreadable snapshots, orphaned
  thumbnail folders and leftover temporary files, shows how much space can be
  reclaimed, and cleans up in one click. Unreadable files are moved to a
  quarantine folder instead of being deleted.
- Workspaces page: save the current desktop as a named workspace, then list,
  restore or delete workspaces from the Studio. The existing tray workspaces
  share the same storage.
- New Settings toggle to turn the pre-restore safety snapshot off.
- New command-line commands: undo-restore, workspace-delete, storage-health
  and storage-cleanup. Every new label is translated into all nine languages.

Also in 2.9.0
-------------
- Recovery timeline: the Diagnostics page lists restarts, power loss and blue
  screens from the Windows event log over the last 30 days. It is read
  locally and nothing is uploaded.
- Compare snapshots: select a moment, pick an older snapshot and see which
  apps, folders, tabs and dev workspaces opened or closed in between.
- Cross-PC snapshots: every snapshot now records the machine name, display
  sizes, display scale and system language. When a snapshot was captured on
  another PC or a different monitor layout, the details pane lists what
  changed before you restore.
- Capture now detects docked or unplugged monitors as a real change, so a
  display change is saved even when no window opened or closed.

Also in 2.8.1
-------------
- Restore window scrollbars now follow the active theme. Light themes such as
  Sakura and Paper no longer get a dark scrollbar, and every dark theme keeps
  the dark scrollbar.
- The installer release check compares packaged text files independently of
  Windows CRLF/LF line endings, so a Windows checkout validates against the
  published MSI. Binary payloads remain byte-for-byte.

Also in 2.8.0
-------------
- Hibernate checkpoints: the tray saves and pins a recovery snapshot just
  before Windows sleeps or hibernates, keeping the latest three. It also
  catches Modern Standby through display-off and lid-close, debounced so one
  transition does not duplicate the checkpoint. Older checkpoints return to
  normal retention and unrelated user pins are kept.
- Hibernate with checkpoint in the tray, and SessionRecovery.exe --hibernate,
  save a checkpoint first and cancel if it fails. The checkpoint is a normal
  workspace snapshot, not a RAM image; unsaved work is still not recovered.
- The Studio Settings page has a Checkpoint before sleep or hibernate toggle.
  Hibernate checkpoints are marked in the snapshot row and detail view.
- Snapshots are written to a hidden temp file and moved into place, so a
  power loss during a checkpoint cannot leave a half-written snapshot file.

Also in 2.7.0
-------------
- Snapshot notes: add a searchable note to any snapshot. Notes live in
  config.json, are included in Recovery Kits, and disappear with the snapshot.
- Privacy scan on the Exclusions page checks visible app names and browser tab
  URLs for sensitive categories, then adds suggested exclusions in one click.
  Screenshots and page content are never inspected.
- Recovery Kit: export snapshots, notes and exclusion rules into one .srkit
  file and merge them into another PC. Imported snapshots stay untrusted and
  DPAPI-encrypted entries are skipped instead of decrypted.
- Recovery insights on Diagnostics summarize local snapshot count, unique
  apps and sites, pins, notes, imports and storage use.
- Recovery Kit is the eighth Studio page, with keyboard shortcut Ctrl+D7.

Also in 2.6.2
-------------
- Restore arguments must also live on local fixed drives. A network-share
  or device path argument is rejected even when the share is reachable.
- The untrusted-snapshot confirmation now lists each program's saved
  arguments, not just its name and path.
- Windows Explorer is never replayed as a restore program: it opens any
  path argument with the registered default handler. Folder restore is
  unaffected and keeps opening folders directly.
- Upgrading adopts the snapshots already on disk, so a crash restore right
  after the update is not greeted by the untrusted-snapshot prompt.

Also in 2.6.1
------------
- The update dialog now shows UNSIGNED UPDATE and defaults to No when the
  downloaded MSI has no valid digital signature. SHA256 still detects a
  corrupted download, but it cannot prove who built the file.
- Snapshots carry a per-install provenance ID. Imported, hand-dropped and
  foreign snapshots are confirmed with the exact program list before restore.
- Restore only launches programs from local fixed drives. Network shares,
  UNC paths and device paths are rejected.
- The blocked-program list now covers certutil, bitsadmin, certreq and other
  download or system tools in addition to script hosts and interpreters.
- The imported-snapshot confirmation fallback now includes the program list.

Also in 2.6
-----------
- Every page and dialog now fits long translations in all nine languages:
  long labels wrap or ellipsize, hint text wraps, badges size to their text,
  and the layout audit checks every page at normal and minimum window sizes.
- Snapshots can be sealed with DPAPI encryption using your Windows user key;
  gzip-compressed snapshots now follow the same retention rules.
- Virtual desktops are remembered per window and restored when the desktop
  still exists. Windows from unplugged monitors are mapped onto the current
  layout instead of being clamped off-screen.
- Dev workspace restore reopens VS Code, Cursor, JetBrains IDEs and Windows
  Terminal folders directly from the editors' own recent-project state.
- Crash facts show why Windows stopped (power loss, blue screen with stop
  code, or a clean restart), and Office AutoRecover files (.asd/.wbk/.xar/
  .xlsb) are listed after a crash.
- PuTTY sessions and Remote Desktop targets reconnect directly on restore;
  mpv reports exact playback positions through its IPC pipe.
- Launch ordering rules, per-app delays and waits, a restore preview,
  snapshot compare and a local control pipe.
- Pester tests, a nine-language UI audit, an MSI build and an installer smoke
  test run automatically on every pull request.
- Window thumbnails remain opt-in and skip excluded apps and browsers.
Install
-------
1. Download both files from the GitHub Releases page:
     SessionRecovery-{0}.msi
     SessionRecovery-{0}.msi.sha256
2. Run the MSI. The Custom Setup page lets you choose the install folder and
   keep or clear the optional Desktop shortcut. The default install is for the
   current user in:
     %LOCALAPPDATA%\SessionRecovery\app
   No administrator rights are required.
   The MSI is unsigned unless the release was built with signing credentials.
   If Windows SmartScreen appears, choose More info > Run anyway after
   checking the SHA256 below.
3. A Session Recovery desktop icon opens the Studio. The background app starts
   after the next sign-in; you can also open Start Menu > Session Recovery >
   Run in Background.
4. Left-click the tray icon to open the Studio, or right-click it for the menu
   (restore, snapshot now, pause, hibernate, folders, settings, diagnostics,
   exit).

Verify the download (optional)
------------------------------
In PowerShell, from the download folder:

  Get-FileHash .\SessionRecovery-{0}.msi -Algorithm SHA256

Expected SHA256:
  {1}

Your data
---------
Snapshots, logs and settings are stored locally in:
  %LOCALAPPDATA%\SessionRecovery

Nothing is uploaded. Snapshots are plain JSON by default; if you enable
encryption in Settings, the payload is sealed with DPAPI and only your
Windows user on this PC can read it. Excluded apps, folders and URLs never
reach the snapshot files.

Uninstall
---------
Use Settings > Apps > Installed apps > Session Recovery, or Start Menu >
Session Recovery > Uninstall Session Recovery. Your snapshots and settings
are kept. Delete the data folder above to remove them.

More information
----------------
The full README and source are in the GitHub repository:
  https://github.com/Bilalmesk/session-recovery
"@ -f $Version, $hash.Hash
Set-Content -LiteralPath $releaseReadme -Value $releaseText -Encoding ASCII

Write-Host ''
Write-Host ("MSI:    {0}" -f $msi)
Write-Host ("SHA256: {0}" -f $hash.Hash)
Write-Host ("Hash:   {0}" -f $hashFile)
Write-Host ("Readme: {0}" -f $releaseReadme)
exit 0
