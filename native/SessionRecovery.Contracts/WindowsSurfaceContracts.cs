using SessionRecovery.Core;

/// <summary>
/// The parts of the Windows surface a contract can reach. These run only on Windows, so the
/// Windows job in the native workflow is their proof; on any other runner they say so and skip.
/// </summary>
internal static class WindowsSurfaceContracts
{
    internal static void Run(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP: the event log read needs Windows.");
            return;
        }
        var events = RecoveryEvent.Recent();
        check(events is null || events.All(row => row.Code is 41 or 6008 or 6005 or 6006 or 1074 or 1001),
            "the event log read returns only the codes the timeline understands");
        check(events is null || events.All(row => row.Meaning.Length > 0),
            "every event the log returns has a name to show");
        check(events is null || events.All(row => row.Time <= DateTimeOffset.UtcNow.AddMinutes(1)),
            "the event log read never reports an event in the future");
    }
}
