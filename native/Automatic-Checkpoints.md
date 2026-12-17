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

1. The preview's explicit manual Save and the dormant reviewed-scope
   coordinator share the outer lease supplied by the same
   `LocalCaptureStore`. The empty `.checkpoint-writer.lock` coordinates both
   paths; the separate `.capture.lock` still protects store admission and
   publication. A Windows sharing violation or a Linux would-block is
   contention; unsupported platforms and other failures block capture.
   Linux explicitly verifies a nonblocking `flock`. The marker is neither
   truncated nor removed; closing the owned handle ends ownership, including
   process exit. Don't use this for remote storage or replace the marker while
   writers are running. An already-cancelled call leaves no files; cancellation
   during acquisition may leave only an empty marker or directory, and does
   not start the writer. Once writing starts, keep ownership until it returns.
2. The internal `CreateCheckpointCoordinatorForReviewedTargets` composition
   primitive starts disabled. It freezes a selection from its own reviewed
   draft, acquires the lease only through the coordinator, and revalidates
   every selected target before writing. A stale target blocks the whole
   selection. It does not discover new targets or inspect the desktop during
   automatic work. The same fixed reviewed paths are saved again on a
   successful tick, using another slot. Manual Save validates the draft and
   indices before I/O and returns a busy storage error without revalidation or
   sealing if the same gate is held. Before enabling a real host, define an
   unchanged/deduplication policy, explicit consent and the lifetime of the
   reviewed scope, and durable publication/reconciliation evidence across
   restart or power loss. Coordinator status is in memory only.
   The store keeps the last 16 of 256 slots for manual saves. Damaged and
   foreign capture-shaped entries count toward capacity; neither path prunes
   or overwrites anything. An automatic save acknowledges `Saved` only after
   reopening the exact ID and digest. A post-publication readback failure is
   `Unknown`, never safe to retry; a confirmed reserve refusal is
   `CapacityReached` and is not fast retried. No host has been enabled.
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

## Validate a candidate consent window

The internal matcher checks one candidate against the independently obtained
store ID, reviewed plan ID, and canonical lowercase SHA-256 digest of the
exact reviewed scope and behavior. It accepts UTC issue and expiry times only:
the issue time is inclusive and expiry is exclusive. The caller sets a positive
lifetime limit of up to 24 hours, measured from issue. This is an upper bound
for the validator, not a default consent duration.

A match confirms only that the supplied binding and times agree. The matcher
does not issue consent, define the canonical plan, identify or register a
store, persist or authenticate a grant, check revocation, or detect a backwards
clock. A future host must obtain consent independently, authenticate its
provenance, reject revocation or unreliable time, and evaluate current consent
again before work. Never use the candidate itself as the source of the expected
binding. No scheduler, UI, restore, or checkpoint writer calls the matcher.

## Exact evidence for future reconciliation

New automatic captures carry a distinct scope inside the same atomic,
current-user protected capture. Manual and older untagged captures keep
their v1 scope and remain readable; older previews may show newly tagged
automatic records as unavailable. Nothing migrates, overwrites, or deletes
a capture. Legacy or manual records cannot stand in for automatic evidence.

The internal proof reader accepts a caller-held exact capture ID and SHA-256,
a reviewed target selection, the current time and an explicit maximum age
(no longer than 24 hours). It opens only that capture in this store. It
checks the protected record, ID, digest, automatic scope, and protected
capture time, then compares the exact kind/path set, not its row order.
Missing, damaged, manually tagged, future, or expired evidence cannot prove
an unchanged selection. File names and filesystem timestamp ordering play
no part in that decision.

The reader is not called by the coordinator, doesn't suppress any write,
and proves only equality of a stored selection, not a live workspace
observation. A matching same-user protected file and a matching externally
nominated ID/digest are not evidence of a local grant or of the most recent
or unique publication. No consent, restore, or decision to skip can be
inferred from this result on its own. Before using it, a future host still
needs authority for the current scope, a live freshness policy that cannot
skip forever, and authenticated durable ownership of the current receipt,
including pending write reconciliation. There's no exactly-once claim
across a restart or power loss.

The Linux contract drives this exact coordinator API with portable fake
clock/timer, synthetic results and a test-only shared lease. It covers quiet and
maximum delays, clock jumps, long pauses, no catch-up, cancellation while
busy, late successful publication, shared lease contention, bounded retry,
unknown outcomes and explicit reconciliation. It does not verify a real
Windows user-level lease behavior in the Linux run, suspend/resume events,
tray ownership, real DPAPI capture under contention, or background behavior. Do not enable automatic
capture or promise those things on this test alone.
