namespace SessionRecovery.Core;

public sealed partial class LocalCaptureStore
{
    /// <summary>
    /// How many captures an import may add without taking the room a person needs for new
    /// captures. An import can never leave the profile with no manual slot left.
    /// </summary>
    internal int ImportCapacity => Math.Max(0, MaxCaptures - ManualCaptureReserve - List().Count);

    /// <summary>
    /// Publishes one verified legacy capture with its original instant. The record is marked imported, so
    /// the Studio keeps saying where it came from and never treats it as proof of this machine's state.
    /// Returns null when this profile is at its saved-capture limit.
    /// </summary>
    public LocalCaptureSnapshot? ImportLegacy(IReadOnlyList<LocalCaptureTarget> targets, DateTimeOffset capturedAt,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (capturedAt == default)
            throw new ArgumentException("A legacy snapshot needs its own capture time.", nameof(capturedAt));
        if (targets.Count > MaxTargets)
            throw new NotSupportedException("This legacy snapshot has more launchable items than one capture can hold.");
        return SaveCore(targets, capturedAt.ToUniversalTime(), WriterIntent.Manual, token, imported: true);
    }
}
