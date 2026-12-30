# Controlled Windows capture, restore and reconciliation proof

This is a private-stage native contract, not a product restore button. It is
internal to the Windows test harness and deliberately refuses a local user's
desktop. The preview continues to open snapshots for read-only review.

- **Capture:** Create one owned Win32 fixture window in a fresh temporary
  workspace, require HWND visibility and exact process ownership, and read its
  live bounds. No desktop scan, screenshot, app command line or browser data.
  Seal the capture and a second live pre-restore Undo observation using the
  existing mandatory Windows CurrentUser DPAPI v2 envelope. Never write the
  clear document to disk. The statement about its coordinates is relative to
  this same native fixture and DPI context, not cross-monitor migration.
- **Admission:** Bind one reviewed app ordinal and scope to both fingerprints
  and a fresh attempt ID. Consume the attempt before claiming the app. Recheck
  exact source and Undo in the fixture child; do not load commands or paths from
  the payload. The only allowed executable is this exact test apphost, with
  fixed internal roles. The earned claim is flushed before any OS launch.
- **Evidence:** The worker writes a claim, an acknowledged request, then
  separately verified owned-HWND evidence. The controlled child counts every
  entry and is recoverable by exact executable, timestamp, PID and private
  synthetic caption. No external application, browser, shell, document or
  network activity. The optional controller can stop only the process
  instance for its exact disposable worker, never its spawned process tree.
- **Interruption:** Stop the worker before claim, after claim before launch,
  after launch before acknowledgement, and after acknowledgement. Re-open the
  receipt from disk. An unclaimed target is not started and only eligible to
  appear in a fresh review; a claim without acknowledgement is unknown even
  when the lab independently knows a child opened. A request is not a verified
  effect. An already consumed fixture approval is refused even if the
  worker died before claim. No automatic replay or rollback.
- **Undo:** A separate review may be offered only after a verified effect and
  an unchanged pre-restore checkpoint. The test proves this evidence link and
  leaves the originally captured window unchanged. It does not execute Undo
  or recover unsaved documents. Tests exercise controlled process interruption
  only; they are not NTFS/system power-loss durability proof.

After separate approval, run on an interactive same-repository
GitHub-hosted Windows PR build:

    native/Verify-Preview.ps1 -Mode WindowsDesktop -ControlledWindowsRestore

This must finish the ordinary native smoke first, then test only the owned
fixture. Never enable docs images, benchmarking, installer delivery or release
for this gate. No production capture, automatic scheduling, legacy migration,
stable installer/update or WinGet behavior changes.
