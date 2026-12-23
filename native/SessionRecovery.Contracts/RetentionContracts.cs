using SessionRecovery.Core;

/// <summary>
/// Retention decides what may be reclaimed. It is the only place that can authorise a delete,
/// so it is proved exhaustively here before anything is allowed to act on it.
/// </summary>
internal static class RetentionContracts
{
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTimeOffset.Parse("2026-12-20T12:00:00+00:00");
        RetentionCandidate At(int minutesAgo, bool pinned = false, bool undo = false, bool hibernate = false,
            bool readable = true, int id = 0) =>
            new(Guid.Parse($"00000000-0000-0000-0000-{id:D12}"), now.AddMinutes(-minutesAgo), pinned, undo, hibernate, readable);
        Guid Id(int id) => Guid.Parse($"00000000-0000-0000-0000-{id:D12}");

        // Nothing is reclaimed when every rule is off, and the newest readable capture is never touched.
        var all = new[] { At(0, id: 1), At(10, id: 2), At(20, id: 3) };
        var none = Retention.Decide(all, new(0, 0, false, 0, 0, 0), now);
        check(none.Reclaim.Count == 2 && !none.Reclaim.Contains(Id(1)) && none.Keep.Contains(Id(1)),
            "with every rule off only the newest readable capture is protected, never reclaimed by accident");
        check(none.Why.Any(line => line.Contains("newest readable", StringComparison.Ordinal)),
            "retention says why it kept the newest capture");

        // The recent count keeps exactly that many, newest first.
        var recent = Retention.Decide(all, new(2, 0, false, 0, 0, 0), now);
        check(recent.Keep.Contains(Id(1)) && recent.Keep.Contains(Id(2)) && recent.Reclaim.SequenceEqual([Id(3)]),
            "the recent count keeps the newest captures and reclaims the rest");

        // Kept days keeps everything inside the window.
        var days = Retention.Decide([At(60, id: 1), At(2 * 24 * 60, id: 2), At(9 * 24 * 60, id: 3)], new(0, 7, false, 0, 0, 0), now);
        check(days.Keep.Contains(Id(1)) && days.Keep.Contains(Id(2)) && days.Reclaim.SequenceEqual([Id(3)]),
            "kept days protects everything inside the window and nothing outside it");

        // Pinned, undo and unreadable captures are never reclaimed by any rule.
        var protectedRows = new[] { At(0, id: 1), At(5000, pinned: true, id: 2), At(5001, undo: true, id: 3), At(5002, readable: false, id: 4), At(5003, id: 5) };
        var guarded = Retention.Decide(protectedRows, new(1, 0, false, 0, 0, 0), now);
        check(!guarded.Reclaim.Contains(Id(2)) && !guarded.Reclaim.Contains(Id(3)) && !guarded.Reclaim.Contains(Id(4)),
            "a pinned, undo or unreadable capture is never reclaimed");
        check(guarded.Reclaim.SequenceEqual([Id(5)]), "an ordinary old capture is the only one reclaimed");
        check(guarded.Why.Any(line => line.Contains("pinned", StringComparison.Ordinal)),
            "retention says why it kept a pinned capture");

        // Tiers: one per hour and one per day inside their windows.
        var tieredRows = new[]
        {
            At(0, id: 1), At(5, id: 2), At(10, id: 3),          // one hour
            At(90, id: 4), At(95, id: 5),                        // earlier hour
            At(26 * 60, id: 6), At(26 * 60 + 5, id: 7),          // yesterday
            At(5 * 24 * 60, id: 8)                               // five days ago
        };
        var tiered = Retention.Decide(tieredRows, new(0, 0, true, 1, 7, 0), now);
        check(tiered.Keep.Contains(Id(1)) && tiered.Keep.Contains(Id(2)) && !tiered.Keep.Contains(Id(3)),
            "the hourly tier keeps the newest capture of each hour and lets the rest of that hour go");
        check(tiered.Keep.Contains(Id(4)) && !tiered.Keep.Contains(Id(5)),
            "the hourly tier keeps one capture from an earlier hour");
        check(tiered.Keep.Contains(Id(6)) && !tiered.Keep.Contains(Id(7)) && tiered.Keep.Contains(Id(8)),
            "the daily tier keeps one capture per day inside its window");

        // Hibernate checkpoints are kept by count.
        var hibernating = new[] { At(0, id: 1), At(100, hibernate: true, id: 2), At(200, hibernate: true, id: 3), At(300, hibernate: true, id: 4), At(400, id: 5) };
        var kept = Retention.Decide(hibernating, new(1, 0, false, 0, 0, 2), now);
        check(kept.Keep.Contains(Id(2)) && kept.Keep.Contains(Id(3)) && kept.Reclaim.Contains(Id(4)) && kept.Reclaim.Contains(Id(5)),
            "the newest hibernate checkpoints are kept and older ones may be reclaimed");

        // A capture with a zero id or a null row cannot authorise anything, and bad settings are refused.
        check(Retention.Decide([new(Guid.Empty, now)], new(0, 0, false, 0, 0, 0), now).Reclaim.Count == 0,
            "an empty identity is ignored rather than reclaimed");
        foreach (var bad in new[] { new RetentionSettings(-1, 0, false, 0, 0, 0), new RetentionSettings(0, -1, false, 0, 0, 0) })
        {
            bool threw = false;
            try { Retention.Decide(all, bad, now); }
            catch (ArgumentOutOfRangeException) { threw = true; }
            check(threw, "a negative retention rule is refused");
        }
        bool refusedDefaultClock = false;
        try { Retention.Decide(all, new(1, 0, false, 0, 0, 0), default); }
        catch (ArgumentException) { refusedDefaultClock = true; }
        check(refusedDefaultClock, "retention refuses to decide without a clock");

        // The decision is stable: the same inputs give the same answer, whatever order they arrive in.
        var reversed = all.Reverse().ToArray();
        check(Retention.Decide(reversed, new(2, 0, false, 0, 0, 0), now).Reclaim.SequenceEqual(recent.Reclaim),
            "the decision does not depend on the order captures are handed in");
    }
}
