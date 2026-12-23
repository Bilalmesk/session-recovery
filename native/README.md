# Session Recovery Studio · native Windows app

The native product, written in C# on .NET 10 with WinUI 3. It is what ships as
**Session Recovery Studio 5.0.0** (released 19 December 2026 as `Setup.exe`) and
what 5.1 to 5.3 have been built on top of. The PowerShell 4.x product lives in
`src/` and `installer/` and is kept as the previous version.

This folder is a working application, not a preview:

| Part | Project | What it does |
| --- | --- | --- |
| Contracts and tests | `SessionRecovery.Contracts` | Portable checks over the reader, store, restore plan, receipts, browser readers and preferences. Runs on Linux and Windows. |
| Engine | `SessionRecovery.Core` | Snapshot reader (SRDP1, DPAPI, gzip), protected capture store, window and Explorer capture, Chromium and Firefox session readers, approved restore with a receipt journal, automatic checkpoints, Recovery Kit transfer, comparison, drill, insights, preferences. |
| Presentation logic | `SessionRecovery.Presentation` | The view-independent rules the Studio binds to, with its own checks in `SessionRecovery.Presentation.Tests`. |
| App | `SessionRecovery.Preview` | The WinUI 3 Studio and tray: Dashboard, Snapshots, Workspaces, Exclusions, Recovery Kit, Settings, Diagnostics, About, Automatic protection and Restore, in nine languages. |
| Windows harness | `SessionRecovery.Preview.Smoke` | UI Automation harness that drives the real window: review, capture, restore, layout and benchmark modes. |
| Installer | `installer/` | Inno Setup scripts, staging and the installer wiring tests. |

The folder name `SessionRecovery.Preview` and the assembly names are historical.
The product name, the installer and the release are Session Recovery Studio.

## What is verified where

Portable checks run anywhere with the .NET 10 SDK (tested with 10.0.405):

```text
dotnet run --project native/SessionRecovery.Contracts -c Release
dotnet run --project native/SessionRecovery.Presentation.Tests -c Release
python -m unittest discover -s native/installer
```

`native/Verify-Preview.ps1` adds the Windows modes: `Portable` for the
synthetic checks, `WindowsBuild` to build and publish the unpackaged app and
harness into a fresh temporary folder, and `WindowsDesktop` to drive the real
window with UI Automation. The desktop gate needs an interactive session; a
green build is not a desktop pass.

Hosted runners prove the build, the contracts, DPAPI, the synthetic desktop
flow, an installed capture-and-restore lab with disposable fixtures, and the
installer compile. They do not prove installed upgrades over a real 4.x
installation, rollback, screen-reader behaviour, high-DPI rendering on unusual
monitors, or Windows performance on a specific machine. Those stay release
gates and belong on a disposable Windows VM, never on a working profile.

## Moving from Session Recovery 4.x

The native app keeps its own capture profile, so it does not read the 4.x data
home by itself. `LegacyImport` reads that folder when asked, copies verified
snapshots with their original capture times, and marks them imported. It only
reads: nothing in the 4.x folder is renamed, rewritten, deleted or quarantined,
and a second import copies nothing. Diagnostics offers the import when a 4.x
home is present.

## Related documents

- [Studio 5.3](Studio-5.3.md) — the feature comparison with 4.0.1 and the recovery checks
- [Studio 5.2](Studio-5.2.md), [Studio 5](Studio-5.md) — earlier delivered slices
- [Core contracts](SessionRecovery.Core/README.md) — what the reader and store promise
- [Windows test plan](SessionRecovery.Preview/README.md)
- [Studio rewrite coverage](Studio-Rewrite-Coverage.md) — parity and delivery order
