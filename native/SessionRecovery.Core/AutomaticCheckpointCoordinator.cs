namespace SessionRecovery.Core;

public sealed record AutomaticCheckpointPolicy
{
    public bool Enabled { get; init; }
    public bool WorkspaceEvents { get; init; }
    public TimeSpan Period { get; init; } = TimeSpan.FromMinutes(3);
}

public enum CheckpointSession { Unavailable, Ready, Locked, Suspended, Ending }
public enum CheckpointSignal { Workspace, TitleOnly }
public enum CheckpointReason { Periodic, Workspace, TitleOnly, Retry }
public enum CheckpointMode { Disabled, Paused, SessionUnavailable, Waiting, Capturing, Reconcile, Stopped }
public enum CheckpointResult { None, Saved, Unchanged, LeaseBusy, NotSavedRetryable, Blocked, Cancelled, Unknown, CapacityReached }

public sealed record AutomaticCheckpointStatus(CheckpointMode Mode, bool WorkInFlight,
    CheckpointResult LastResult, CheckpointReason? LastReason, DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastSavedAt, TimeSpan? CheckAgainIn);

/// <summary>Must coordinate all writers for the current user and preview store. Never wait or bypass another owner.</summary>
public interface ICheckpointWriteLease
{
    /// <summary>
    /// Returns an owned lease, or null only for contention. Throws on cancellation or unavailable storage.
    /// </summary>
    IDisposable? TryAcquire(CancellationToken cancellationToken = default);
}

/// <summary>
/// The existing protected writer owns publication, not this coordinator.
/// Return Saved only after verified publication; Unchanged means no record was
/// written. Use CapacityReached only after confirming no capacity within the
/// writer's ownership gate, and NotSavedRetryable only for a definite
/// pre-publication failure.
/// Throw cancellation only if no record was published. Use Unknown or let
/// other exceptions surface when publication cannot be resolved.
/// </summary>
public interface IAutomaticCheckpointWriter
{
    ValueTask<CheckpointResult> WriteAsync(CheckpointReason reason, CancellationToken cancellationToken);
}

/// <summary>
/// Opt-in, host-driven coordination only. No constructor side effects, OS
/// callbacks, registered timers, file paths, desktop capture, or implicit writes.
/// A host can await WaitUntilDueAsync and then invoke WakeAsync once. Inject
/// TimeProvider and per-user lease/writer adapters from the verified host.
/// </summary>
public sealed class AutomaticCheckpointCoordinator
{
    private static readonly TimeSpan StructuralQuiet = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StructuralMax = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StructuralCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TitleQuiet = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TitleMax = TimeSpan.FromSeconds(60);
    // How long one window waits before it may produce another unsaved-work checkpoint. The
    // pacing is per window: two documents becoming dirty a few seconds apart each get their
    // own checkpoint, and a busy desktop opening and closing windows cannot starve them. What
    // this still costs the person: if they edit the same document, save, and edit it again
    // inside two minutes, the second edit is not checkpointed on its own - the periodic timer
    // and the next transition cover it. A caller that offers no window identity is paced as
    // one window, which is what this was before the identity existed.
    private static readonly TimeSpan TitleCooldown = TimeSpan.FromSeconds(120);
    private const int MaxRetries = 2;

    private readonly TimeProvider _clock;
    private readonly long _origin;
    private readonly ICheckpointWriteLease _leases;
    private readonly IAutomaticCheckpointWriter _writer;
    private readonly object _gate = new();
    private AutomaticCheckpointPolicy _policy = new();
    private CheckpointSession _session;
    private bool _stopped;
    private CapturePause _pause;
    private bool _paused;
    private TimeSpan? _pauseDeadline;
    private TimeSpan _periodic;
    private (TimeSpan First, TimeSpan Last)? _structural;
    // When each window last produced an unsaved-work checkpoint. Pacing is per window: one
    // document becoming dirty must not wait behind another window's checkpoint, which is what
    // a single timestamp here used to make it do. The empty key is the caller that offers no
    // window identity, and it paces as one window did before.
    private readonly Dictionary<string, TimeSpan> _titleAttempts = new(StringComparer.Ordinal);
    // Pending unsaved-work signals, one per window: the earliest deadline wins, and each
    // window's own last checkpoint floors its own deadline, so one document's checkpoint
    // never delays another's.
    private readonly Dictionary<string, (TimeSpan First, TimeSpan Last)> _titles = new(StringComparer.Ordinal);
    private TimeSpan? _attempt;
    private TimeSpan? _retry;
    private int _retries;
    private TimeSpan _retryPacing;
    private long _revision;
    private CancellationTokenSource? _work;
    private CheckpointResult _result;
    private bool _needsReconcile;
    private DateTimeOffset? _attemptUtc;
    private DateTimeOffset? _savedUtc;
    private CheckpointReason? _reason;
    private TaskCompletionSource _pulse = NewPulse();

