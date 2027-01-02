# The control command line

`SessionRecovery.Control.exe` is the port's answer to `src/Control-SessionRecovery.ps1`: fifteen
commands for scripts, shortcuts and other tools, spelled and answered the way the old script
spells and answers them.

## Why a separate binary, and why Windows subsystem

Two callers want opposite things.

A **script** wants the answer on stdout and the result in the exit code, so that
`$status = & SessionRecovery.Control.exe status` and `if ($LASTEXITCODE -eq 0)` both work.

A **shortcut** wants nothing to appear. A console-subsystem program opens a black window for the
fraction of a second it runs, every time it runs, and the only person who ever notices is the one
who double-clicks it.

A WinUI app cannot serve the first caller at all: it has no clean stdout, and starting the whole
app to answer "what is my storage health" is the wrong shape.

So the client is its own binary, and it is a **console-subsystem** executable.

The first version was Windows-subsystem, on the reasoning that a shortcut should not flash a black
window. The proof step killed that: PowerShell neither waits for a GUI-subsystem process nor
captures its output, so `$status = & SessionRecovery.Control.exe status` came back empty and
`$LASTEXITCODE` was whatever the previous command left there. A script's two requirements are the
answer and the exit code, and the Windows-subsystem build lost both. The window a shortcut would
flash is the smaller problem, and it is the one with a workaround: a shortcut that runs a control
command is set to **Run: Minimized**, and the tray app remains the no-window way for a person to
capture or restore.

The lesson is worth keeping: the choice was made for a caller who does not run in CI, and the
caller who does run in CI is the one that found it.

## What is frozen

The pipe name `SessionRecoveryControl`, the request `{"command":"...","name":"..."}` written as one
UTF-8 line, and the reply `{"accepted":true}` read as one line. The request gains an optional
`"unattended":true` when `-Unattended` is passed and is byte-for-byte the old two fields when it is
not, so a request from this client is indistinguishable from the old script's until it asks for
something the old script could not. Other people's shortcuts and
scripts already speak that; a new app that answers on a different pipe, or the same pipe with a
renamed field, breaks them silently.

The proof is the old client driving the new app: `Control-SessionRecovery.ps1` itself, unchanged,
run against the C# tray app, giving the same answers and the same exit codes. A C# client proved
against a C# server written to match it proves the two halves agree with each other, not with what
shipped.

## "Accepted" means dispatched, not done

The pipe answers `{"accepted":true}` as soon as a command is queued for the app's UI thread - the
old server did the same, and a script's timing is built around it. It does not mean the command
ran. A command that the app cannot carry out right now (protection is off, a restore window is
already open, no workspace has that name) writes the reason into the Studio's own status line, in
words a person can act on, and the reply carries the same sentence in `refused`, because silence
would be a lie a script believes.

A script that needs to tell the two apart can: the reply carries `refused` beside `accepted` when
the app took the command and could not run it.

    {"accepted":true}                                   dispatched, and it ran
    {"accepted":true,"refused":"the capture page ..."}   dispatched, and it did not run
    {"accepted":true,"pending":true}                     dispatched, and not decided yet

`pending` means the app had the command and had not decided within one second - it is neither done
nor refused. The Studio's status line carries the outcome when it arrives; a script that must know
should run `status` rather than assume either way.

The old client parses the reply with `ConvertFrom-Json` and reads no field, so the first field
being exactly what it was means the old script is untouched. This is how a frozen wire is extended
rather than unfrozen. The port's own client prints the old accepted line, then a `Refused:` line,
and exits 1 - a script that only reads the exit code must not see success for a command that did
not run. 

The client waits 2500 ms to connect and 2500 ms for the answer, which is what `Send-SRControl` in
the old product waits. A command queued to a UI thread that is busy, modal or gone is a hang, and a
hang in a script driving a recovery tool is indistinguishable from the tool being broken.

## The commands

Eight reach the running app over the pipe:

    snapshot  pause  resume  restore-latest  undo-restore
    workspace-save  workspace-restore  workspace-delete

Seven run locally, because they are the ones a person needs when the app is not running - at boot,
before anything has started, when something has already gone wrong:

    status  workspaces  storage-health  storage-cleanup  confidence  drill  verify

## Exit codes

    0   the command ran and said so
    1   the command ran and failed, or the arguments were wrong, or verify found a corrupt capture
    2   the command needed the running app and the app was not there

