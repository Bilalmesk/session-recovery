// Bounded class-only evidence on the disposable desktop. It retains no
// process metadata, captions, or paths for unrelated windows.
internal sealed class CaptureFixtureCabinetCensus
{
    internal const int MaxWindows = 2048;
    private readonly HashSet<nint> cabinets = [];
    private int visited;
    private bool incomplete;

    internal bool Visit(nint window, Func<nint, string?> readClass)
    {
        if (incomplete || visited >= MaxWindows) { incomplete = true; return false; }
        visited++;
        try
        {
            if (window == 0 || readClass(window) is not { Length: > 0 } name)
            { incomplete = true; return false; }
            if (name.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("ExploreWClass", StringComparison.OrdinalIgnoreCase)) cabinets.Add(window);
            return true;
        }
        catch (Exception)
        {
            incomplete = true;
            return false; // Do not let managed errors cross EnumWindows.
        }
    }

    internal nint[] Finish(bool completed)
    {
        if (!completed || incomplete)
            throw new InvalidOperationException("Could not complete the disposable desktop cabinet census.");
        return cabinets.ToArray();
    }

    internal static nint Corroborate(IReadOnlyList<nint> before, nint locationWindow, IReadOnlyList<nint> after) =>
        locationWindow != 0 && before.Count == 1 && after.Count == 1 &&
        before[0] == locationWindow && after[0] == locationWindow ? locationWindow : 0;
}
