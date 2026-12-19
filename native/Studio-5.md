Session Recovery Studio 5.0.0 is a native C# desktop app for Windows 10 x64 (1809 or later) and Windows 11 x64. Download **Setup.exe** and run it as a standard user. The installer is unsigned. Compare its SHA-256 with the published value before running it.

Studio starts with a separate profile. Existing PowerShell and earlier C# test data stay in place. There is no migration. Prior scheduled tasks are independent. Avoid running two protection schedules at the same time. To reinstall this version, uninstall Studio first. Uninstall preserves your local data.

### Changes since 4.0.1

| Destination | What to try |
| --- | --- |
| Dashboard | Check the recovery score, local storage, snapshot counts, tab trend and next capture. |
| Snapshots | Search captures, compare changes, pin an entry, add a note, inspect saved tabs or enable manual window previews. |
| Workspaces | Name a capture and review a selection before reopening it. |
| Exclusions | Set application, folder, domain and exact address rules. Diagnostics can suggest exclusions. |
| Recovery Kit | Export an encrypted kit or readable JSON. Review before importing. Protected local backup files require the original Windows account. |
| Settings | Choose language and appearance, create a desktop shortcut, or open protection settings. |
| Automatic protection | Choose an interval, startup and tray behavior, idle and battery limits, local backup folder, retention and app launch delays. Protection runs while Studio is running. Enable close to tray to keep it running, and use Quit in the tray to stop. |
| Diagnostics | Check storage, run a recovery drill, review events and preview a redacted support report before copying it. |
| About | Check GitHub for updates on demand. Compare the displayed SHA-256 with your download. Installation is manual. |
| Restore a session | Review the exact items in a separate window, cancel or confirm. Optional pre-restore checkpoints let you review the previous workspace. |

### Browser recovery

Use Smart or Captured mode with regular browser windows. The optional connector is unnecessary for the tested Chrome, Brave and Chromium flows. Without it, visible tabs can switch briefly. Leave windows unminimized and avoid typing during capture. Private, internal and extension pages are outside the supported flow. Detection may depend on browser language and layout. Avoid sensitive pages. Queries and fragments are removed, and a hidden scheme can be inferred. Sites may require sign-in again. Studio does not recover unsent messages or arbitrary web video positions.

### Verify your installation

1. Finish Setup with Launch selected. Expect the dashboard and a Start menu shortcut.
2. Open two ordinary pages in Chrome or Brave. Enable three-minute protection in Smart mode. Expect a new snapshot with the tab count.
3. Save your work, close the browser, review the snapshot and cancel. Expect no launch. Review again, confirm and check the pages that actually reopen.
4. Check the position and size of one ordinary app window. Some apps manage their own layout.
5. Preview Diagnostics before copying. No automatic report upload occurs.

Hosted tests use disposable profiles on Windows build 26100. They verify both requests for two synthetic pages per browser. Windows 10 hardware, real power loss, existing personal profiles and every display or browser configuration have not been tested. Full behavioral equivalence with 4.0.1 is not claimed. In particular, Studio uses a running tray app instead of the old scheduled tasks, and avoids reconstructing closed tabs from general browsing history.
