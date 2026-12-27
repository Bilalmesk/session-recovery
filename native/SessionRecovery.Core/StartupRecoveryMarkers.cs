namespace SessionRecovery.Core;

/// <summary>Timestamp-only interruption evidence. Unknown reads never authorize cleanup.</summary>
public static class StartupRecoveryMarkers
{
    public static bool Legal(long ticks) => ticks>=0 && ticks<=DateTimeOffset.MaxValue.UtcTicks;

    public static long? UnresolvedPrior(long? studio,long? protection,bool handedOff,
        long? reviewed,long now,long? latestEvent)
    {
        if(studio is not { } s || !Legal(s) || reviewed is not { } r || !Legal(r) ||
            !Legal(now) || now==0 || latestEvent is { } e && !Legal(e)) return null;
        if(!handedOff && (protection is not { } p || !Legal(p))) return null;
        long previous=Math.Max(s,handedOff?0:protection!.Value);
        return previous>r && previous<=now && (latestEvent is null || latestEvent<previous) ? previous : 0;
    }

    public static bool CanClearStaleProtection(bool handedOff,long? retainedPrior) => !handedOff && retainedPrior==0;

    public static long? TryArm(long stamp,Func<long,bool> write,Func<long?> read) =>
        stamp>0 && Legal(stamp) && write(stamp) && read()==stamp ? stamp : null;

    public static bool TryAcknowledge(long boundary,Func<long?> read,Func<long,bool> write)
    {
        if(boundary<=0 || !Legal(boundary) || read() is not { } current || !Legal(current)) return false;
        return current>=boundary || write(boundary) && read() is { } persisted && Legal(persisted) && persisted>=boundary;
    }

    // Null means no write. Zero is an ordinary acknowledged/clean end.
    // Restore exactly the previously observed marker, not the current clock.
    public static long? GracefulEndValue(long armed,long? current,long? reviewed,long? retainedPrior,bool requested)
    {
        if(armed<=0 || !Legal(armed) || current!=armed || reviewed is not { } r || !Legal(r) ||
            retainedPrior is not { } prior || !Legal(prior) || prior>armed) return null;
        return requested && prior>r ? prior : 0;
    }

    public static bool ExplicitDecision(bool current,bool canceled,bool review,bool skip) =>
        current && !canceled && (review || skip);

    public static bool CanAcknowledgeDecision(bool current,bool canceled,bool review,bool skip,bool exactEntry) =>
        ExplicitDecision(current,canceled,review,skip) && (review ? exactEntry : skip);
}
