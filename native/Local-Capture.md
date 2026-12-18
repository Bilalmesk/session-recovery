# First local capture slice

The capture service discovers ordinary visible desktop application windows and local File Explorer folders in the current interactive Windows session. It does not recover document/editor buffers, browser sessions, other virtual desktops, or packaged host processes. App records contain the observed executable's local path and no parameters. Folder records contain the current local Explorer location, not its full tab history. Unavailable, inaccessible, remote, linked, offline, shell-namespace, and known browser or helper entries are omitted. An unknown application can still be a browser; this service never inspects its private mode, titles, windows' contents, URLs, profiles, options or arguments. Nothing is saved until the user selects which items to keep.

## Studio wiring

- In Recovery Studio choose **Capture → Capture now**. The Capture view stays independent of the sample timeline and legacy file review. The history starts with no capture until you explicitly save one.
- The preview lists names and types, with none selected by default. Select only the rows you want, then **Save capture**. **Cancel** or **Escape** drops the in-memory draft without writing anything. Navigation away also cancels; it remains locked only while a confirmed save is completing.
- History shows the saved date and safe app/folder counts, or an unavailable status for an unreadable record. No history row launches a file or applies a layout. Disabling restore in this view does not imply data is available in the legacy history.
- A future approved restore view can use `Read(id, expectedSourceSha256)` from the protected local store only. Treat changed, missing, unavailable, or revalidation failure as a hold. A user-selected legacy file or sync import cannot become a restore plan through this service.

## Discovery and storage contracts

- Documented Win32 inventory: [top-level windows](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-enumwindows), [window owner's process](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getwindowthreadprocessid), [DWM cloak](https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute), [process image path](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-queryfullprocessimagenamew) via a limited-query process handle and matching user token SID. COM [IShellWindows](https://learn.microsoft.com/windows/win32/api/exdisp/nn-exdisp-ishellwindows) enumerates Explorer and other Shell windows; read a location only after matching a visible Explorer-class HWND in the verified system Explorer process. Explorer accesses run on a private STA.
- Under the current user, capture files live in a new subdirectory of the side-by-side Preview Data directory (not the legacy session store). Uses the existing SRSE v2 envelope with [Windows CurrentUser DPAPI](https://learn.microsoft.com/dotnet/standard/security/how-to-use-data-protection), bounded typed payload, distinct purpose, per-record GUID and UTC, and an exact encrypted-byte digest. DPAPI is local protection, not protection from software running as the same user.
- Record creation stages protected bytes and flushes them before same-directory no-overwrite publication. Readers ignore staging files. Use only fixed local profile storage and reject linked/offline locations. Cancellation and protection failures do not publish a record; no portability or data migration is implied. History is bounded and add-only: the current cap of 256 records is reported without silently deleting an older one. This change does not claim power-loss durability of Windows directory metadata.
- There is no automatic launch, background capture, app data or browser extraction, network/sync, separate path import, or settings migration in this slice.

## Verification

`SessionRecovery.Contracts` verifies discovery projection and selection with portable synthetic providers, secure publication/reopening and byte checks, duplicate names, stale/unknown selections, cancel/error behavior, link rejection, missing/damaged rows and tamper detection. Its Windows branch also uses real current-account DPAPI on synthetic values under a disposable temporary directory.

The hosted branch can opt into the separate Windows smoke with
`pwsh -NoProfile -File native/Verify-Preview.ps1 -Mode WindowsDesktop -LocalCapture`.
It refuses existing legacy or preview data, creates its own synthetic window,
cancels once, then selects only that owned fixture and saves one protected record
in each of English and Arabic. No capture history or screenshots are uploaded.

Before release, also perform a disposable Windows Explorer smoke: run two owned sample desktop application windows and open a local temporary fixture folder in Explorer, then drive **Capture now → select fixtures → Save → reopen history**. Check selected counts and bytes, cancellation, a folder/app becoming missing, that no browser/session/system or raw caption data is captured, and that a separately opened legacy session cannot be promoted. No user files, data, apps, or profiles belong in that run.

### Separate standard-user launch lab

The existing opt-in local lab is not part of the hosted capture-and-review
check. On the approved disposable, interactive standard-user Windows desktop,
the launch lab captures one owned synthetic app and one owned temporary
Explorer location. It proves app-only consent first, with the folder staying
closed. Then it returns to the same protected capture and separately selects,
reviews and consents to the folder only. Before seeding and again before folder dispatch,
a complete class-only Win32 census must find no existing cabinet, across
processes, visible or not. A request acknowledgement is separate from
observing one new visible cabinet that reports the exact fixture location:
the lab correlates its HWND through complete Win32 censuses and one
unambiguous COM location report. This is not proof of an active/selected tab.
The app must stay closed in the folder-only phase. Both append-only receipt pairs and the source
bytes are verified. The test does not promise a new Explorer process or close
Explorer after folder verification; the fixture folder can remain in the
disposable account. No existing windows, user files or real profiles belong
in this run. The unchanged gate is:

    native/Verify-Preview.ps1 -Mode WindowsDesktop -LocalCaptureLaunch

The portable receipt contracts and a Windows cross-build do not execute or
pass this interactive standard-user launch lab.
