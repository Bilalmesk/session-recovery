using SessionRecovery.Core;

/// <summary>
/// The event timeline reads the Windows log, which no runner here can do. What it does with the
/// records it gets is pure, so that part is proved: which capture is the recovery point, and what
/// each event code is called.
/// </summary>
internal static class RecoveryEventContracts
{
    internal static void Run(Action<bool, string> check)
    {
        var crash = DateTimeOffset.Parse("2026-12-20T09:00:00+00:00");
        LocalCaptureSummary Row(int minutesBefore, bool imported = false, bool unreadable = false, string? digest = "d") =>
            new(Guid.NewGuid(), crash.AddMinutes(-minutesBefore), 1, 0, unreadable ? null : digest,
                unreadable ? LocalCaptureStatus.Unavailable : LocalCaptureStatus.Ready, imported);
        Guid IdOf(LocalCaptureSummary row) => row.Id;

        var before = Row(5);
        var earlier = Row(30);
        var rows = new[] { before, earlier, Row(-5), Row(60, imported: true), Row(90, unreadable: true) };
        check(RecoveryEvent.LastLocalBefore(rows, crash)?.Id == IdOf(before),
            "the recovery point is the newest readable local capture at or before the event");
        check(RecoveryEvent.LastLocalBefore(rows, crash.AddMinutes(-10))?.Id == IdOf(earlier),
            "an earlier event picks the capture that existed then, not the newest one");
        check(RecoveryEvent.LastLocalBefore([Row(60, imported: true), Row(90, unreadable: true)], crash) is null,
            "an imported or unreadable capture is never offered as a recovery point");
        check(RecoveryEvent.LastLocalBefore([], crash) is null, "no captures means no recovery point");

        string Meaning(int code) => new RecoveryEvent(crash, code).Meaning;
        check(Meaning(41) == "Unexpected restart" && Meaning(6008) == "Unexpected restart",
            "a power loss and an unexpected shutdown are named the same way");
        check(Meaning(1001) == "System error report" && Meaning(6005) == "System startup" &&
            Meaning(6006) == "Normal shutdown" && Meaning(1074) == "Requested shutdown",
            "a crash report, a startup, a normal shutdown and a requested one are told apart");
        check(Meaning(9999) == "System event", "an unknown code is called a system event instead of being guessed");
    }
}
