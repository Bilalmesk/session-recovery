# Session Recovery Studio 5.3 for Windows x64

Use one C# version at a time. Earlier data and startup registrations stay separate. Stop older tray workers before enabling automatic protection here.

## Feature comparison with v4.0.1

| Page | Native Studio |
| --- | --- |
| Dashboard | Score, storage, counts, recent captures and protection clock. Automatic capture can continue in the tray. |
| Snapshots | Search, compare, notes, pin, preview, drill and saved tabs. Archive an unpinned capture without deleting it. Undo points remain protected. |
| Workspaces | Assign or remove a name without deleting the snapshot. Review a saved workspace again after a completed restore. |
| Exclusions | App, folder and website rules, suggestions and optional origin-only storage. Existing captures stay unchanged. |
| Recovery Kit | Protected native backup, password export, readable JSON and import review. JSON can contain private data. No legacy data migration. |
| Settings | Appearance, language, file references, VLC playback, hotkey, launch order and backup. Local files opens folders or returns recent archived items to history. |
| Automatic protection | 1–240 minutes, up to 1,000 recent captures and 3,650 days, 16 manual slots reserved out of 1,024. Optional startup and tray worker. |
| Diagnostics | Check startup, storage, app availability, restore history and Windows events. Preview a redacted report before copying it. |
| About | Select version text, check manually or download updates daily with SHA-256 verification. Run Setup manually. |
| Restore a session | Review selected items and exact targets. Codex resolves through the registered package. Desktop apps launch in their own folders. A completed request requires fresh confirmation before repeating. Uncertain requests stay blocked. |

## Recovery checks

1. Save an ordinary snapshot. Enable three-minute protection, continue after Studio closes, sign-in startup and interruption review. Leave every-sign-in review off.
2. Close Studio with eligible apps open. Expect a new capture after the interval. Restart Windows normally and sign in. Allow time for Windows startup and another capture.
3. Save your work. With Studio closed, end only the 5.3 protection worker in Task Manager and reopen Studio. Expect a prompt for a recent readable local snapshot. Review and cancel. Expect no launches and no repeated prompt. Never force a power loss.
4. In Snapshots archive an unpinned test capture. Return it through Settings. Expect it back in history.
5. Test each application with saved work. Capture, close, review and restore. Check for a visible window. Close it again and repeat from the same snapshot with fresh confirmation. Report apps and results without personal paths.

## Limits

Hosted checks exercise the registered command and process interruption, without rebooting or cutting power. A stopped worker requires another start or sign-in. Windows can disable startup. Protection requires a signed-in account. Studio protects local records and removes URL queries and fragments. It does not infer open tabs from general history. Full legacy player coverage, identical translations, website drafts and arbitrary media state are not guaranteed.
