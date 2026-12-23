namespace SessionRecovery.Core;

/// <summary>What the person asked retention to do. Zero means that rule is off.</summary>
public sealed record RetentionSettings(int KeepRecent, int KeepDays, bool Tiered, int KeepHourlyDays, int KeepDailyDays,
    int KeepHibernateCheckpoints);

/// <summary>One stored capture as retention sees it. Nothing here is a path.</summary>
public sealed record RetentionCandidate(Guid Id, DateTimeOffset CapturedAt, bool Pinned = false, bool Undo = false,
    bool Hibernate = false, bool Readable = true);

public sealed record RetentionDecision(IReadOnlyList<Guid> Reclaim, IReadOnlyList<Guid> Keep, IReadOnlyList<string> Why)
{
    public int Reclaimed => Reclaim.Count;
}

/// <summary>
/// Decides which stored captures may be reclaimed. It never decides to delete a capture it cannot
/// justify, never reclaims a pinned capture, an undo checkpoint or the newest readable one, and it
/// returns the reason for every capture it keeps so the caller can explain the decision.
/// </summary>
public static class Retention
{
    public static RetentionDecision Decide(IReadOnlyList<RetentionCandidate> captures, RetentionSettings settings,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(captures);
        ArgumentNullException.ThrowIfNull(settings);
        if (now == default) throw new ArgumentException("Retention needs the current time.", nameof(now));
        if (settings.KeepRecent < 0 || settings.KeepDays < 0 || settings.KeepHourlyDays < 0 ||
            settings.KeepDailyDays < 0 || settings.KeepHibernateCheckpoints < 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "A retention rule cannot be negative.");

        var ordered = captures.Where(c => c is not null && c.Id != Guid.Empty)
            .OrderByDescending(c => c.CapturedAt).ThenBy(c => c.Id).ToArray();
        var keep = new Dictionary<Guid, string>();
        void Keep(RetentionCandidate capture, string why) { if (!keep.ContainsKey(capture.Id)) keep[capture.Id] = why; }

        if (ordered.FirstOrDefault(c => c.Readable) is { } newest) Keep(newest, "newest readable capture");
        foreach (var capture in ordered)
        {
            if (capture.Pinned) Keep(capture, "pinned");
            else if (capture.Undo) Keep(capture, "undo checkpoint");
            else if (!capture.Readable) Keep(capture, "unreadable captures are never reclaimed by age");
        }

        if (settings.KeepRecent > 0)
            foreach (var capture in ordered.Take(settings.KeepRecent)) Keep(capture, "within the recent count");
        if (settings.KeepDays > 0)
        {
            var boundary = now.AddDays(-settings.KeepDays);
            foreach (var capture in ordered.Where(c => c.CapturedAt >= boundary)) Keep(capture, "within the kept days");
        }
        if (settings.KeepHibernateCheckpoints > 0)
            foreach (var capture in ordered.Where(c => c.Hibernate).Take(settings.KeepHibernateCheckpoints))
                Keep(capture, "kept hibernate checkpoint");

        if (settings.Tiered)
        {
            if (settings.KeepHourlyDays > 0)
            {
                var boundary = now.AddDays(-settings.KeepHourlyDays);
                foreach (var group in ordered.Where(c => c.CapturedAt >= boundary)
                    .GroupBy(c => new DateTimeOffset(c.CapturedAt.Year, c.CapturedAt.Month, c.CapturedAt.Day,
                        c.CapturedAt.Hour, 0, 0, c.CapturedAt.Offset)))
                    Keep(group.First(), "newest capture in its hour");
            }
            if (settings.KeepDailyDays > 0)
            {
                var boundary = now.AddDays(-settings.KeepDailyDays);
                foreach (var group in ordered.Where(c => c.CapturedAt >= boundary)
                    .GroupBy(c => c.CapturedAt.Date))
                    Keep(group.First(), "newest capture in its day");
            }
        }

        var reclaim = ordered.Where(c => !keep.ContainsKey(c.Id)).Select(c => c.Id).ToArray();
        return new(Array.AsReadOnly(reclaim), Array.AsReadOnly(keep.Keys.ToArray()),
            Array.AsReadOnly(ordered.Select(c => keep.TryGetValue(c.Id, out var why) ? $"{c.Id:N}: kept, {why}" : $"{c.Id:N}: reclaim").ToArray()));
    }
}
