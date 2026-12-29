using System.Runtime.InteropServices;
using SessionRecovery.Core;

internal static class AutomaticCheckpointContracts
{
    private static readonly AutomaticCheckpointPolicy Periodic = new() { Enabled = true };
    private static readonly AutomaticCheckpointPolicy Events = Periodic with { WorkspaceEvents = true };

    private static void CheckConsentWindow(Action<bool, string> check)
    {
        var issued = new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);
        var life = TimeSpan.FromHours(1);
        var plan = new AutomaticCheckpointConsentBinding(
            Guid.Parse("1a255426-2cc5-4703-9b26-a72cead38f55"),
            Guid.Parse("b2f12106-c811-4b17-96a9-7d1e675e926c"), new string('a', 64));
        var grant = new AutomaticCheckpointConsentWindow(plan, issued, issued + life);

        check(grant.Matches(plan, issued, life) &&
            grant.Matches(plan, issued + life - TimeSpan.FromTicks(1), life),
            "consent window includes issue time and the final tick before expiry");
        check(!grant.Matches(plan, issued.AddTicks(-1), life) &&
            !grant.Matches(plan, issued + life, life) &&
            !grant.Matches(plan, issued.AddDays(1), life),
            "consent window excludes future grants, exact expiry, and stale grants");

        var differentId = Guid.Parse("a1be4cfe-4ad6-4398-9fc4-9ed307533a8a");
        check(!grant.Matches(plan with { StoreId = differentId }, issued, life),
            "consent from a different store cannot match");
        check(!grant.Matches(plan with { PlanId = differentId }, issued, life),
            "a different review plan cannot inherit consent");
        check(!grant.Matches(plan with { PlanSha256 = new string('b', 64) }, issued, life),
            "changed reviewed scope or behavior cannot inherit consent even with the same identifiers");

        foreach (var invalid in new[]
        {
            default,
            plan with { StoreId = Guid.Empty },
            plan with { PlanId = Guid.Empty },
            plan with { PlanSha256 = null },
            plan with { PlanSha256 = new string('a', 63) },
            plan with { PlanSha256 = new string('A', 64) },
            plan with { PlanSha256 = new string('g', 64) },
        })
            check(!(grant with { Binding = invalid }).Matches(invalid, issued, life) &&
                !grant.Matches(invalid, issued, life),
                "even equal malformed identities cannot qualify");

        var shifted = TimeSpan.FromHours(2);
        check(!grant.Matches(plan, issued.ToOffset(shifted), life) &&
            !(grant with { IssuedAtUtc = issued.ToOffset(shifted) }).Matches(plan, issued, life) &&
            !(grant with { ExpiresAtUtc = grant.ExpiresAtUtc.ToOffset(shifted) }).Matches(plan, issued, life),
            "UTC is explicit; equivalent non-UTC offsets are not accepted");
        check(!grant.Matches(plan, default, life) &&
            !(grant with { IssuedAtUtc = default }).Matches(plan, issued, life) &&
            !(grant with { ExpiresAtUtc = default }).Matches(plan, issued, life) &&
            !default(AutomaticCheckpointConsentWindow).Matches(plan, issued, life),
            "default window and timestamps are never usable");
        check(!(grant with { ExpiresAtUtc = issued }).Matches(plan, issued, life) &&
            !(grant with { ExpiresAtUtc = issued.AddTicks(-1) }).Matches(plan, issued, life),
            "a consent interval must have positive duration");

        var hardLimit = TimeSpan.FromHours(24);
        check(!grant.Matches(plan, issued, TimeSpan.Zero) &&
            !grant.Matches(plan, issued, -life) &&
            !grant.Matches(plan, issued, hardLimit.Add(TimeSpan.FromTicks(1))),
            "a caller cannot omit or widen the consent lifetime limit above 24 hours");
        check(!grant.Matches(plan, issued, life.Subtract(TimeSpan.FromTicks(1))) &&
            !(grant with { ExpiresAtUtc = issued + life + TimeSpan.FromTicks(1) }).Matches(plan, issued, life) &&
            (grant with { ExpiresAtUtc = issued + hardLimit }).Matches(plan, issued, hardLimit),
            "ceiling is measured from issue, with the exact positive upper bound accepted");

