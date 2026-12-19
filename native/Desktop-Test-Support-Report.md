# Desktop Test support report v1

Use this only in **Session Recovery · Desktop Test**. The standard Preview
and the older app do not expose the support report.

1. On the Capture history screen, open **Support report**.
2. If you want to describe one test trial, choose what you saw for capture
   and restore. After **Confirmed**, you can say what visibly opened. Leave
   anything you do not know as **Unknown**.
3. Select **Generate report** and read the preview. Changing a choice clears
   it; generate again to see the new version.
4. Select **Copy report** only if you want the displayed text on your Windows
   clipboard. You decide if and where to paste it. Keep the app open until
   you paste if you want to share it.

The report uses a versioned text format: the loaded Desktop Test build's
numeric version and, when its matching SDK stamp is available, a short Git
revision; the Windows build and numeric .NET version; allowlisted CPU
architecture labels; and your choices for this report. The two latest stage lines reflect the in-memory capture and restore controls in the current window. They can describe different trials. They reset with a fresh window. The restore stage distinguishes an acknowledged request from an observed window in the directly launched process. It cannot verify the contents of a document, Setup or uninstall.

| Code | Observed stage |
|---|---|
| C01 / C02 / C03 | Inspection timed out, inspection failed, or save failed |
| R01 / R02 | Capture unavailable or target review blocked |
| R03 / R04 | Request outcome unknown or prior request prevented replay |
| R05 / R06 | Capture or target changed, or request incomplete |

The report reads no capture,
history, log, file, title, URL, account name, machine name, key, command line
or raw error. The app does not upload or save the report. Copy requests
plain-text clipboard content without Windows clipboard history or roaming;
the app does not clear or recall an earlier explicit copy.

Selecting **Confirmed** means you reported seeing and accepting a restore
prompt, not that the app dispatched or completed a restore. A visible result
also remains your observation. Local Diagnostics may show separate restore receipts by item number. The copyable report never imports those records. Leave user observations **unknown** when uncertain. No counts,
paths or confirmations are inferred from previously opened snapshots. The
report is for support, not proof of installed or restore behavior.

If the Desktop Test never opens, there is no report to generate. Instead,
note the Desktop Test version if visible in Windows Settings, the Windows
build from `winver`, which step you reached, whether you confirmed restore,
and what actually opened. Do not send screenshots containing personal
details or raw logs.

## Native checks before handoff

The portable tests execute the formatter/session with synthetic data and
inspect the Desktop Test-only clipboard boundary. They do not exercise an
actual WinUI dialog or clipboard. On the separately verified exact Windows
Desktop Test and guarded Setup build, use a disposable standard account to
check these before handoff:

- No Preview or legacy button. The Desktop Test's Capture history button,
  dialog and fields are legible in English and Arabic; verify keyboard
  entry, Escape, focus return, and compact layout at 150%/200% scaling.
- Open, close, press Generate and change choices without copying. None
  should change the preexisting clipboard. Open/cancel a capture and return
  to the report; an earlier preview must not be reusable.
- Explicit Copy puts the exact frozen preview on the clipboard, without
  Windows history or roaming. Try one clipboard-occupied fixture and
  confirm refusal is reported without disclosing a native error. Verify
  neither closing the window nor leaving Capture can publish a late report.

The report still does not establish full restore parity or prove that
Windows opened a target. The owner tests their real recovery separately.

References: [WinUI dialog ownership](https://learn.microsoft.com/windows/apps/develop/ui/controls/dialogs-and-flyouts/dialogs),
[Windows Clipboard privacy options, available from Windows 10 version 1809](https://learn.microsoft.com/uwp/api/windows.applicationmodel.datatransfer.clipboard.setcontentwithoptions),
[SDK assembly metadata](https://learn.microsoft.com/dotnet/standard/assembly/set-attributes-project-file).
