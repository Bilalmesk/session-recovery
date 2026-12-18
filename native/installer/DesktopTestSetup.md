# Private Desktop Test Setup

The source in this directory stages an exact, fresh C# Desktop Test build.
It does not change the stable MSI, the synthetic C# Preview, WinGet, or the
release workflow. No installer has been compiled or run by the portable
tests. The Windows compiler and installed lifecycle checks below still have
to pass before handing an executable to anyone.

| Scope | Exact identity |
|---|---|
| Uninstall registration | `Session Recovery Desktop Test`, current user, AppId `{873A72F5-7B45-4129-B040-EF8D41952091}` |
| Install folder | `%LOCALAPPDATA%\Bilalmesk\Session Recovery Desktop Test App` |
| Installed application | `SessionRecovery.DesktopTest.exe` (WinUI, x64, no arguments) |
| App-owned capture and receipt data | `%LOCALAPPDATA%\Bilalmesk\Session Recovery Desktop Test Data` |

Run Setup from a standard Windows account. Do not use **Run as
administrator**. Setup refuses elevated or unverified process tokens, a custom
or linked location, an existing install folder (even if empty), or an
existing Desktop Test registration. It does not
upgrade, remove or import any previous installation or its data. Close the
Desktop Test before uninstalling. Remove it from Windows **Settings → Apps**.
The uninstaller relies on Inno's own log for the files it installs. It
refuses a substituted link or a changed or unreadable shipped file instead
of deleting it. Unknown files and the separate test data are not selected for
removal. There are no wildcard copy or cleanup rules, data-removal options,
Start shortcuts, startup entries or background tasks. There is one
explicitly unchecked **Launch Session Recovery Desktop Test** option on
Finish. It never runs on a silent install. The checked option uses the same
verified non-elevated token and requires the exact regular, present package
files again at launch. A skipped, missing, changed, linked, wrong-type or
unreadable package file makes the post-copy check fail, even with Finish
unchecked or in silent mode. If Inno would otherwise report success, Setup
returns exit code **90**, suppresses launch and reports an incomplete install.
A failed recheck on a checked Finish also returns 90 and starts no process.
This verification does not roll back installation or clean up any files.
Do not run an unverified install. After a verified install, users can open the
installed EXE themselves later from the location shown by Setup.

## Stage from the exact Windows build

Use a clean detached checkout at the reviewed revision in an isolated x64
Windows build environment. Build a fresh Desktop Test payload as specified
in [Private Desktop Test payload](../Desktop-Test-Payload.md). Use the
reviewed **Inno Setup 7.1.1 x64** compiler from the
[official vendor](https://jrsoftware.org/inno-setup/downloads); the existing
preview workflow documents its already pinned compiler archive. Do not
compile this source script directly. Its compiler inputs are generated from
the independently pinned build inventory.

Following a successful exact build, use Python 3.11+ and PowerShell 7.4+
(native stdout redirection preserves bytes):

~~~powershell
$PSNativeCommandUseErrorActionPreference = $true
$ErrorActionPreference = 'Stop'
$revision = (git rev-parse HEAD).Trim()
$manifest = Join-Path $env:TEMP ('sr-desktop-test-' + [guid]::NewGuid() + '.json')
python native/installer/stage_desktop_test.py inventory --publish $desktopTestOutput --revision $revision > $manifest
$manifestPin = (Get-FileHash -Algorithm SHA256 -LiteralPath $manifest).Hash.ToLowerInvariant()
# Record $revision and $manifestPin in the verified build evidence before staging.
$stage = Join-Path $env:TEMP ('sr-desktop-setup-' + [guid]::NewGuid())
python native/installer/stage_desktop_test.py stage --publish $desktopTestOutput --revision $revision --inventory $manifest --inventory-sha256 $manifestPin --stage $stage
& $iscc "$stage/DesktopTestSetup.iss"
Get-FileHash -Algorithm SHA256 -LiteralPath "$stage/artifact/SessionRecovery-DesktopTest-Setup.exe"
~~~

The operator supplies `$desktopTestOutput` from the exact clean build and
`$iscc` from the pinned compiler. If build and staging are separate jobs,
carry the trusted source revision and inventory hash independently of the
payload. An inventory made from a directory somebody hands you does not
establish provenance. This is a build inventory, not Authenticode or a
signature. Use a private, quiescent output and staging tree. Staging refuses
a populated destination, source/stage overlap, links, wrong app identity,
non-x64/non-GUI hosts, framework-dependent output, missing resource
indexes, unexpected scripts/installers and Preview/legacy/sample inputs.
The install root's case-insensitive `unins<digits>.*` names are reserved for
the Inno uninstaller and never accepted as package files or directories.
If the installed SDK introduces a new file kind, identify its ownership
from the exact build before changing the allowlist. Debug symbols are
not shipped. The compiler itself checks the staged file hashes before
embedding them; this is not a defense against a concurrent privileged
change to the stage or (un)install paths.

## Required Windows evidence

1. On the exact reviewed Windows build, record the revision, input
   inventory SHA-256, verified payload and compiler identity. Run the
   real Desktop Test executable against an empty fixture account and
   verify that the Capture page opens. An unrelated extra argument must
   not open that UI or create Desktop Test data. These are synthetic
   launch checks, not evidence of the owner's recovery.
2. Compile and record the exact installer hash. In a disposable account,
   seed unrelated synthetic files at the older install and data locations
   and a separate test-data sentinel. Confirm that custom destinations,
   links, an empty but pre-existing app folder and a second install
   are rejected without touching existing data. Never use a personal
   Windows profile for an automated fixture.
3. On a clean supported Windows 10 x64 account without elevation, verify
   the installed bytes against the inventory, the exact Apps registration,
   and the actual Finish behavior: unchecked starts nothing; checked
   starts the installed Desktop Test once, in the Capture page; silent
   starts nothing. Record Windows build and token evidence. Confirm
   elevated Setup is refused before it installs anything. In separate
   disposable runs, fail a normal payload copy or change one known package
   file (missing, wrong type, modified, or redirected) before the post-copy
   check and after the Finish option appears. Verify nonzero exit, no child
   process, visible refusal and no automatic cleanup of the failed install.
   The existing Preview-only Finish/uninstall harness does not prove this
   flavor.
4. Close the app. Verify a confirmed removal deletes logged package files,
   not the synthetic unrelated file left within the app folder or the
   former installations and data. In isolated test scenarios, show a
   substituted link and a modified package filename block removal without
   deleting anything. Verify both language and keyboard flows. Do not
   infer any behavior here from passing Python tests or a compiled EXE.

References: [per-user Inno setup](https://jrsoftware.org/inno-setup/documentation/topic_setup_privilegesrequired.htm),
[AppId and uninstall log identity](https://jrsoftware.org/inno-setup/documentation/topic_setup_appid.htm),
[Windows token elevation](https://learn.microsoft.com/windows/win32/api/winnt/ns-winnt-token_elevation),
[Inno Setup script events](https://jrsoftware.org/inno-setup/documentation/topic_scriptevents.htm),
[Finish flags](https://jrsoftware.org/inno-setup/documentation/topic_runsection.htm),
[compiler file SHA-256](https://jrsoftware.org/inno-setup/documentation/topic_getsha256offile.htm),
[Windows App SDK self-contained apps](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps).

Pinned [Inno Setup 7.1.1 execution source](https://github.com/jrsoftware/issrc/blob/is-7_1_1/Projects/Src/Setup.MainFunc.pas#L4043-L4142) resolves the `[Run]` filename when processing that selected entry. Its `BeforeInstall` notification catches exceptions and is not a launch veto.
