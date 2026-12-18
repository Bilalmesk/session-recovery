namespace SessionRecovery.Core;

public sealed record DesktopDrill(int Checked, int Available, int? Added, int? Removed)
{
    public int ExcludedNow { get; init; }

    public static DesktopDrill Evaluate(LocalCaptureStore store, Guid id, string digest,
        Guid? olderId, string? olderDigest, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = store.Read(id, digest) ?? throw new IOException("Missing capture.");
        LocalCaptureSnapshot? older = null;
        if (olderId.HasValue)
        {
            if (olderDigest is null || olderId.Value == id) throw new IOException("Invalid comparison.");
            older = store.Read(olderId.Value, olderDigest) ?? throw new IOException("Missing prior capture.");
        }
        bool Available(LocalCaptureTarget target) => LocalCapturePath.VerifyLocalTarget(target) &&
            (target.Context is not {Browser:0} context || context.Lines.All(path=>
                WorkspaceFiles.Accessible(BrowserProfiles.Leaf(target.Path),path)));
        var report = Probe(current.Targets, older?.Targets, Available, token);
        if (!store.IsDesktopTest) return report;
        var rules = DesktopPreferenceStore.ForCurrentUser().Read();
        return report with { ExcludedNow = current.Targets.Count(rules.Excludes) };
    }

    internal static DesktopDrill Probe(IReadOnlyList<LocalCaptureTarget> selected,
        IReadOnlyList<LocalCaptureTarget>? older, Func<LocalCaptureTarget, bool> exists, CancellationToken token)
    {
        int available = 0;
        foreach (var target in selected)
        {
            token.ThrowIfCancellationRequested();
            if (exists(target)) available++;
        }
        if (older is null) return new(selected.Count, available, null, null);
        var prior = older.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var latest = selected.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(selected.Count, available, latest.Count(path => !prior.Contains(path)),
            prior.Count(path => !latest.Contains(path)));
    }
}
