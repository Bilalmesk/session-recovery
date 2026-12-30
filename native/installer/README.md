# Session Recovery Preview Setup

A single-file offline `Setup.exe` for the **synthetic C# / WinUI preview**.
It installs side by side, for the current user, at the fixed location
`%LOCALAPPDATA%\Bilalmesk\Session Recovery Preview`. The location page shows this
folder for review. Setup won't write to a custom or linked path, including the
legacy install. This initial preview refuses a populated destination rather
than overwriting it. Uninstall the old preview, then move any leftover files
yourself before reinstalling. Setup will not move or delete those files.

The normal Welcome, location, review, progress and finish steps use Inno's
modern wizard in system light/dark, in English or Arabic (RTL).
The final screen offers **Launch Session Recovery Preview**. It is unchecked by
default and absent in silent installation. Selecting it starts the installed
preview when you choose **Finish**. Start gets one preview-specific shortcut. No
background tasks, tray, updater, file associations or recovery actions are added.

**Remove:** close the preview, then select **Session Recovery Preview** in
Windows **Settings → Apps → Installed apps**. The matching uninstaller prompts
for confirmation and shows progress. It removes only logged shipped files and
the preview shortcut, not existing sessions, separate preview data, or exported
files at other paths. There is no data-removal control. Uninstall refuses a
link substituting any path in the installed payload. The shipped synthetic v1
samples are removed with other package files; they are not user snapshots.

The AppId is `{4B746EB3-A4AE-4A38-8B33-EB20C67C9543}`, unrelated to the legacy
MSI. This does not change the MSI, updater, WinGet, or website.

## Build in a disposable x64 Windows VM

Use PowerShell 7.4+, Python 3.11+, the established WinUI development tools and
the official **Inno Setup 7.1.1 x64** compiler. Verify the installer download
through the [official download page](https://jrsoftware.org/inno-setup/downloads).
[The tool license](https://github.com/jrsoftware/issrc/blob/main/license.txt) allows
use/distribution under its terms; the vendor
[requests commercial licenses](https://jrsoftware.org/inno-setup/purchase).
No purchase, production signing or public distribution is part of this task.

From the repo root:

~~~powershell
$PSNativeCommandUseErrorActionPreference = $true
$ErrorActionPreference = 'Stop'
pwsh ./native/Verify-Preview.ps1 -Mode WindowsBuild
# Use the preview directory printed by the successful exact-source build.
$publish = '<full WindowsBuild preview directory>'
$stage = Join-Path $env:TEMP ('sr-setup-' + [guid]::NewGuid())
python ./native/installer/stage_preview.py --publish $publish --stage $stage
$iscc = '<full path to Inno Setup 7.1.1 x64 ISCC.exe>'
& $iscc "$stage/Setup.iss"
Get-FileHash -Algorithm SHA256 -LiteralPath "$stage/artifact/Setup.exe"
~~~

Use a new isolated publish output, not an installed application folder. Staging
requires the self-contained x64 preview and the four exact synthetic fixtures,
rejects links and unexpected executables/scripts, emits explicit owned files
(no wildcard copy/removal), and omits debug symbols. The preview brand icon is
used when `native/Brand/SessionRecovery.ico` is present; until combined, Setup
uses Inno's stock icon. Do not strip built-in notices.

## Verify

Portable staging checks:

~~~sh
cd native/installer
python -m unittest -v test_staging
~~~

Then build the exact revision and run on a **fresh, disposable Windows VM with
a standard user**. The gate creates synthetic sentinels in an empty profile.
Never run it against a user's machine.

~~~powershell
pwsh ./native/installer/Verify-Installer.ps1 -Setup "$stage/artifact/Setup.exe" -ExpectedPayload "$stage/payload" -DisposableWindowsVm
~~~

The gate checks byte-for-byte installation, rejected destinations and junctions, no auto-launch,
a distinct Apps entry and Start shortcut, with the registered uninstaller
removing the preview and preserving three sentinel files byte-for-byte.


The PR fixture job only runs after the dedicated Windows desktop smoke passes.
It verifies the official Inno Setup installer against a pinned SHA-256, extracts
the compiler in portable current-user mode, and compiles and exercises Setup
in the disposable hosted profile. This proves per-user behavior on that runner,
not a dedicated standard-user-account or real installed-data migration test.
The generated Setup.exe stays in runner temp storage and is never uploaded.

On another clean VM snapshot, do an interactive run in each language. Cancel
before Install, review the location, install, and leave the launch option
unchecked: **Finish** must not start the app. From a fresh snapshot, repeat with
the option checked: **Finish** must open the installed preview once on Home,
without starting the stable app or changing its data. Verify a silent install
still opens nothing. Decline removal once in Apps, then confirm it.
Test keyboard-only operation, light/dark/high
contrast and 100%, 150%, 200%, 250%, including a compact desktop at each scale.
Claims about Windows builds or polish depend on those gates; Linux cannot
execute the WinUI XAML compiler or Inno compiler.

References: [Inno Setup overview](https://jrsoftware.org/inno-setup/documentation/topic_whatisinnosetup.htm),
[non-admin installation](https://jrsoftware.org/inno-setup/documentation/topic_setup_privilegesrequired.htm),
[AppId / removal registration](https://jrsoftware.org/inno-setup/documentation/topic_setup_appid.htm),
[modern themes](https://jrsoftware.org/inno-setup/documentation/topic_setup_wizardstyle.htm).
