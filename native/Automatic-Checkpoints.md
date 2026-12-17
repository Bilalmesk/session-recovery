# Automatic checkpoints: coordination foundation

This implementation is deliberately dormant. It neither collects a session nor
starts a task, tray service, timer loop or registry entry when the app opens.
It accepts only signals and injected adapters; tests use an in-process fixture
clock and a store recorder. It is not yet the automatic capture feature.

## Stable behavior retained and narrowed

[Session Recovery v4.0.1](https://github.com/Bilalmesk/session-recovery/tree/v4.0.1)
(commit `b4fb7e4be4018389e5ed0174831fc64894f48d0e`) used an interval and
separate batched strong/weak triggers. The C# coordinator retains the default
3-minute period, a 2-second quiet period / 10-second max debounce / 30-second
attempt cooldown for structural signals, and 15 / 60 / 120 seconds for weak
title-only signals. Observe only the kind of change, never the title or window
data. Structural work subsumes pending title noise. When title and periodic
deadlines coincide, there is one normal capture instead of two. These windows
govern attempts, not a guarantee of saving.

The native settings adapter must obtain explicit opt-in (default disabled), a
separate workspace-event preference (default disabled), and a reviewed snapshot
scope. Do not map legacy `eventSnapshots: true` onto native consent. Set the
host policy and local pause marker explicitly. Allowed intervals range from
1 minute to 24 hours. Do not turn on collection while any preference is invalid
or the store/protection is unavailable. The foundation doesn't implement logoff,
lock-time or power checkpoint creation: on suspend/lock/session ending/off
discard pending work, request in-flight cancellation and hold ownership until
the writer actually finishes. On resume/expiry start a fresh period. If the
host misses an interval, the next wake handles at most one eligible attempt.

## Host contract before enabling

1. Bind `LocalCaptureStore.CreateCheckpointWriteLease()` for the verified
   fixed local current-user preview store, and use that same outer gate in
   every native automatic or competing manual capture lane before enabling
   either lane together. Creating the adapter is inert. On an acquisition it
   attempts one exclusive open of the empty `.checkpoint-writer.lock`; the
   distinct inner `.capture.lock` still owns admission and publication.
   A Windows sharing violation or a Linux would-block returns Busy. Other
   failures and unsupported platforms block capture, not permission to write.
   Linux explicitly verifies a nonblocking `flock` instead of relying on
   optional runtime file locking. The marker is never truncated, filled with
   a PID, or removed on release; closing the acquired OS handle ends ownership,
   including process exit. Don't use this for remote storage or remove/replace
   the marker while writers are running. A token already canceled on entry leaves no files. Cancellation during
   acquisition may leave the empty directory or lock marker, but releases any
   handle and does not start collection. Once a writer starts, cancellation does not release
   ownership until the writer returns. No host or manual screen is wired to
   the outer lease yet.
2. Supply a writer bound to the approved scope and the existing protected
   store. It must respect the token before discovery and before publication,
   return `Saved` only for a verified published record, and report `Unchanged`
   only when it knows no new record was written. It must not throw
   cancellation after a record has landed. Report an ambiguous outcome as
   `Unknown` and reconcile protected records before calling
   `ConfirmStoreReconciled`. A production host must persist/read publication
   evidence across app restarts or power loss; this coordinator's status is
   in-memory only and must not stand in for that evidence.
   Use the store's automatic admission path, not its manual save path. Under
   its own writer lock the store holds the last 16 of 256 capture slots for
   manual saves. Damaged or foreign capture-shaped entries count toward
   capacity; neither path prunes or overwrites anything. Map a confirmed
   capacity refusal to `CapacityReached`: a known no-write result, not
   `Unchanged`, lease contention, or an unknown outcome. Preserve the last
   confirmed save and do not fast-retry capacity. None of this enables a host.
3. Subscribe to preview lifecycle and Windows session events only with
   approved wiring. Default to unavailable until the current interactive
   session is verified. Use one async host loop:
   `while (await coordinator.WaitUntilDueAsync(stop)) await coordinator.WakeAsync(stop);`
   Commands may change policy/pause and observe grounded events. No busy
   polling or catch-up queue. Reconciliation or pause can suspend the wait;
   call Stop and let any in-flight operation finish. Use
   [TimeProvider](https://learn.microsoft.com/dotnet/api/system.timeprovider?view=net-10.0)
   monotonic elapsed time and its one-shot timers, separately from UTC for
   display and pause parsing.
4. Lease contention or an explicitly safe, not-published failure gets at
   most two bounded retries (base 30/60 seconds, never bypassing the relevant
   cooldown). Unclear writer result or ownership-release failure blocks future
   attempts until reconciliation. Keep “last attempt,” “last confirmed saved,”
   and “currently in flight” distinct. No fake completion, raw exceptions, or
   secrets in the status. Surface only clear user actions and problems.

The Linux contract drives this exact coordinator API with portable fake
clock/timer, synthetic results and a test-only shared lease. It covers quiet and
maximum delays, clock jumps, long pauses, no catch-up, cancellation while
busy, late successful publication, shared lease contention, bounded retry,
unknown outcomes and explicit reconciliation. It does not verify a real
Windows user-level lease behavior in the Linux run, suspend/resume events,
tray ownership, real DPAPI capture under contention, or background behavior. Do not enable automatic
capture or promise those things on this test alone.