    public AutomaticCheckpointCoordinator(TimeProvider clock, ICheckpointWriteLease leases,
        IAutomaticCheckpointWriter writer)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentNullException.ThrowIfNull(writer);
        (_clock, _origin, _leases, _writer) = (clock, clock.GetTimestamp(), leases, writer);
    }

    public void SetPolicy(AutomaticCheckpointPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.Period < TimeSpan.FromMinutes(1) || policy.Period > TimeSpan.FromHours(24))
            throw new ArgumentOutOfRangeException(nameof(policy));
        CancellationTokenSource? work;
        lock (_gate)
        {
            if (_stopped || policy == _policy) return;
            _policy = policy;
            work = Restart(Now);
        }
        RequestCancel(work);
    }

    public void SetSession(CheckpointSession session)
    {
        if (!Enum.IsDefined(session)) throw new ArgumentOutOfRangeException(nameof(session));
        CancellationTokenSource? work;
        lock (_gate)
        {
            if (_stopped || _session == session) return;
            _session = session;
            work = Restart(Now);
        }
        RequestCancel(work);
    }

    public void SetPause(CapturePause pause)
    {
        CancellationTokenSource? work;
        lock (_gate)
        {
            if (_stopped || _pause == pause) return;
            _pause = pause;
            TimeSpan now = Now;
            // A malformed marker is not permission to collect. Explicit review
            // by the host is necessary before an invalid pause is cleared.
            _paused = pause.InvalidTimestamp || pause.State is not (PauseState.NotPaused or PauseState.Expired);
            var remaining = pause.ResumeAt - _clock.GetUtcNow();
            _pauseDeadline = _paused && pause.State == PauseState.Active && !pause.InvalidTimestamp &&
                remaining is { } duration ? now + Max(TimeSpan.Zero, duration) : null;
            _ = ExpirePause(now);
            work = Restart(now);
        }
        RequestCancel(work);
    }

    public void Observe(CheckpointSignal signal, string? window = null)
    {
        if (!Enum.IsDefined(signal)) throw new ArgumentOutOfRangeException(nameof(signal));
        string key = window ?? "";
        lock (_gate)
        {
            TimeSpan now = Now;
            _ = ExpirePause(now);
            if (Mode(ignoreWork: true) != CheckpointMode.Waiting || !_policy.WorkspaceEvents) return;
            var prior = Due()?.Time;
            if (signal == CheckpointSignal.Workspace)
            {
                _structural = (_structural?.First ?? now, now);
                _titles.Clear(); // A shorter structural signal wins over title noise.
            }
            else if (_structural is null)
            {
                // This window's own pacing, not the desktop's: a window that already produced an
                // unsaved-work checkpoint waits out its cooldown, and every other window does
                // not. The person loses at most this document's typing, never the whole
                // desktop's turn.
                // A window inside its own cooldown still records the signal; the deadline is
                // floored by that window's attempt below, so it defers rather than disappears.
                _titles[key] = (_titles.TryGetValue(key, out var priorTitle) ? priorTitle.First : now, now);
            }
            else return;
            // Stay with the earlier timer when a burst delays its deadline.
            // Faster events can move it earlier; later ones don't churn timers.
            if (Due() is { Time: var after } && (prior is null || after < prior))
                Pulse();
        }
    }

    public AutomaticCheckpointStatus GetStatus()
    {
        lock (_gate) return Status(Now);
    }

    /// <summary>Clear an unknown publication only after the host has reconciled the existing store.</summary>
    public void ConfirmStoreReconciled()
    {
        lock (_gate)
        {
            if (_stopped || _work is not null || !_needsReconcile) return;
            _needsReconcile = false;
            _ = Restart(Now);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? work;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            work = Restart(Now);
        }
        RequestCancel(work);
    }

    /// <summary>A cancellable, one-shot wait. May wake for pause expiry; only WakeAsync can reserve capture.</summary>
    public async Task<bool> WaitUntilDueAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task changed;
            TimeSpan? wait;
            TimeSpan deadline;
            lock (_gate)
            {
                var now = Now;
                var status = Status(now);
                if (status.Mode == CheckpointMode.Stopped) return false;
                changed = _pulse.Task;
                _watching = true;
                wait = status.CheckAgainIn;
                deadline = now + (wait ?? TimeSpan.Zero);
            }
            if (wait == TimeSpan.Zero) return true;
            if (wait is null)
            {
                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }
            // Keep the losing timer from running after a new signal supersedes it.
            using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // TimeProvider implementations and runtime timers commonly bound a
            // single delay to ~49 days; longer user pauses still progress in days.
            Task delay = Task.Delay(Min(Max(TimeSpan.Zero, deadline - Now), TimeSpan.FromDays(1)),
                _clock, interrupted.Token);
            if (Now < deadline) _ = await Task.WhenAny(changed, delay).ConfigureAwait(false);
            await interrupted.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Run at most one eligible checkpoint. There is no catch-up loop or retry spin.</summary>
    public async Task<AutomaticCheckpointStatus> WakeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenSource work;
        CheckpointReason reason;
        long revision;
        lock (_gate)
        {
            TimeSpan now = Now;
            var status = Status(now);
            if (status.Mode != CheckpointMode.Waiting || Due() is not { Time: var time, Reason: var pending } ||
                time > now) return status;
            work = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _work = work;
            reason = pending;
            if (reason != CheckpointReason.Retry)
                _retryPacing = reason == CheckpointReason.TitleOnly ? TitleCooldown : StructuralCooldown;
            if (reason == CheckpointReason.TitleOnly)
            {
                if (_titleAttempts.Count > 256) _titleAttempts.Clear();
                _titleAttempts[EarliestTitleKey()] = now;
            }
            revision = _revision;
            _structural = null;
            _titles.Clear();
            _retry = null;
            _attempt = now;
            _attemptUtc = _clock.GetUtcNow();
            _reason = reason;
            Pulse();
        }

        CheckpointResult outcome = CheckpointResult.Unknown;
        bool inWriter = false;
        bool leaseReleaseFailed = false;
        IDisposable? lease = null;
        try
        {
            work.Token.ThrowIfCancellationRequested();
            lease = _leases.TryAcquire(work.Token);
            // An asynchronous cancel or config change may arrive while taking
            // the lease. Never call the collector after observing one.
            lock (_gate)
            {
                if (revision != _revision)
                    throw new OperationCanceledException(work.Token);
                work.Token.ThrowIfCancellationRequested();
            }
            if (lease is null) outcome = CheckpointResult.LeaseBusy;
            else
            {
                work.Token.ThrowIfCancellationRequested();
                inWriter = true;
                outcome = await _writer.WriteAsync(reason, work.Token).ConfigureAwait(false);
                if (outcome is not (CheckpointResult.Saved or CheckpointResult.Unchanged or
                    CheckpointResult.NotSavedRetryable or CheckpointResult.Blocked or
                    CheckpointResult.Cancelled or CheckpointResult.Unknown or CheckpointResult.CapacityReached))
                    outcome = CheckpointResult.Unknown;
            }
        }
        catch (OperationCanceledException) when (!inWriter || work.IsCancellationRequested)
        { outcome = CheckpointResult.Cancelled; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { outcome = inWriter ? CheckpointResult.Unknown : CheckpointResult.Blocked; }
        finally
        {
            try { lease?.Dispose(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A confirmed published record stays confirmed. Otherwise a
                // broken ownership adapter must be reconciled before retrying.
                leaseReleaseFailed = true;
            }
            lock (_gate)
            {
                TimeSpan now = Now;
                _work = null;
                _result = outcome;
                _needsReconcile = leaseReleaseFailed || outcome == CheckpointResult.Unknown;
                if (outcome == CheckpointResult.Saved) _savedUtc = _clock.GetUtcNow();
                if (revision == _revision)
                {
                    _periodic = now + _policy.Period;
                    if ((outcome is CheckpointResult.NotSavedRetryable or CheckpointResult.LeaseBusy) &&
                        !_needsReconcile && !work.IsCancellationRequested && _retries < MaxRetries)
                    {
                        _retries++;
                        _retry = Max(now + TimeSpan.FromSeconds(30 * _retries),
                            _attempt!.Value + _retryPacing);
                    }
                    else _retries = 0;
                }
                else if (outcome is CheckpointResult.Saved or CheckpointResult.Unchanged)
                    _periodic = Max(_periodic, now + _policy.Period);
                work.Dispose();
                Pulse();
            }
        }
        return GetStatus();
    }

    private TimeSpan Now => _clock.GetElapsedTime(_origin);

    private CheckpointMode Mode(bool ignoreWork = false)
    {
        if (_stopped) return CheckpointMode.Stopped;
        if (!_policy.Enabled) return CheckpointMode.Disabled;
        if (_paused) return CheckpointMode.Paused;
        if (_session != CheckpointSession.Ready) return CheckpointMode.SessionUnavailable;
        if (_needsReconcile) return CheckpointMode.Reconcile;
        if (!ignoreWork && _work is not null) return CheckpointMode.Capturing;
        return CheckpointMode.Waiting;
    }

    private AutomaticCheckpointStatus Status(TimeSpan now)
    {
        _ = ExpirePause(now);
        CheckpointMode mode = Mode();
        TimeSpan? next = mode switch
        {
            CheckpointMode.Waiting => Max(TimeSpan.Zero, Due()!.Value.Time - now),
            CheckpointMode.Paused when _pauseDeadline is { } until => Max(TimeSpan.Zero, until - now),
            _ => null
        };
        return new(mode, _work is not null, _result, _reason, _attemptUtc, _savedUtc, next);
    }

    private (TimeSpan Time, CheckpointReason Reason)? Due()
    {
        if (Mode() != CheckpointMode.Waiting) return null;
        var result = (_periodic, CheckpointReason.Periodic);
        if (_structural is { } structural)
        {
            TimeSpan at = Min(structural.Last + StructuralQuiet, structural.First + StructuralMax);
            if (_attempt is { } attempted) at = Max(at, attempted + StructuralCooldown);
            if (at < result.Item1) result = (at, CheckpointReason.Workspace);
        }
        else
        {
            foreach (var (key, title) in _titles)
            {
                TimeSpan at = TitleDeadline(key, title);
                if (at < result.Item1) result = (at, CheckpointReason.TitleOnly);
            }
        }
        if (_retry is { } retry) return (retry, CheckpointReason.Retry);
        return result;
    }

    private TimeSpan TitleDeadline(string key, (TimeSpan First, TimeSpan Last) title)
    {
        TimeSpan at = Min(title.Last + TitleQuiet, title.First + TitleMax);
        return _titleAttempts.TryGetValue(key, out var paced) ? Max(at, paced + TitleCooldown) : at;
    }

    private string EarliestTitleKey()
    {
        string best = "";
        TimeSpan? earliest = null;
        foreach (var (key, title) in _titles)
        {
            TimeSpan at = TitleDeadline(key, title);
            if (earliest is null || at < earliest) { earliest = at; best = key; }
        }
        return best;
    }

    private bool ExpirePause(TimeSpan now)
    {
        if (!_paused || _pauseDeadline is not { } until || now < until) return false;
        _paused = false;
        _pauseDeadline = null;
        _ = Restart(now);
        return true;
    }

    private CancellationTokenSource? Restart(TimeSpan now)
    {
        _revision++;
        _periodic = now + _policy.Period;
        _structural = null;
        _titles.Clear();
        _retry = null;
        _retries = 0;
        Pulse();
        return _work;
    }

    private static void RequestCancel(CancellationTokenSource? source)
    {
        if (source is null) return;
        try { source.Cancel(); }
        catch (Exception ex) when (ex is ObjectDisposedException or AggregateException) { }
    }

    private void Pulse()
    {
        // One allocation only when a caller actually requested a wait.
        if (_pulse.Task.IsCompleted || !_watching) return;
        _pulse.TrySetResult();
        _watching = false;
        _pulse = NewPulse();
    }

    private bool _watching;
    private static TaskCompletionSource NewPulse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a <= b ? a : b;
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a >= b ? a : b;
}