`snapshot` is the exception: with no app listening it falls back to capturing locally, because that
is the case a scheduled task hits.

## What each command does in the port

| Command | What it does | Where the result goes |
| --- | --- | --- |
| `snapshot` | Takes a manual capture of everything eligible - the same capture the review page takes once a person confirms - without needing any page open | The capture appears in history; the count in `status` rises |
| `pause` / `resume` | Flips the automatic-protection pause | `status` reports the background state; refused with a sentence when protection is off, because there is nothing to pause |
| `restore-latest` | Opens the Studio's restore window on the newest readable capture | The window; a person still confirms what will open |
| `undo-restore` | Opens that window on the checkpoint taken before the last restore | The window; refused with a sentence when there is no such checkpoint |
| `workspace-save` | Takes a capture, then names it | `workspaces` lists the name |
| `workspace-restore` | Opens the restore window on the named workspace | The window; refused with a sentence when no workspace has that name |
| `workspace-delete` | Removes the name from the capture it was on | `workspaces` stops listing it |
| `status` | Snapshots, size, newest, background state, the data folder it read | stdout |
| `workspaces` | Named workspaces with their counts and times | stdout |
| `storage-health` | Snapshot count, unreadable and partial files, the data folder | stdout |
| `storage-cleanup` | Reports what it would quarantine; `-Apply` does it | stdout |
| `confidence` | Score, grade and findings | stdout |
| `drill` | Whether the newest capture can actually be restored, item by item | stdout, exit 1 when it cannot |
| `verify` | Every capture checked against its own digest | stdout, exit 1 when one is corrupt |

## Where this deliberately differs from the old script

`storage-cleanup` in `Control-SessionRecovery.ps1` acts on a bare call: run it and it removes what
it thinks is junk. The port does not copy that. A bare `storage-cleanup` reports what it would
quarantine and how much it would free, and touches nothing; acting takes `-Apply`:

    SessionRecovery.Control -Command storage-cleanup          report only
    SessionRecovery.Control -Command storage-cleanup -Apply   do it

The person running a cleanup command on a recovery tool is by definition already having a bad day,
and a script that calls it without knowing what it does should not be the thing that removes their
data. This is a deliberate difference from the old product, not an oversight, and a script ported
across gets the safer behaviour without changing a line.

**A restore asks before it opens anything, unless the caller says otherwise.** The old tray started
the Studio with `--restore-manual` and `--restore-prompt`, and `--restore-manual` restored without
asking anyone. By default the port opens its restore window instead, where a person sees what will
open and confirms it: a command that closes windows and reopens them is the most destructive thing
this product does, and a scheduled task is exactly the caller that cannot be asked whether now is a
good time.

That capability is not gone, because a script that used to restore unattended should not become
impossible. `-Unattended` skips the confirmation:

    SessionRecovery.Control -Command restore-latest                  asks first
    SessionRecovery.Control -Command restore-latest -Unattended      does not ask

It is the same shape as `storage-cleanup`'s `-Apply`: the safe thing happens unless you say
otherwise, and the flag that skips the safe thing is named after what it skips, so reading the
script out loud tells you what it does. It applies to `restore-latest`, `undo-restore` and
`workspace-restore`.

`-Unattended` is not a bypass. It drives the same consent object the window drives, in the same
order - review, present, the same "may open" check, open - and supplies only the one thing a person
supplies in the window, which is ticking the box. It refuses, with a sentence, when the capture has
more items than one review may open, when the review is not approved, or when an item was already
requested and its previous outcome is unclear. Those are the cases where a person should look.

Its result has no window to be read from, so `status` reports it:

    Last restore:    RequestsRecorded, 3 item(s), 2027-01-02 14:05

`none recorded` is the answer before the first one.

**`pause` and `resume` are refused when automatic protection is off.** The old product paused a
watcher that was always running, so there was always something to pause. The port can have
automatic protection switched off entirely, and then the command would change nothing. It says so
and exits 1 instead of accepting it.

**`snapshot` and `workspace-save` do not consult the background setting.** Both take a capture
whether or not automatic protection is on, because a command someone typed is not a background
capture. The first version of the port routed `snapshot` through the protection path, which
declined whenever protection was off - which is the default - so the command was answered accepted
and did nothing. The proof step caught it: the capture count did not move.
