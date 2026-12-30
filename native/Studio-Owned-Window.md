# Private Aurora integration: one owned window

This Recovery Studio slice adds a single actual action that does not launch
anything: remember this preview window’s size and position, then review and
move that same HWND. It is not a restore of other apps, documents, browser
sessions, workspaces or unsaved memory, and an opened/DPAPI-readable legacy
snapshot stays strictly read-only.

The new Home action shows a saved/not-saved state, exact reviewed position
and size, a protected pre-move checkpoint, and plain-language progress and
receipt. No save or move is initiated by searching, recording a sample, opening
a file, starting the app, or choosing Undo review. Replace requires an explicit
choice and the same capture that was shown when the dialog opened. Moving
requires a separate explicit confirmation, matching protected bytes and
installation identity, the same display/work area/DPI, a normal window that
belongs to this process, and unchanged current bounds after approval. Nothing
is silently clamped or sent to another monitor.

Only this-preview layout and move metadata is stored under
%LOCALAPPDATA%\Bilalmesk\Session Recovery Preview Data\Own Window Layout.
It stores neither usernames, window titles, launch paths, documents nor URLs.
The identity, captures and receipts are independently sealed with existing
Windows CurrentUser DPAPI. A missing, corrupt or foreign identity cannot
adopt, reset or overwrite another layout. Per-attempt receipts preserve the
pre-move geometry and distinguish not-started, unknown, requested and
verified. A requested or unknown move is never retried. A verified move offers
a review of the previous geometry, not Undo execution. This is not a
power-loss durability claim.

## Native verification before any handoff

Use a fresh disposable Windows x64 profile with no existing preview, data
or legacy installation. Compile the exact private revision and add only
synthetic sentinels if checking isolation. From the real default Home:

1. Open Window layout and cancel. No layout directory/identity should exist.
2. Put the preview HWND in normal mode fully on one display. Save its
   layout; verify its fixed data directory contains encrypted files only.
   Move and resize that exact window, open the review, and cancel. Check
   window geometry and receipt count did not change.
3. Review again, explicitly choose Move this window, see the progress and
   one verified receipt, and confirm it returned to the exact saved bounds.
   Review the previous layout; verify it only shows the checkpoint and does
   not move the window. Restart; verify no automatic motion.
4. Review a changed/foreign or differently scaled/displayed layout and verify
   no movement. Open a selected v1 snapshot and verify that route still never
   exposes a move or restore action. Check keyboard focus, compact Arabic,
   high contrast and a non-primary current display. Confirm no legacy state,
   install files, or unrelated windows changed.

Portable contracts exercise protected-shape storage, claims and outcome
reconciliation with a synthetic codec. The explicit disposable-native test
entry is native/Verify-Preview.ps1 -Mode WindowsDesktop -OwnedWindowLayout.
It sets and measures only the exact preview-owned HWND, tests both English
and compact Arabic with mirrored UI, review and cancellation, stale-geometry
rejection, the real owned move, encrypted records and review-only Undo. It
uses a fresh fake Preview Data directory on the hosted runner, not someone’s
profile, and emits no artifacts. No installer, stable product or WinGet
actions are part of the proof.