        var nearMax = DateTimeOffset.MaxValue.AddTicks(-1);
        check(new AutomaticCheckpointConsentWindow(plan, nearMax, DateTimeOffset.MaxValue)
            .Matches(plan, nearMax, life) &&
            !new AutomaticCheckpointConsentWindow(plan, DateTimeOffset.MinValue.AddTicks(1), DateTimeOffset.MaxValue)
                .Matches(plan, issued, life),
            "extreme UTC endpoints do not overflow or silently broaden consent");
    }

    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        CheckConsentWindow(check);
        await RealStoreLeaseAsync(scratch, check);
        await SharedCaptureWritersAsync(scratch, check);
        var clock = new FixtureClock();
        var lease = new Lease();
        var store = new Recorder();
        var c = new AutomaticCheckpointCoordinator(clock, lease, store);
        c.SetSession(CheckpointSession.Ready);
        c.Observe(CheckpointSignal.Workspace);
        clock.Advance(900);
        check((await c.WakeAsync()).Mode == CheckpointMode.Disabled && lease.Attempts == 0,
            "checkpoint default disabled, including elapsed time and event signals");
        try
        {
            c.SetPolicy(Periodic with { Period = TimeSpan.FromSeconds(59) });
            check(false, "invalid period rejected");
        }
        catch (ArgumentOutOfRangeException) { check(true, "invalid period rejected"); }
        c.SetPolicy(Periodic);
        c.Observe(CheckpointSignal.Workspace);
        clock.Advance(179);
        check((await c.WakeAsync()).CheckAgainIn == TimeSpan.FromSeconds(1) && store.Count == 0,
            "explicit opt-in begins a new three-minute window and events remain off");
        var waiter = c.WaitUntilDueAsync();
        check(!waiter.IsCompleted && clock.PendingTimers == 1, "one-shot wait uses the injected timer");
        clock.SetWallClock(clock.GetUtcNow().AddDays(4));
        clock.Advance(1);
        check(await waiter && store.Count == 0, "timer does not run collection; UTC jumps do not change spacing");
        var first = await c.WakeAsync();
        check(first.LastReason == CheckpointReason.Periodic && first.LastResult == CheckpointResult.Saved &&
            first.LastSavedAt == clock.GetUtcNow(), "host wake publishes one reported saved checkpoint");
        clock.Advance(900);
        await c.WakeAsync();
        await c.WakeAsync();
        check(store.Count == 2 && c.GetStatus().CheckAgainIn == TimeSpan.FromMinutes(3),
            "huge elapsed time emits at most one checkpoint, with no catch-up burst");

        c.SetPolicy(Events);
        c.Observe(CheckpointSignal.TitleOnly);
        clock.Advance(1);
        c.Observe(CheckpointSignal.Workspace);
        clock.Advance(1);
        c.Observe(CheckpointSignal.TitleOnly);
        check((await c.WakeAsync()).LastReason == CheckpointReason.Periodic,
            "workspace signal still observes cooldown from previous attempt");
        clock.Advance(28);
        await c.WakeAsync();
        check(store.Count == 3 && c.GetStatus().LastReason == CheckpointReason.Workspace,
            "strong signal supersedes weaker one and becomes due at cooldown");
        clock.Advance(31);
        c.Observe(CheckpointSignal.Workspace);
        for (int i = 0; i < 9; i++)
        {
            clock.Advance(1);
            c.Observe(CheckpointSignal.Workspace);
            await c.WakeAsync();
        }
        check(store.Count == 3, "continuous structural signals don't bypass max-delay boundary");
        clock.Advance(1);
        await c.WakeAsync();
        check(store.Count == 4, "continuous structural signals fire exactly once at ten seconds");

        clock.Advance(120);
        c.Observe(CheckpointSignal.TitleOnly);
        for (int i = 0; i < 11; i++)
        {
            clock.Advance(5);
            c.Observe(CheckpointSignal.TitleOnly);
            await c.WakeAsync();
        }
        check(store.Count == 4, "title changes do not use structural debounce or fire before their bound");
        clock.Advance(5);
        await c.WakeAsync();
        check(store.Count == 5 && c.GetStatus().LastReason is CheckpointReason.Periodic,
            "title burst reaching the same instant as periodic is coalesced");

        clock.Advance(120);
        c.Observe(CheckpointSignal.TitleOnly);
        clock.Advance(14);
        await c.WakeAsync();
        check(store.Count == 5, "quiet title delay remains fifteen seconds");
        clock.Advance(1);
        await c.WakeAsync();
        check(store.Count == 6 && c.GetStatus().LastReason == CheckpointReason.TitleOnly, "quiet title event is captured once");

        c.SetPause(new(PauseState.Active, ResumeAt: clock.GetUtcNow().AddSeconds(60)));
        using var pauseToken = new CancellationTokenSource();
        var pauseWaiter = c.WaitUntilDueAsync(pauseToken.Token);
        clock.Advance(45);
        clock.SetWallClock(clock.GetUtcNow().AddDays(100));
        check((await c.WakeAsync()).Mode == CheckpointMode.Paused && !pauseWaiter.IsCompleted,
            "timed pause uses a bounded monotonic deadline, not wall clock jumps");
        pauseToken.Cancel();
        try { await pauseWaiter; check(false, "cancel timed pause waiter"); }
        catch (OperationCanceledException) { check(true, "host can cancel a timed pause waiter"); }
        clock.Advance(15);
        c.Observe(CheckpointSignal.TitleOnly);
        check((await c.WakeAsync()).Mode == CheckpointMode.Waiting && store.Count == 6,
            "timed pause expiry doesn't produce a delayed checkpoint");
        c.SetSession(CheckpointSession.Suspended);
        clock.Advance(600);
        c.Observe(CheckpointSignal.Workspace);
        c.SetSession(CheckpointSession.Ready);
        check((await c.WakeAsync()).CheckAgainIn == TimeSpan.FromMinutes(3) && store.Count == 6,
            "resume restarts the period and forgets the suspended interval/events");
        c.SetPause(new(PauseState.Invalid));
        clock.Advance(600);
        check((await c.WakeAsync()).Mode == CheckpointMode.Paused && store.Count == 6,
            "invalid pause fails closed before invoking a writer");
        c.SetPause(default);
        c.SetSession(CheckpointSession.Locked);
        clock.Advance(600);
        check((await c.WakeAsync()).Mode == CheckpointMode.SessionUnavailable && store.Count == 6,
            "locked session cannot be captured by any automatic signal");

        c.SetSession(CheckpointSession.Ready);
        c.SetPolicy(Periodic);
        TaskCompletionSource<CheckpointResult> driver = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Next = (_, _) => new ValueTask<CheckpointResult>(driver.Task);
        clock.Advance(180);
        var work = c.WakeAsync();
        var otherStore = new Recorder();
        var other = new AutomaticCheckpointCoordinator(clock, lease, otherStore);
        other.SetSession(CheckpointSession.Ready);
        other.SetPolicy(Periodic);
        clock.Advance(180);
        check((await c.WakeAsync()).Mode == CheckpointMode.Capturing && lease.Held && store.Count == 7,
            "reentrant wake never enters the same writer twice");
        var busy = await other.WakeAsync();
        check(busy.LastResult == CheckpointResult.LeaseBusy && otherStore.Count == 0 && lease.Held,
            "shared per-user lease denies another coordinator while writer is in flight");
        c.SetPause(new(PauseState.Active));
        check(store.LastToken.IsCancellationRequested && c.GetStatus().Mode == CheckpointMode.Paused &&
            c.GetStatus().WorkInFlight && lease.Held, "pause requests cancellation without releasing a live lease");
        driver.SetResult(CheckpointResult.Saved);
        var late = await work;
        check(!lease.Held && !late.WorkInFlight && late.Mode == CheckpointMode.Paused &&
            late.LastResult == CheckpointResult.Saved && late.LastSavedAt == clock.GetUtcNow(),
            "late completed publication is recorded truthfully after cancellation");

        clock.Advance(30);
        var recovered = await other.WakeAsync();
        check(recovered.LastReason == CheckpointReason.Retry && recovered.LastResult == CheckpointResult.Saved &&
            otherStore.Count == 1, "contended lease can retry once it is free");
        store.Next = (_, _) => ValueTask.FromResult(CheckpointResult.NotSavedRetryable);
        c.SetPause(default);
        clock.Advance(180);
        var failure = await c.WakeAsync();
        check(failure.LastResult == CheckpointResult.NotSavedRetryable && failure.CheckAgainIn == TimeSpan.FromSeconds(30),
            "definite not-saved failure schedules bounded retry");
        clock.Advance(30);
        await c.WakeAsync();
        check(c.GetStatus().CheckAgainIn == TimeSpan.FromSeconds(60), "successive retry backs off");
        clock.Advance(60);
        await c.WakeAsync();
        check(c.GetStatus().CheckAgainIn == TimeSpan.FromMinutes(3),
            "after two retries the normal period, not a third retry, is scheduled");

        store.Next = (_, _) => throw new IOException("synthetic provider detail");
        clock.Advance(180);
        var uncertain = await c.WakeAsync();
        check(uncertain.Mode == CheckpointMode.Reconcile && uncertain.LastResult == CheckpointResult.Unknown &&
            uncertain.CheckAgainIn is null && !uncertain.ToString().Contains("synthetic provider detail"),
            "unverified writer failure blocks automatic retry without leaking a provider error");
        int previous = store.Count;
        c.SetPolicy(new());
        c.SetPolicy(Events);
        clock.Advance(600);
        await c.WakeAsync();
        check(store.Count == previous && c.GetStatus().Mode == CheckpointMode.Reconcile,
            "toggling the feature does not clear an unknown outcome");
        c.ConfirmStoreReconciled();
        check(c.GetStatus().Mode == CheckpointMode.Waiting && c.GetStatus().CheckAgainIn == TimeSpan.FromMinutes(3),
            "explicit reconciliation restarts without immediate replay");

        store.Next = (_, token) => new ValueTask<CheckpointResult>(AwaitCancellation(token));
        clock.Advance(180);
        var ending = c.WakeAsync();
        c.Stop();
        var final = await ending;
        check(final.Mode == CheckpointMode.Stopped && final.LastResult == CheckpointResult.Cancelled &&
            !final.WorkInFlight && !lease.Held && !await c.WaitUntilDueAsync(),
            "stop requests cooperative cancel, settles the lease and ends host waits");

        var deeperClock = new FixtureClock();
        var deeperLease = new Lease();
        var deeperStore = new Recorder();
        var deeper = new AutomaticCheckpointCoordinator(deeperClock, deeperLease, deeperStore);
        deeper.SetSession(CheckpointSession.Ready);
        deeper.SetPolicy(Events with { Period = TimeSpan.FromMinutes(10) });
        deeper.Observe(CheckpointSignal.TitleOnly);
        for (int i = 0; i < 11; i++)
        {
            deeperClock.Advance(5);
            deeper.Observe(CheckpointSignal.TitleOnly);
            await deeper.WakeAsync();
        }
        check(deeperStore.Count == 0, "title storm does not save before the sixty-second maximum");
        deeperClock.Advance(5);
        check((await deeper.WakeAsync()).LastReason == CheckpointReason.TitleOnly && deeperStore.Count == 1,
            "sixty seconds of title churn claims one weak-event checkpoint");
        deeper.Observe(CheckpointSignal.TitleOnly);
        deeperClock.Advance(119);
        await deeper.WakeAsync();
        check(deeperStore.Count == 1, "weak events still observe the two-minute attempt cooldown");
        deeperStore.Next = (_, _) => ValueTask.FromResult(CheckpointResult.NotSavedRetryable);
        deeperClock.Advance(1);
        check((await deeper.WakeAsync()).CheckAgainIn == TimeSpan.FromMinutes(2),
            "retry does not bypass title-only cooldown");

        // Pacing is per window: a second document becoming dirty must not wait behind the
        // first window's two-minute cooldown, which is what one timestamp for the whole
        // desktop used to make it do.
        var pairClock = new FixtureClock();
        var pairLease = new Lease();
        var pairStore = new Recorder();
        var pair = new AutomaticCheckpointCoordinator(pairClock, pairLease, pairStore);
        pair.SetSession(CheckpointSession.Ready);
        pair.SetPolicy(Events with { Period = TimeSpan.FromMinutes(10) });
        pair.Observe(CheckpointSignal.TitleOnly, "w1");
        pairClock.Advance(15);
        check((await pair.WakeAsync()).LastReason == CheckpointReason.TitleOnly && pairStore.Count == 1,
            "a document becoming dirty checkpoints after the quiet period");
        pairClock.Advance(30);
        pair.Observe(CheckpointSignal.TitleOnly, "w2");
        pairClock.Advance(15);
        check((await pair.WakeAsync()).LastReason == CheckpointReason.TitleOnly && pairStore.Count == 2,
            "a second document becoming dirty checkpoints instead of waiting behind the first window's cooldown");
        pairClock.Advance(30);
        pair.Observe(CheckpointSignal.TitleOnly, "w1");
        pairClock.Advance(15);
        await pair.WakeAsync();
        check(pairStore.Count == 2,
            "the first window still waits out its own cooldown before checkpointing again");

        deeper.SetSession(CheckpointSession.Ending);
        using var stoppedToken = new CancellationTokenSource();
        var stopped = deeper.WaitUntilDueAsync(stoppedToken.Token);
        deeper.Stop();
        check(!await stopped.WaitAsync(TimeSpan.FromSeconds(3)), "stop interrupts an indefinite host wait");

        var waiting = new AutomaticCheckpointCoordinator(clock, lease, new Recorder());
        waiting.SetSession(CheckpointSession.Ready);
        waiting.SetPolicy(Events);
        using var deadline = new CancellationTokenSource();
        var notified = waiting.WaitUntilDueAsync(deadline.Token);
        waiting.Observe(CheckpointSignal.Workspace);
        clock.Advance(2);
        try { check(await notified.WaitAsync(TimeSpan.FromSeconds(3)), "new event changes an existing host timer"); }
        finally { deadline.Cancel(); waiting.Stop(); }

        var capacityClock = new FixtureClock();
        var capacityWriter = new Recorder();
        var capacityLease = new Lease();
        var full = new AutomaticCheckpointCoordinator(capacityClock, capacityLease, capacityWriter);
        full.SetSession(CheckpointSession.Ready);
        full.SetPolicy(Periodic);
        capacityClock.Advance(180);
        var previousSave = await full.WakeAsync();
        capacityWriter.Next = (_, _) => ValueTask.FromResult(CheckpointResult.CapacityReached);
        capacityClock.Advance(180);
        var atCapacity = await full.WakeAsync();
        check(atCapacity.LastResult == CheckpointResult.CapacityReached &&
            atCapacity.Mode == CheckpointMode.Waiting && !atCapacity.WorkInFlight && !capacityLease.Held,
            "capacity is reported distinctly and does not invent a reconciliation hold");
        check(previousSave.LastSavedAt.HasValue && atCapacity.LastSavedAt == previousSave.LastSavedAt &&
            atCapacity.LastAttemptAt > atCapacity.LastSavedAt,
            "capacity preserves the previous confirmed save time");
        capacityClock.Advance(30);
        check(atCapacity.CheckAgainIn == TimeSpan.FromMinutes(3) &&
            (await full.WakeAsync()).LastResult == CheckpointResult.CapacityReached && capacityWriter.Count == 2,
            "capacity has no fast retry and does not become Saved or Unchanged");
        full.Stop();
    }

    private static async Task RealStoreLeaseAsync(string scratch, Action<bool, string> check)
    {
        FileCheckpointWriteLease.RequireSupportedPlatform(OSPlatform.Windows);
        FileCheckpointWriteLease.RequireSupportedPlatform(OSPlatform.Linux);
        try
        {
            FileCheckpointWriteLease.RequireSupportedPlatform(OSPlatform.FreeBSD);
            check(false, "unknown lease platform fails closed");
        }
        catch (PlatformNotSupportedException) { check(true, "unknown lease platform fails closed"); }
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;

        string home = Path.Combine(scratch, "checkpoint-writer");
        var store = new LocalCaptureStore(home, XorFixtureFrame, XorFixtureFrame);
        var lease = store.CreateCheckpointWriteLease();
        var peer = new LocalCaptureStore(Path.Combine(scratch, ".", "checkpoint-writer"),
            XorFixtureFrame, XorFixtureFrame).CreateCheckpointWriteLease();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { lease.TryAcquire(cancellation.Token); check(false, "lease rejects pre-cancelled callers"); }
        catch (OperationCanceledException ex) { check(ex.CancellationToken == cancellation.Token, "lease preserves cancellation"); }
        check(!Directory.Exists(home), "lease factory and refused pre-cancel do not create a directory");

        var clock = new FixtureClock();
        var writer = new Recorder();
        var coordinator = new AutomaticCheckpointCoordinator(clock, peer, writer);
        coordinator.SetSession(CheckpointSession.Ready);
        coordinator.SetPolicy(Periodic);
        clock.Advance(180);
        string sentinel = Path.Combine(home, ".checkpoint-writer.lock");
        using (var hold = lease.TryAcquire())
        {
            check(hold is not null && !File.Exists(Path.Combine(home, ".capture.lock")),
                "outer ownership does not take or create the capture writer lock");
            using var other = peer.TryAcquire();
            check(other is null && lease.TryAcquire() is null, "same store path and same instance cannot borrow twice");
            var separate = new LocalCaptureStore(Path.Combine(scratch, "another-checkpoint-writer"),
                XorFixtureFrame, XorFixtureFrame).CreateCheckpointWriteLease();
            using var separateHold = separate.TryAcquire();
            check(separateHold is not null, "different preview store is not blocked by this lease");
            var busy = await coordinator.WakeAsync();
            check(busy.LastResult == CheckpointResult.LeaseBusy && writer.Count == 0 && busy.LastSavedAt is null,
                "real busy lease is retryable contention, not publication or failure");
        }
        check(File.Exists(sentinel) && new FileInfo(sentinel).Length == 0,
            "release does not delete, populate or replace the persistent gate");

        writer.Next = (_, token) =>
        {
            var recorded = store.SaveAutomatic([new(LocalCaptureTargetKind.Folder, @"C:\Fictional\Checkpoint")],
                clock.GetUtcNow(), token);
            return ValueTask.FromResult(recorded is LocalCaptureStore.AutomaticSaveResult.Published saved &&
                store.Read(saved.Snapshot.Id, saved.Snapshot.SourceSha256) is not null
                ? CheckpointResult.Saved : CheckpointResult.Unknown);
        };
        clock.Advance(30);
        var beforeFailure = await coordinator.WakeAsync();
        check(beforeFailure.LastReason == CheckpointReason.Retry && beforeFailure.LastResult == CheckpointResult.Saved &&
            writer.Count == 1 && store.List().Count == 1 && File.Exists(Path.Combine(home, ".capture.lock")),
            "held outer ownership allows a verified protected-store fixture publish under the separate inner gate");

        using var afterAcquire = new CancellationTokenSource();
        var cancelledWriter = new Recorder();
        var cancelled = new AutomaticCheckpointCoordinator(clock, new CancelOnAcquire(peer, afterAcquire), cancelledWriter);
        cancelled.SetSession(CheckpointSession.Ready);
        cancelled.SetPolicy(Periodic);
        clock.Advance(180);
        var stopped = await cancelled.WakeAsync(afterAcquire.Token);
        check(stopped.LastResult == CheckpointResult.Cancelled && !stopped.WorkInFlight && cancelledWriter.Count == 0,
            "cancellation as the real lease is obtained never reaches the writer");
        using (var again = lease.TryAcquire())
            check(again is not null, "post-acquisition cancellation releases the actual store lease");

        File.WriteAllText(sentinel, "unknown non-empty file");
        var blocked = await coordinator.WakeAsync();
        check(blocked.LastResult == CheckpointResult.Blocked && blocked.LastSavedAt == beforeFailure.LastSavedAt &&
            !blocked.WorkInFlight && blocked.CheckAgainIn == TimeSpan.FromMinutes(3) &&
            writer.Count == 1 && File.ReadAllText(sentinel) == "unknown non-empty file",
            "invalid marker fails closed, preserves existing bytes and does not masquerade as Busy");

        if (OperatingSystem.IsLinux())
        {
            var linked = Path.Combine(scratch, "linked-checkpoint-writer");
            Directory.CreateDirectory(linked);
            File.CreateSymbolicLink(Path.Combine(linked, ".checkpoint-writer.lock"), sentinel);
            var linkedLease = new LocalCaptureStore(linked, XorFixtureFrame, XorFixtureFrame).CreateCheckpointWriteLease();
            try { linkedLease.TryAcquire(); check(false, "reject a linked marker"); }
            catch (IOException) { check(File.ReadAllText(sentinel) == "unknown non-empty file", "linked marker leaves its target untouched"); }
        }
    }

    private static async Task SharedCaptureWritersAsync(string scratch, Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var a = new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"C:\Verified\One");
        var b = new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Verified\Two.exe");
        string home = Path.Combine(scratch, "shared-capture-writers");
        int manualVerifies = 0, automaticVerifies = 0, automaticScans = 0;
        int manualSeals = 0, automaticSeals = 0;
        using var manualEntered = new ManualResetEventSlim();
        using var releaseManual = new ManualResetEventSlim();
        using var autoEntered = new ManualResetEventSlim();
        using var releaseAuto = new ManualResetEventSlim();
        var manualStore = new LocalCaptureStore(home, clear => { manualSeals++; return XorFixtureFrame(clear); }, XorFixtureFrame);
        var automaticStore = new LocalCaptureStore(Path.Combine(scratch, ".", "shared-capture-writers"),
            clear => { automaticSeals++; return XorFixtureFrame(clear); }, XorFixtureFrame);
        var manual = new LocalCaptureService(manualStore, _ => ([a, b], false), _ =>
        {
            manualVerifies++;
            manualEntered.Set();
            if (!releaseManual.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Manual fixture did not resume");
            return true;
        });
        var automatic = new LocalCaptureService(automaticStore, _ => { automaticScans++; return ([a, b], false); }, _ =>
        {
            automaticVerifies++;
            autoEntered.Set();
            if (!releaseAuto.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Automatic fixture did not resume");
            return true;
        });
        var manualDraft = await manual.DiscoverAsync();
        var autoDraft = await automatic.DiscoverAsync();
        var clock = new FixtureClock();
        try
        {
            automatic.CreateCheckpointCoordinatorForReviewedTargets(manualDraft, [0], clock);
            check(false, "automatic scope rejects another service's draft");
        }
        catch (ArgumentException) { check(!Directory.Exists(home), "automatic scope rejects another service's draft without writing"); }
        foreach (int[] invalid in new[] { Array.Empty<int>(), [0, 0], [5] })
        {
            try
            {
                automatic.CreateCheckpointCoordinatorForReviewedTargets(autoDraft, invalid, clock);
                check(false, "automatic scope rejects invalid selections");
            }
            catch (ArgumentException) { check(!Directory.Exists(home), "automatic scope rejects invalid selections without writing"); }
        }
        var selection = new List<int> { 0 };
        var coordinator = automatic.CreateCheckpointCoordinatorForReviewedTargets(autoDraft, selection, clock);
        selection[0] = 1;
        clock.Advance(180);
        var untouched = await coordinator.WakeAsync();
        check(untouched.Mode == CheckpointMode.Disabled && !Directory.Exists(home) && automaticVerifies == 0,
            "composing or waking a disabled reviewed coordinator is inert");
        coordinator.SetSession(CheckpointSession.Ready);
        coordinator.SetPolicy(Periodic);
        clock.Advance(180);

        var manualSave = manual.SaveAsync(manualDraft, [1]);
        try
        {
            check(manualEntered.Wait(TimeSpan.FromSeconds(5)) && manualVerifies == 1,
                "manual fixture owns the gate through target revalidation");
            var busy = await coordinator.WakeAsync().WaitAsync(TimeSpan.FromSeconds(4));
            check(busy.LastResult == CheckpointResult.LeaseBusy && automaticVerifies == 0 && automaticSeals == 0,
                "held manual gate refuses automatic before selecting or sealing anything");
        }
        finally { releaseManual.Set(); }
        var saved = await manualSave.WaitAsync(TimeSpan.FromSeconds(5));
        check(saved.Targets.SequenceEqual([b]) && manualSeals == 1, "manual save publishes only its reviewed selection");

        clock.Advance(30);
        var autoSave = Task.Run(async () => await coordinator.WakeAsync());
        try
        {
            check(autoEntered.Wait(TimeSpan.FromSeconds(5)) && automaticVerifies == 1,
                "automatic retry owns the exact same gate through revalidation");
            try
            {
                await manual.SaveAsync(manualDraft, [0]).WaitAsync(TimeSpan.FromSeconds(4));
                check(false, "held automatic gate refuses manual save before revalidation");
            }
            catch (LocalCaptureBusyException)
            {
                check(manualVerifies == 1 && manualSeals == 1,
                    "held automatic gate refuses manual save before revalidation or sealing");
            }
        }
        finally { releaseAuto.Set(); }

        var confirmed = await autoSave.WaitAsync(TimeSpan.FromSeconds(5));
        var other = automaticStore.List().Single(row => row.Id != saved.Id);
        check(confirmed.LastResult == CheckpointResult.Saved && confirmed.LastSavedAt is not null &&
            automaticVerifies == 1 && automaticSeals == 1 && automaticScans == 1 &&
            automaticStore.Read(other.Id)?.Targets.SequenceEqual([a]) == true,
            "automatic retries once from frozen reviewed scope and never re-inspects the desktop");

        string staleHome = Path.Combine(scratch, "shared-writer-stale");
        int staleSeals = 0;
        var staleStore = new LocalCaptureStore(staleHome,
            clear => { staleSeals++; return XorFixtureFrame(clear); }, XorFixtureFrame);
        var stale = new LocalCaptureService(staleStore, _ => ([a, b], false), target => target != b);
        var staleDraft = await stale.DiscoverAsync();
        var staleClock = new FixtureClock();
        var staleCoordinator = stale.CreateCheckpointCoordinatorForReviewedTargets(staleDraft, [0, 1], staleClock);
        staleCoordinator.SetSession(CheckpointSession.Ready);
        staleCoordinator.SetPolicy(Periodic);
        staleClock.Advance(180);
        var staleStatus = await staleCoordinator.WakeAsync();
        check(staleStatus.LastResult == CheckpointResult.Blocked && staleSeals == 0 &&
            staleStatus.LastSavedAt is null && CaptureCount(staleHome) == 0,
            "automatic target revalidation refuses the entire stale scope without publishing a surviving subset");

        // Observe cancellation at readback, i.e. after the protected file has
        // already been published but before the coordinator confirms it.
        string lateHome = Path.Combine(scratch, "shared-writer-late-cancel");
        using var lateCancel = new CancellationTokenSource();
        var lateStore = new LocalCaptureStore(lateHome, XorFixtureFrame, bytes =>
        {
            lateCancel.Cancel();
            return XorFixtureFrame(bytes);
        });
        var lateService = new LocalCaptureService(lateStore, _ => ([a], false), _ => true);
        var lateDraft = await lateService.DiscoverAsync();
        var lateClock = new FixtureClock();
        var late = lateService.CreateCheckpointCoordinatorForReviewedTargets(lateDraft, [0], lateClock);
        late.SetSession(CheckpointSession.Ready);
        late.SetPolicy(Periodic);
        lateClock.Advance(180);
        var lateStatus = await late.WakeAsync(lateCancel.Token);
        check(lateCancel.IsCancellationRequested && lateStatus.LastResult == CheckpointResult.Saved &&
            lateStatus.LastSavedAt is not null && CaptureCount(lateHome) == 1,
            "a late cancellation cannot erase an exact confirmed publication");

        // The adapter must distinguish confirmed capacity from storage errors.
        string full = Path.Combine(scratch, "shared-writer-capacity");
        Directory.CreateDirectory(full);
        for (int i = 0; i < 239; i++) File.WriteAllBytes(Path.Combine(full, $"capture-{i:x32}.srse"), [0x23]);
        var fullStore = new LocalCaptureStore(full, XorFixtureFrame, XorFixtureFrame);
        var fullService = new LocalCaptureService(fullStore, _ => ([a], false), _ => true);
        var fullDraft = await fullService.DiscoverAsync();
        var fullClock = new FixtureClock();
        var almostFull = fullService.CreateCheckpointCoordinatorForReviewedTargets(fullDraft, [0], fullClock);
        almostFull.SetSession(CheckpointSession.Ready);
        almostFull.SetPolicy(Periodic);
        fullClock.Advance(180);
        var lastAutomatic = await almostFull.WakeAsync();
        check(lastAutomatic.LastResult == CheckpointResult.Saved && CaptureCount(full) == 240,
            "automatic adapter admits the last available automatic slot with confirmed readback");
        fullClock.Advance(180);
        var reached = await almostFull.WakeAsync();
        check(reached.LastResult == CheckpointResult.CapacityReached && reached.LastSavedAt == lastAutomatic.LastSavedAt &&
            reached.CheckAgainIn == TimeSpan.FromMinutes(3) && CaptureCount(full) == 240,
            "automatic adapter preserves the manual reserve without a fast retry or losing prior confirmation");
        await fullService.SaveAsync(fullDraft, [0]);
        check(CaptureCount(full) == 241, "manual adapter can write in the reserved slots");

        // A published but unreadable record is ambiguous. Never report Saved
        // or retry it as though no write was made.
        string uncertain = Path.Combine(scratch, "shared-writer-uncertain");
        var uncertainStore = new LocalCaptureStore(uncertain, XorFixtureFrame, _ => null);
        var uncertainService = new LocalCaptureService(uncertainStore, _ => ([a], false), _ => true);
        var uncertainDraft = await uncertainService.DiscoverAsync();
        var uncertainClock = new FixtureClock();
        var unclear = uncertainService.CreateCheckpointCoordinatorForReviewedTargets(uncertainDraft, [0], uncertainClock);
        unclear.SetSession(CheckpointSession.Ready);
        unclear.SetPolicy(Periodic);
        uncertainClock.Advance(180);
        var unknown = await unclear.WakeAsync();
        uncertainClock.Advance(360);
        var later = await unclear.WakeAsync();
        check(unknown.LastResult == CheckpointResult.Unknown && unknown.LastSavedAt is null &&
            later.Mode == CheckpointMode.Reconcile && CaptureCount(uncertain) == 1,
            "failed exact readback remains Unknown with no automatic duplicate publication");

        string badInner = Path.Combine(scratch, "shared-writer-inner-unavailable");
        Directory.CreateDirectory(Path.Combine(badInner, ".capture.lock"));
        var broken = new LocalCaptureService(new LocalCaptureStore(badInner, XorFixtureFrame, XorFixtureFrame),
            _ => ([a], false), _ => true);
        var brokenDraft = await broken.DiscoverAsync();
        var brokenClock = new FixtureClock();
        var unable = broken.CreateCheckpointCoordinatorForReviewedTargets(brokenDraft, [0], brokenClock);
        unable.SetSession(CheckpointSession.Ready);
        unable.SetPolicy(Periodic);
        brokenClock.Advance(180);
        var blocked = await unable.WakeAsync();
        check(blocked.LastResult == CheckpointResult.Unknown && blocked.Mode == CheckpointMode.Reconcile &&
            blocked.LastSavedAt is null && CaptureCount(badInner) == 0,
            "inner writer error requires reconciliation, not outer lease contention, confirmed capacity, or a save");
    }

    private static int CaptureCount(string home) => Directory.GetFiles(home, "capture-*.srse").Length;

    private static byte[] XorFixtureFrame(byte[] bytes) => bytes.Select(b => (byte)(b ^ 0xa5)).ToArray();

    private sealed class CancelOnAcquire(ICheckpointWriteLease inner, CancellationTokenSource source) : ICheckpointWriteLease
    {
        public IDisposable? TryAcquire(CancellationToken cancellationToken = default)
        {
            var held = inner.TryAcquire(cancellationToken);
            source.Cancel();
            return held;
        }
    }

    private static async Task<CheckpointResult> AwaitCancellation(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return CheckpointResult.Blocked;
    }

    private sealed class Lease : ICheckpointWriteLease
    {
        internal bool Held;
        internal int Attempts;
        public IDisposable? TryAcquire(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Attempts++;
            if (Held) return null;
            Held = true;
            return new Token(this);
        }
        private sealed class Token(Lease owner) : IDisposable
        {
            public void Dispose() => owner.Held = false;
        }
    }

    private sealed class Recorder : IAutomaticCheckpointWriter
    {
        internal int Count;
        internal CancellationToken LastToken;
        internal Func<CheckpointReason, CancellationToken, ValueTask<CheckpointResult>> Next =
            (_, _) => ValueTask.FromResult(CheckpointResult.Saved);
        public ValueTask<CheckpointResult> WriteAsync(CheckpointReason reason, CancellationToken token)
        {
            Count++;
            LastToken = token;
            return Next(reason, token);
        }
    }

    private sealed class FixtureClock : TimeProvider
    {
        private readonly List<FixtureTimer> timers = [];
        private long ticks;
        private DateTimeOffset wall = DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (timers) return ticks; }
        public override DateTimeOffset GetUtcNow() { lock (timers) return wall; }
        internal int PendingTimers { get { lock (timers) return timers.Count(t => t.Deadline is not null); } }
        internal void SetWallClock(DateTimeOffset utc) { lock (timers) wall = utc; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FixtureTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }
        internal void Advance(int seconds)
        {
            FixtureTimer[] ready;
            lock (timers)
            {
                wall = wall.AddSeconds(seconds);
                ticks += TimeSpan.FromSeconds(seconds).Ticks;
                ready = timers.Where(t => t.Deadline <= ticks).ToArray();
                foreach (var item in ready) timers.Remove(item);
            }
            foreach (var item in ready) item.Invoke();
        }
        private sealed class FixtureTimer(FixtureClock clock, TimerCallback callback, object? state) : ITimer
        {
            internal long? Deadline;
            private bool disposed;
            internal void Invoke() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Use one-shot timers.");
                lock (clock.timers)
                {
                    if (disposed) return false;
                    Deadline = dueTime == Timeout.InfiniteTimeSpan ? null : clock.ticks + dueTime.Ticks;
                    if (!clock.timers.Contains(this)) clock.timers.Add(this);
                    return true;
                }
            }
            public void Dispose()
            {
                lock (clock.timers) { disposed = true; clock.timers.Remove(this); }
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
