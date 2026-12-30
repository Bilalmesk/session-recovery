# Session Recovery · isolated native preview

This is a source-only checkpoint of the Windows rewrite. It is not a replacement
for the installed utility. It contains a .NET 10 reader, a non-executing review
of snapshot metadata, a WinUI 3 timeline that reads **only bundled examples**,
and synthetic checks. No installer, capture engine or restore executor is wired
to this preview. Do not point any sample directory at an active data home.

## Verification

In a fresh local checkout or extracted checkpoint folder, install a .NET 10 SDK
(tested with 10.0.405) and PowerShell 7.4 or later. Restore uses committed NuGet
lockfiles. From the folder **above** `native` run one of the following:

| Mode | Command | What it establishes |
| --- | --- | --- |
| Portable | `pwsh -NoProfile -File native/Verify-Preview.ps1` | Synthetic reader, review, pause and timeline checks. A real current-user DPAPI round-trip runs only on Windows. |
| Windows build | `pwsh -NoProfile -File native/Verify-Preview.ps1 -Mode WindowsBuild` | Also builds and publishes the unpackaged preview and the test harness into a fresh temporary directory. Does not run UI Automation. |
| Windows desktop | `pwsh -NoProfile -File native/Verify-Preview.ps1 -Mode WindowsDesktop` | Also drives the English and Arabic sample timeline using UI Automation and verifies the sample files remain unchanged. |

On Windows use a disposable x64 Windows VM with the Windows SDK, WinUI
development tools, .NET 10 Desktop Runtime and VC++ x64 runtime. The desktop
gate requires an interactive session; CI without one should use WindowsBuild
and mark UI validation as pending. The scripts do not publish to a service,
build or run an MSI, register a tray, install updates, or use the old app's data.
The temporary desktop build is left for inspection.

The Windows shell includes a synthetic Timeline → Preview → Restore review
flow that shows read-only metadata and sample pause state. It cannot execute
a restore. Only English and Arabic are wired in this preview. The settings
summary and [v2 envelope experiment](SessionRecovery.Core/EnvelopeV2.md)
are tested separately and do not change the installed app or open live data.
Full behavior, nine-language coverage, accessibility, high-DPI rendering,
actual Windows performance and rollback remain release gates. See
[the core contracts](SessionRecovery.Core/README.md) and
[the Windows test plan](SessionRecovery.Preview/README.md).

## Draft pull request checks

The dedicated preview workflow builds the exact head of the same-repository
validation branch on disposable hosted Linux and Windows runners. It runs the
portable contracts, Windows build/DPAPI mode, and a separate Windows Desktop
job for the synthetic standalone preview. The desktop job fails if its runner
does not have an interactive desktop; a green build does not count as a
desktop pass. A separate, dependent fixture job compiles Setup from the
same verified app source and installs and removes only the synthetic preview
in its own disposable hosted profile. No job uses signing secrets, uploads
binaries, touches a user's installation, or releases anything. The explicitly
authorized documentation capture changes opt in on their first automatic
synchronization only, retaining exactly three synthetic app-surface PNGs and
the source revision. Ordinary builds and reruns do not capture or upload images.
The existing product's normal repository checks and release process are unchanged.

Repeat the desktop gate on an isolated interactive Windows test VM for further
theme, scaling and hardware checks. Even a green hosted desktop smoke does not
verify installed-app migrations, existing sessions, rollback, screen-reader
behavior, high-DPI scaling, or Windows performance.
