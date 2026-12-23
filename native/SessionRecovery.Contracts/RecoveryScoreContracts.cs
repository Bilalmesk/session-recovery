using SessionRecovery.Core;

/// <summary>The recovery score is pure arithmetic, so it is proved here rather than on a machine.</summary>
internal static class RecoveryScoreContracts
{
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTimeOffset.Parse("2026-12-20T12:00:00+00:00");
        RecoveryScoreInputs Healthy(DateTimeOffset? newest = null) => new(now, newest ?? now.AddMinutes(-5),
            Unreadable: 0, ProtectionEnabled: true, Paused: false, Records: 10, Capacity: 240,
            FreeBytes: 50L * 1024 * 1024 * 1024, LastRestoreIncomplete: false);

        var healthy = RecoveryScore.Evaluate(Healthy());
        check(healthy.Score == 100 && healthy.Findings.Length == 0,
            "a fresh capture with protection on and room to spare scores 100 with no findings");

        check(RecoveryScore.Evaluate(Healthy() with { Newest = null }) is { Score: 20 } none &&
            none.Findings.Any(f => f.Contains("No readable capture", StringComparison.Ordinal)),
            "no readable capture costs eighty points and says so");

        check(RecoveryScore.Evaluate(Healthy() with { Newest = now.AddMinutes(-46) }) is { Score: 75 } stale &&
            stale.Findings.Any(f => f.Contains("Stale capture", StringComparison.Ordinal)),
            "a capture older than forty-five minutes costs twenty-five points");

        check(RecoveryScore.Evaluate(Healthy() with { Newest = now.AddMinutes(-45) }).Score == 100,
            "a capture exactly at the staleness boundary is still fresh");

        check(RecoveryScore.Evaluate(Healthy() with { Unreadable = 3 }).Score == 65,
            "unreadable captures cost thirty-five points");
        check(RecoveryScore.Evaluate(Healthy() with { ProtectionEnabled = false }).Score == 85,
            "protection switched off costs fifteen points");
        check(RecoveryScore.Evaluate(Healthy() with { Paused = true }).Score == 80,
            "a pause costs twenty points");
        check(RecoveryScore.Evaluate(Healthy() with { Records = 240 }).Score == 80,
            "a full history costs twenty points and points at retention");
        check(RecoveryScore.Evaluate(Healthy() with { FreeBytes = 199L * 1024 * 1024 }).Score == 75,
            "low disk space costs twenty-five points");
        check(RecoveryScore.Evaluate(Healthy() with { LastRestoreIncomplete = true }).Score == 85,
            "an incomplete last restore costs fifteen points");

        var worst = RecoveryScore.Evaluate(new(now, null, 5, false, true, 240, 240, 1, true));
        check(worst.Score == 0 && worst.Findings.Length == 7,
            "everything wrong at once floors the score at zero and still names every finding");
        check(RecoveryScore.Evaluate(Healthy() with { Newest = null, Unreadable = 1 }).Score == 0,
            "the score never goes below zero even when the deductions exceed a hundred");

        var repeated = RecoveryScore.Evaluate(Healthy() with { Unreadable = 2, Paused = true });
        check(repeated.Findings.SequenceEqual(RecoveryScore.Evaluate(Healthy() with { Unreadable = 2, Paused = true }).Findings),
            "the same inputs always produce the same findings in the same order");

        bool refused = false;
        try { RecoveryScore.Evaluate(Healthy() with { Records = -1 }); }
        catch (ArgumentOutOfRangeException) { refused = true; }
        check(refused, "the score refuses a negative count instead of inventing one");
        refused = false;
        try { RecoveryScore.Evaluate(Healthy() with { Now = default }); }
        catch (ArgumentException) { refused = true; }
        check(refused, "the score refuses to run without a clock");
    }
}
