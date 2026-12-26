namespace SessionRecovery.Core;

public sealed record InsightsCounts(int Apps, int Sites, int Notes, long Bytes);

/// <summary>
/// The counts the Insights panel shows. Pure: it takes the captured items and the annotations and
/// returns distinct apps, distinct sites, notes that exist and the bytes stored, so it can be proved
/// without a profile.
/// </summary>
public static class Insights
{
    public static InsightsCounts Count(IEnumerable<(IReadOnlyList<LocalCaptureTarget> Targets, long Bytes)> captures,
        IEnumerable<DesktopAnnotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(captures);
        ArgumentNullException.ThrowIfNull(annotations);
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var (targets, size) in captures)
        {
            if (targets is null) continue;
            if (size > 0) bytes += size;
            foreach (var target in targets)
            {
                if (target is null) continue;
                if (target.Kind == LocalCaptureTargetKind.Application) apps.Add(target.Path);
                if (target.Context is not { Browser: > 0 } details) continue;
                foreach (var line in details.Lines)
                    if (line.Split('\t') is [_, var url] && Uri.TryCreate(url, UriKind.Absolute, out var parsed))
                        sites.Add(parsed.IdnHost);
            }
        }
        int notes = annotations.Count(annotation => annotation is { Note.Length: > 0 });
        return new(apps.Count, sites.Count, notes, bytes);
    }
}
