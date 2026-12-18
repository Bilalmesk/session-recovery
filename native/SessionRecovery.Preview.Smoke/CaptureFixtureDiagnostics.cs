internal static class CaptureFixtureDiagnostics
{
    internal const int MaximumThreads = 64;
    internal const int MaximumWindows = 128;

    internal enum ChildStage { Entry, Sta, SourceInitialized, ContentRendered }
    internal readonly record struct Counts(int Owned, int Visible, int VisibleOwnerless, bool Bounded);

    internal static Counts? Observe(uint processId, IEnumerable<uint> threadIds,
        Action<uint, Func<nint, bool>> enumerate, Func<nint, (uint Process, uint Thread)> owner,
        Func<nint, bool> isVisible, Func<nint, bool> isOwnerless)
    {
        int threads = 0, inspected = 0, owned = 0, visible = 0, visibleOwnerless = 0;
        bool threadLimit = false, callbackFaulted = false;
        foreach (uint thread in threadIds)
        {
            if (threads >= MaximumThreads)
            {
                threadLimit = true;
                break;
            }
            threads++;
            enumerate(thread, window =>
            {
                if (callbackFaulted || inspected >= MaximumWindows) return false;
                inspected++;
                // This visitor runs inside a native enumeration callback. No
                // managed observation error may cross that callback boundary.
                try
                {
                    if (owner(window) == (processId, thread))
                    {
                        bool shown = isVisible(window);
                        bool ownerless = shown && isOwnerless(window);
                        // A window may disappear while the snapshot is taken.
                        if (owner(window) == (processId, thread))
                        {
                            owned++;
                            if (shown) visible++;
                            if (ownerless) visibleOwnerless++;
                        }
                    }
                }
                catch (Exception)
                {
                    callbackFaulted = true;
                    return false;
                }
                return inspected < MaximumWindows;
            });
            if (callbackFaulted) return null;
            if (inspected >= MaximumWindows) break;
        }
        return new(owned, visible, visibleOwnerless, threadLimit || inspected >= MaximumWindows);
    }

    internal static void Stage(Action<string> output, ChildStage stage)
    {
        string? marker = stage switch
        {
            ChildStage.Entry => "child-entry",
            ChildStage.Sta => "sta-entry",
            ChildStage.SourceInitialized => "source-initialized",
            ChildStage.ContentRendered => "first-content-rendered",
            _ => null
        };
        if (marker is not null) Write(output, "Capture fixture stage: " + marker + ".");
    }

    internal static void Report(Func<Counts?> observe, Action<string> output)
    {
        Counts? sample = null;
        try { sample = observe(); }
        catch (Exception) { /* Do not hide the original readiness timeout. */ }
        Write(output, sample is { } counts
            ? FormattableString.Invariant($"Capture fixture window sample: own={counts.Owned}, visible={counts.Visible}, visible-ownerless={counts.VisibleOwnerless}, bounded={(counts.Bounded ? "yes" : "no")}.")
            : "Capture fixture window sample: unavailable.");
    }

    private static void Write(Action<string> output, string line)
    {
        try { output(line); }
        catch (Exception) { /* Diagnostics are best effort, not a readiness signal. */ }
    }
}
