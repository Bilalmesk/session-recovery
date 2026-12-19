# Session Recovery Studio 3 — local Windows acceptance test

**Scope:** PR [#29](https://github.com/Bilalmesk/session-recovery/pull/29), reviewed on December 19, 2026. This is a **private disposable-account acceptance harness**, not a release or Winget workflow. Do not run it against the Windows profile you use every day.

## 1. What was checked before writing the harness

| Evidence on December 19 | Result |
| --- | --- |
| PR head | `93cc2ffccec6122066e8288d8d25221f9a6bff50` |
| PR state | Merged at 12:34:29 UTC |
| Actual merged commit | `8a7673efe44f8aa4415d73e5e9759e7106ddb7c4` |
| Verified CI synthetic merge | `13d863e07f2707d0c6e71ceedd700dbb4b8ed1e7` |
| Reviewed tree, checked by lifecycle workflow | `572e8014dfe733f25adcf344702a78967f3ea467` |
| [Isolated browser round trip, run 50486634462](https://github.com/Bilalmesk/session-recovery/actions/runs/50486634462) | Success — nine configurations; verified logs |
| [Native standard-user Desktop Test lifecycle, run 50486634459](https://github.com/Bilalmesk/session-recovery/actions/runs/50486634459) | Both desktop-lab and preference-tests succeeded; verified logs |
| [PR CI, run 50486634460](https://github.com/Bilalmesk/session-recovery/actions/runs/50486634460) | Pester, nine-language layout audit, legacy MSI build and smoke succeeded |
| [Post-merge CI, run 50487986447](https://github.com/Bilalmesk/session-recovery/actions/runs/50487986447) | Success (not a fresh native Desktop Test lifecycle run) |

The native source-integration and native-preview workflows were skipped on the PR head; these are not additional passes. The browser workflow ran on Windows Server 2025 with .NET SDK 10.0.405, Playwright Chromium/Firefox and a pinned Brave ZIP. Four native cases performed live capture and site exclusion without an extension. The separate Brave case paired the live connector, captured two live tabs, excluded example.org, saved/read a protected capture, and disconnected. Chromium, Chrome and Edge persisted sessions after normal exit; Firefox captured live and restored two window groups. The workflow verifies native restore argument construction and navigates fresh Playwright browser contexts. It is not evidence of restoring an owner's actual profiles through the installed Studio UI.

The lifecycle job compiled and exercised a private installer as a disposable standard user. It reported Setup SHA-256 `72116bb4d3c417d5df83439766c878c9087c5f083aec79f9aac3782da08328cf` and inventory SHA-256 `5121e67fa9712e109545782ff4ccde934e8d4f0b0e8629240595af111cd00c15` for the synthetic merge above. **No native Setup EXE or inventory was retained/exported by that job.** A newly built candidate will have its own hashes and must not be assumed to be those bytes. The MSI artifact from the regular CI is not the native C# Desktop Test installer.

Relevant exact source:
- [Browser workflow](https://github.com/Bilalmesk/session-recovery/blob/93cc2ffccec6122066e8288d8d25221f9a6bff50/.github/workflows/browser-check.yml) and [browser fixture](https://github.com/Bilalmesk/session-recovery/blob/93cc2ffccec6122066e8288d8d25221f9a6bff50/checks/browser/Program.cs).
- [Native lifecycle workflow](https://github.com/Bilalmesk/session-recovery/blob/93cc2ffccec6122066e8288d8d25221f9a6bff50/.github/workflows/desktop-lab.yml) and [worker](https://github.com/Bilalmesk/session-recovery/blob/93cc2ffccec6122066e8288d8d25221f9a6bff50/native/installer/DesktopLabWorker.ps1).
- [Installer source](https://github.com/Bilalmesk/session-recovery/blob/93cc2ffccec6122066e8288d8d25221f9a6bff50/native/installer/DesktopTestSetup.iss) and [payload stager](https://github.com/Bilalmesk/session-recovery/blob/93cc2ffccec6122066e8288d8d25221f9a6bff50/native/installer/stage_desktop_test.py).

### Installer contract (the actual .iss is authoritative)

| Setting | Current value |
| --- | --- |
| Native package | SessionRecovery-DesktopTest-Setup.exe, Inno Setup 7.1.1, x64 |
| Install directory | `%LOCALAPPDATA%\Bilalmesk\Session Recovery Studio 3 App` |
| Executable | `SessionRecovery.DesktopTest.exe` |
| Inno AppId | `{A5321DD9-8F5E-44CB-8260-43D875EFCD93}` |
| Installer version | 0.3.0-test (assembly version is independent) |
| Data | `%LOCALAPPDATA%\Bilalmesk\Session Recovery Desktop Test Data` |
| Connector | `%LOCALAPPDATA%\Bilalmesk\Session Recovery Studio 3 Connector` |
| Elevation | Lowest privilege; elevated or unverifiable token refused |
| Upgrade | Existing install directory OR registration refused; no in-place upgrade |
| Installation failure | Payload verification failure has exit code 90 |
| Finish | Unchecked by default; checked launches only verified installed EXE; silent never launches |
| Uninstall | Owned payload files and exact registration, plus matching Studio startup/connector registration; preserves saved data |

Some prose documentation still describes an older install path and GUID; the harness uses the current installer code and desktop worker, not those stale literals.

## 2. Prepare an isolated environment

1. Use a new **disposable Windows x64 virtual machine** (Windows 11 preferred). Take a VM snapshot before testing. Do not share your PC's browser data folders, Downloads, or whole user directory with the VM. Copy only the test script, source, and trusted installer build inputs into it. Do not sign into a browser or enable sync.
2. In the VM, manually create a **local standard (not administrator) account** named `srLab12ab34cd` or another `srLab` followed by eight lowercase hexadecimal digits. Install required tools separately using the VM administrator account. Sign in interactively to the lab account and run a normal PowerShell window. Do not use Run as administrator, a remote noninteractive shell, or a locked desktop.
3. Install Windows x64 **PowerShell 7.4+**, Git, .NET SDK **10.0.405**, and ensure its desktop runtime is present. Install Chrome and Edge machine-wide in the VM, but never launch their default profiles. Ensure free disk space (allow several GB for builds and browser binaries), network access to NuGet, Playwright downloads and GitHub, and no browser or Desktop Test process already running. The harness refuses existing default browser profiles, legacy capture directories, startup values or active host registrations; if the VM fails this check, use a fresh VM/account instead of deleting anything.
4. Put the reviewed repo checkout, installer EXE and payload inventory in a VM-only folder. Keep separately recorded SHA-256 pins from the trusted build in your build record. The harness is pinned to the reviewed PR29 head, actual merge, or exact synthetic merge; it will reject newer/different trees rather than silently testing another version.

The script does not create/delete accounts, reset the VM, kill processes, delete fixture directories, or inspect real capture or personal browser contents. It can verify local account identity and existing paths, but cannot independently prove it is inside a disposable VM; that is your responsibility.

## 3. If you need to compile the candidate

The lifecycle run did not make an installer available to download. If you already have an independently verified private native build, skip this section. Otherwise use the exact checkout in a separate disposable Windows build environment with Visual Studio/MSBuild 18.x x64, .NET SDK 10.0.405, Python 3.13.11, PowerShell 7.4+ and the audited Inno Setup 7.1.1 x64 compiler. The repo's hosted compile script intentionally refuses local execution; do not forge its GitHub-hosted environment.

These commands only build/stage new files in a fresh directory. Run from a **new clone**, not your working repository. Do not run release workflows.

```powershell
git clone https://github.com/Bilalmesk/session-recovery.git C:\Lab\session-recovery
Set-Location C:\Lab\session-recovery
git switch --detach 8a7673efe44f8aa4415d73e5e9759e7106ddb7c4
$revision = (git rev-parse HEAD).Trim()
$tree = (git rev-parse 'HEAD^{tree}').Trim()
if ($tree -cne '572e8014dfe733f25adcf344702a78967f3ea467') { throw 'Wrong source tree' }
if ((dotnet --version).Trim() -cne '10.0.405') { throw 'Wrong SDK' }
if (@(git status --porcelain --untracked-files=all).Count) { throw 'Not clean' }
$PSNativeCommandUseErrorActionPreference = $true
$ErrorActionPreference = 'Stop'
# Run from an x64 Developer PowerShell for Visual Studio 18.x.
# Verify that MSBuild 18.x, x64, and SDK 10.0.405 are selected.
msbuild /version
$build = Join-Path $env:TEMP ('sr-build-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $build | Out-Null
$publish = Join-Path $build 'publish'
$inventory = Join-Path $build 'payload-inventory.json'
$stage = Join-Path $build 'stage'
$project = 'native/SessionRecovery.Preview/SessionRecovery.Preview.csproj'
dotnet restore $project --locked-mode -p:SessionRecoveryDesktopTest=true
msbuild $project /nologo /m:1 /nr:false /t:Publish /p:Configuration=Release `
    /p:SessionRecoveryDesktopTest=true /p:ContinuousIntegrationBuild=true `
    /p:Deterministic=true /p:IncludeSourceRevisionInInformationalVersion=true `
    "/p:SourceRevisionId=$revision" "/p:PublishDir=$publish"
python native/installer/stage_desktop_test.py inventory --publish $publish --revision $revision > $inventory
$inventoryPin = (Get-FileHash -Algorithm SHA256 -LiteralPath $inventory).Hash.ToLowerInvariant()
python native/installer/stage_desktop_test.py stage --publish $publish --revision $revision --inventory $inventory --inventory-sha256 $inventoryPin --stage $stage
# Set $iscc to the trusted x64 Inno Setup 7.1.1 ISCC.exe (absolute path).
# Official pinned archive: https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe
# Verify archive SHA256 8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0 before extracting/installing.
& $iscc /Qp (Join-Path $stage 'DesktopTestSetup.iss')
$setup = Join-Path $stage 'artifact\SessionRecovery-DesktopTest-Setup.exe'
$setupPin = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash.ToLowerInvariant()
[pscustomobject]@{ Revision=$revision; Tree=$tree; Setup=$setup;
    SetupSHA256=$setupPin; Inventory=$inventory; InventorySHA256=$inventoryPin }
```

Record the source tree, tool identities and hashes at the time of the trusted build; copy only the candidate EXE/inventory and the recorded pins to the lab. Hashing an arbitrary installer handed to you is not provenance or signature verification. This local build recipe is based on the reviewed source's staging/compile contract; the harness does not run the compile itself and no resulting installer is published.

## 4. Run

First run the plan (no mutation):

```powershell
pwsh -NoProfile -File .\SessionRecovery-Acceptance.ps1
```

When the VM and inputs are ready, in the disposable user's normal PowerShell:

```powershell
pwsh -NoProfile -File .\SessionRecovery-Acceptance.ps1 `
  -Run -LabUser srLab12ab34cd `
  -SourceCheckout C:\Lab\session-recovery `
  -Installer C:\Lab\SessionRecovery-DesktopTest-Setup.exe `
  -InstallerSha256 'REPLACE_WITH_SETUP_SHA256_FROM_TRUSTED_BUILD' `
  -Inventory C:\Lab\payload-inventory.json `
  -InventorySha256 'REPLACE_WITH_INVENTORY_SHA256_FROM_TRUSTED_BUILD'
```

Replace placeholders with **64 hexadecimal digits**. Do not paste the sample build hashes from CI unless you actually have those exact verified bytes. Optional `-BraveArchive C:\Lab\BraveTest.zip` uses a previously downloaded ZIP only if it matches the workflow's pinned SHA-256. Otherwise the script downloads the exact pinned Brave test archive after browser-test approval. No default browser profile is opened.

When prompted, read the operation first. Type the exact displayed token if you approve; anything else stops. The script asks separately for the initial test, duplicate install refusal, each uninstall, the synthetic capture/restore/clipboard test, and browser connector test. The app's own opt-ins are exercised only as part of the approved synthetic UI fixture. Never approve from your normal account. Keep the English-language disposable desktop unlocked and undisturbed (prefer 1920×1080, 100% scaling): the UI fixture waits for two separate roughly three-minute checkpoints. A full run can take 10–25 minutes or longer depending on network/build speed.

## 5. Interpretation

| Check | What counts as PASS |
| --- | --- |
| Silent, unchecked, checked install | Exit 0; exact inventory hashes; reviewed assembly revision; specific per-user uninstaller; no unexpected startup setting; observed selected launch behavior |
| Upgrade safety | Repeat Setup refuses while installed; package, uninstaller and synthetic sentinel hashes match; approved uninstall/reinstall succeeds; protected captured data stays byte-identical |
| UI and privacy | Repository's approved standard-user smoke completes; synthetic capture exclusion, reviewed restore cancellation and confirmed fixture restore, opt-in periodic capture, pause/resume/stop, diagnostic preview and explicit clipboard copy; 4 SRSE capture envelopes and 5 preference revisions hashed |
| Performance | Repeated installed-executable launches expose Capture and Support Report automation controls; responsiveness, working set, idle process CPU and graceful exit pass configurable acceptance budgets |
| Browser restoration | Nine isolated configurations exit 0 with verified two-page replay marker; native cases and live Brave explicitly demonstrate site exclusions and protected capture round-trip |
| Uninstall and retention | Native registration and app directory disappear, exact startup/connector values absent, protected data and legacy-location sentinels unchanged |

The default performance budgets are **20 seconds to UI readiness**, **750 MiB working set**, and **15% process CPU normalized over logical cores** during a short idle sample. These are proposed local acceptance limits, not a CI-certified benchmark. Override with `-StartupLimitSeconds`, `-WorkingSetLimitMiB`, `-IdleCpuLimitPercent`, and `-LaunchSamples`. The first launch is not guaranteed a cold-disk boot; no system caches are flushed. It does not measure animation FPS or full workload latency.

The browser fixture has a Windows + GITHUB_ACTIONS guard. The harness enables that flag **only in the isolated nine child browser test invocations**, after your explicit approval and after checking the lab profile. It does not claim those local runs are GitHub-hosted or bypass the separate hosted installer compiler gate. It uses intercepted example.org fixture URLs and Playwright fresh profile folders. This is source-level round-trip verification, not manual live-browser recovery through the installed Studio on your actual PC.

### Output

Every named test emits PASS, FAIL or SKIP. The harness stops at the first failure, timeout or declined action, so unrun stages visibly say SKIP. It deliberately leaves any partly installed candidate in the disposable VM rather than forcing cleanup. If an installer or process times out it is not force terminated. Inspect it in the VM, not on your host.

Once the initial safety checks and approval succeed, the unique report folder is:

`%LOCALAPPDATA%\SR-Acceptance-<random-guid>\`

- `acceptance-results.csv`: one row per test, duration and detail
- `acceptance-report.json`: source/candidate pins, Windows build, pass/fail/skip totals and performance measurements
- Separate installer, build and fixture logs for diagnosis

Exit codes: **0** = all tests passed (or explicitly plan-only); **1** = at least one failure; **2** = incomplete/declined. A preflight failure prints results without writing to a possibly unsafe account. A declined destructive operation stops before it executes.

### Boundaries

- No release, tags, GitHub writes, Winget updates, or uploads.
- No real session/profile testing, machine restart, crash/power-loss simulation, cross-version data migration, elevated/wrong-path setup, payload tampering, link attacks or physical monitor-layout stress tests. Test those separately in disposable VMs with explicit approval; do not infer them from this run.
- The current installer deliberately refuses upgrades in place, so this harness tests refusal plus data-preserving reinstall of the candidate rather than pretending to perform a version-to-version migration.
- Privacy checks establish the selected synthetic capture/exclusion behavior and protected envelope retention, not a full cryptographic/security audit or proof of no outbound telemetry.
- For the final independently verified hosted results, see [the agent handoff](AGENT-HANDOFF.md). The original PowerShell script was parsed and plan-run on Windows; the separately guarded hosted adapter exercised the full lifecycle. The full local interactive harness itself was not run. Treat the first local run as validation of the local harness as well as of Studio.
