namespace SessionRecovery.Core;

/// <summary>Everything the recovery score is allowed to look at. No paths, no profile, no event log.</summary>
public sealed record RecoveryScoreInputs(DateTimeOffset Now, DateTimeOffset? Newest, int Unreadable,
    bool ProtectionEnabled, bool Paused, int Records, int Capacity, long FreeBytes, bool LastRestoreIncomplete);

public sealed record RecoveryScoreResult(int Score, string[] Findings);

/// <summary>
/// The 0-100 recovery score and the findings behind it. Pure: the same inputs always give the same
/// score and the same ordered findings, so the arithmetic can be proved without a profile.
/// </summary>
public static class RecoveryScore
{
    public static RecoveryScoreResult Evaluate(RecoveryScoreInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Now == default) throw new ArgumentException("The score needs the current time.", nameof(inputs));
        if (inputs.Capacity < 0 || inputs.Records < 0 || inputs.Unreadable < 0 || inputs.FreeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(inputs), "The score cannot be given negative counts.");

        int score = 100;
        var findings = new List<string>();
        void Deduct(int points, string info) { score -= points; findings.Add(info); }

        if (inputs.Newest is not { } newest) Deduct(80, "No readable capture. Save one now.");
        else if (inputs.Now - newest > TimeSpan.FromMinutes(45)) Deduct(25, "Stale capture. Save the current workspace.");
        if (inputs.Unreadable > 0) Deduct(35, "Unreadable captures. Use a verified earlier entry.");
        if (!inputs.ProtectionEnabled) Deduct(15, "Workspace protection off. Enable it in Protection.");
        if (inputs.Paused) Deduct(20, "Protection paused. Resume to record.");
        if (inputs.Records >= inputs.Capacity) Deduct(20, "Automatic history full. Review retention.");
        if (inputs.FreeBytes < 200L * 1024 * 1024) Deduct(25, "Low disk space.");
        if (inputs.LastRestoreIncomplete) Deduct(15, "Last restore incomplete. Review the result.");
        return new(Math.Max(0, score), findings.ToArray());
    }
}
