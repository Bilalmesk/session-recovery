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
UTF-8 line, and the reply `{"accepted":true}` read as one line. Other people's shortcuts and
scripts already speak that; a new app that answers on a different pipe, or the same pipe with a
renamed field, breaks them silently.

The proof is the old client driving the new app: `Control-SessionRecovery.ps1` itself, unchanged,
run against the C# tray app, giving the same answers and the same exit codes. A C# client proved
against a C# server written to match it proves the two halves agree with each other, not with what
shipped.

## "Accepted" means dispatched, not done

The pipe answers `{"accepted":true}` as soon as a command is queued for the app's UI thread - the
old server did the same, and a script's timing is built around it. It does not mean the command
ran. A command that the app cannot carry out right now (the capture page is not open, protection is
off) writes the reason into the Studio's own status line, in words a person can act on, because the
wire has nowhere to put a refusal and silence would be a lie a script believes.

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

## One place this deliberately differs from the old script

`storage-cleanup` in `Control-SessionRecovery.ps1` acts on a bare call: run it and it removes what
it thinks is junk. The port does not copy that. A bare `storage-cleanup` reports what it would
quarantine and how much it would free, and touches nothing; acting takes `-Apply`:

    SessionRecovery.Control -Command storage-cleanup          report only
    SessionRecovery.Control -Command storage-cleanup -Apply   do it

The person running a cleanup command on a recovery tool is by definition already having a bad day,
and a script that calls it without knowing what it does should not be the thing that removes their
data. This is a deliberate difference from the old product, not an oversight, and a script ported
across gets the safer behaviour without changing a line.
