
## Release assets

A release carries, beside each other:

| Asset | Built by | Notes |
| --- | --- | --- |
| `SessionRecovery-<version>.msi` | `Build-MSI.ps1` | Per-user install (`Scope="perUser"`, under `%LOCALAPPDATA%`), no elevation. |
| `SessionRecovery-<version>.msi.sha256` | `Build-MSI.ps1` | Hash of the MSI. |
| `SessionRecovery-<version>-portable.zip` | `Build-Portable.ps1` | The same payload unpacked, for a machine where MSI installation is forbidden by policy. |
| `SessionRecovery-<version>-portable.zip.sha256` | `Build-Portable.ps1` | Hash of the zip. |

Both builders run in the `Build MSI` job of `.github/workflows/ci.yml`, in that
order, so the zip always carries the binaries the MSI packaged. There is no
automated release job: whoever cuts a release uploads all four files to the
release page, and the portable pair is not optional, because the machine that
tests this app most often refuses MSI installation outright (Windows Installer
error 1625).
