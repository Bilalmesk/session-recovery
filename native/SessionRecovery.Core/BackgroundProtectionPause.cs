namespace SessionRecovery.Core;

public static class BackgroundProtectionPause
{
    public static DesktopProtection SetForCurrentUser(bool pause) => Set(DesktopPreferenceStore.ForCurrentUser(),
        LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest).CreateCheckpointWriteLease(), pause, DateTimeOffset.UtcNow);

    // A deliberate opt-out is an orderly worker shutdown, not an interruption.
    public static bool StopIfOptedOut(DesktopProtection policy, EventWaitHandle stop)
    {
        if (policy.Enabled && policy.ProtectAfterExit) return false;
        stop.Set();
        return true;
    }

    internal static DesktopProtection Set(DesktopPreferenceStore store, ICheckpointWriteLease writers, bool pause, DateTimeOffset now)
    {
        using var held = writers.TryAcquire() ?? throw new IOException("Protection preferences are busy.");
        var current = store.Read();
        var policy = current.Protection;
        // Use the action the menu showed, not a toggle of possibly changed state. Preserve active timers.
        if (!policy.Enabled || !policy.ProtectAfterExit || policy.Paused(now) == pause) return policy;
        var next = policy with { PauseUntil = pause ? DateTimeOffset.MaxValue : null };
        store.Write(current.Edit(current.Theme, null, null) with { Protection = next });
        return next;
    }
}

// Capture suppression must never suppress the worker's own authorization poll.
public sealed class BackgroundPolicyMonitor(Func<DesktopProtection> read, Func<DesktopProtection, bool> environmentPaused)
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private TimeSpan next = Interval;

    public bool AllowsCapture(TimeSpan elapsed, DateTimeOffset now, ref DesktopProtection policy,
        bool holdOnError, EventWaitHandle stop)
    {
        if (elapsed >= next)
        {
            next = elapsed + Interval; // Failed reads are bounded too. The host suspends on error.
            policy = read();
            if (BackgroundProtectionPause.StopIfOptedOut(policy, stop)) return false;
        }
        return !holdOnError && !policy.Paused(now) && !environmentPaused(policy);
    }
}
