namespace SessionRecovery.Core;

public static class BackgroundProtectionPause
{
    public static DesktopProtection SetForCurrentUser(bool pause) => Set(DesktopPreferenceStore.ForCurrentUser(),
        LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest).CreateCheckpointWriteLease(), pause, DateTimeOffset.UtcNow);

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
