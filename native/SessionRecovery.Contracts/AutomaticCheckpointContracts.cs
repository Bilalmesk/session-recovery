using System.Runtime.InteropServices;
using SessionRecovery.Core;

internal static class AutomaticCheckpointContracts
{
    private static readonly AutomaticCheckpointPolicy Periodic = new() { Enabled = true };
    private static readonly AutomaticCheckpointPolicy Events = Periodic with { WorkspaceEvents = true };

    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        await RealStoreLeaseAsync(scratch, check);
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
