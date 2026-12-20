# Session Recovery Studio 5.2 for Windows x64

Studio 5.2 uses a new folder and sign-in entry. Keep your old files. Quit earlier builds and avoid overlapping automatic capture schedules. Sign-in registration is optional. A signed-in session is needed for workspace capture. Windows can disable startup entries independently.

## Page comparison with v4.0.1 and 5.1

| v4.0.1 destination | Native 5.1 baseline | 5.2 behavior and differences |
| --- | --- | --- |
| Dashboard | Score, storage, recent captures, counts, capture clock and quick actions | Background capture can resume without keeping the dashboard open after sign-in. Review startup registration in Diagnostics. |
| Snapshots | Search, compare, notes, pins, previews, drill and saved tabs | Startup review selects the last readable local capture at or before the interruption. Later captures and imported entries cannot displace it. A record can still reference an unavailable app. |
| Workspaces | Name a capture and selectively reopen it | Clear the name to remove it from Workspaces. The capture stays in Snapshots. |
| Exclusions | App, folder and site rules, suggestions in Diagnostics | Optional origin-only storage applies after website exclusions. A saved origin reopens the site root. Existing data is unchanged. |
| Recovery Kit | Password-protected or readable JSON export, import preview, protected local backups | Native formats only. JSON contains private data. No automatic import of old data. |
| Settings and Automatic protection | Appearance, language, file references, shortcut, fixed intervals, tray, hotkey, limits, backup and launch order | Custom 1–240 minute interval, 1–8760 hour review age and 1–240 recent captures. File references and VLC playback are separate. Choose every sign-in, interruptions only or no prompt. |
| Diagnostics | Storage health, app availability, restore history, system events and optional redacted report | Check startup registration and review a pre-restart workspace from the event section. A Windows event can be written after the actual failure. |
| About | Manual check or optional daily downloads with SHA-256 checks | Run verified Setup manually. No unattended execution of unsigned downloads. |
| Restore a session | Separate selective review, launch confirmation and optional safety checkpoint | The interruption prompt can open a review. It cannot launch saved apps. Cancel leaves them closed. |

## How to test

1. Save a harmless local capture, then choose Automatic protection, three minutes, Start at sign-in and Continue after Studio exits. Enable recovery after interruption. Leave every-sign-in review off.
2. Close Studio. Expect a tray worker and another capture after the interval with eligible windows available. Stop using the tray before uninstalling.
3. After a normal Windows restart and sign-in, expect the worker to resume. Windows may delay startup. Open a disposable app and check for a new snapshot after the interval.
4. For a safe interrupted-process test, save work, close Studio and end only the 5.2 protection worker in Task Manager. Reopen Studio. Expect Review and Skip if there is a recent readable local snapshot. Do not power off the PC.
5. Choose Review. Inspect the recovery point and cancel. Expect no replay. An acknowledged interruption should not prompt a second time. Use Diagnostics for Windows restart events.
6. Enable review at every sign-in to test a normal sign-in prompt. Disable both review options to suppress prompts.
7. Preview the support report. Only copy it if desired. Report each result as observed, failed or untested.

## Limits

The hosted test invokes the registered command under a disposable Windows account and terminates its worker. It does not reboot Windows or simulate electrical failure. A crashed worker requires a later start or sign-in. Protection does not run while signed out. The native app keeps snapshots protected, strips query strings and fragments, and avoids reconstructing open tabs from general history. The store reserves 16 of 256 records for manual use. The v4.0.1 maximum of 1,000 recent captures, every legacy media player, identical translations and arbitrary website state are outside this build.
