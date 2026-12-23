using System.Diagnostics;

namespace SessionRecovery.Core;

internal interface IRequestedWindow : IDisposable
{
    bool HasWindow();
    int LayoutStatus => 0;
    DesktopPlacementStatus DesktopStatus => DesktopPlacementStatus.NotRequested;
}

internal static class PlacementObservation
{
    // Codes 1 and 10 are the only successful layout results; numeric order
    // must never allow a fitted window to hide a failed or missing one.
    internal static int Layout(IEnumerable<int> statuses,int requested)
    {
        var observed=statuses.Where(status=>status!=0).ToArray();
        int failure=observed.Where(status=>status is not (1 or 10)).DefaultIfEmpty(0).Max();
        if(observed.Length<requested) failure=Math.Max(failure,6);
        return failure!=0 ? failure : observed.Contains(10) ? 10 : observed.Contains(1) ? 1 : 0;
    }

    internal static DesktopPlacementStatus Desktop(IEnumerable<DesktopPlacementStatus> statuses,int requested)
    {
        var observed=statuses.Where(status=>status!=DesktopPlacementStatus.NotRequested).ToArray();
        if(observed.Length<requested || observed.Contains(DesktopPlacementStatus.Unverified)) return DesktopPlacementStatus.Unverified;
        if(observed.Contains(DesktopPlacementStatus.Unavailable)) return DesktopPlacementStatus.Unavailable;
        return observed.Contains(DesktopPlacementStatus.Verified) ? DesktopPlacementStatus.Verified : DesktopPlacementStatus.NotRequested;
    }
}

// This observation belongs only to the completed request. No identifiers or titles escape.
public sealed record WindowObservation(ApprovedRestoreResult Result, int Applications, int? Observed)
{
    public int[] SeenIndices { get; init; } = [];
    public int[] AbsentIndices { get; init; } = [];
}

public sealed partial class ApprovedRestorePlan
{
    public async Task<WindowObservation> ExecuteAndObserveAsync(IApproval? approval, CancellationToken token)
    {
        int apps = Targets.Count(t => t.Kind == ApprovedRestoreKind.Application);
        int layouts=Targets.Count(t=>t.Kind==ApprovedRestoreKind.Application && t.Context?.Position!=null);
        int desktops=Targets.Count(t=>t.Kind==ApprovedRestoreKind.Application && t.Context?.Position?.Desktop!=null);
        if (approval is not Approval ticket || !ReferenceEquals(Volatile.Read(ref approved), ticket))
            return new(new(ApprovedRestoreStatus.NotApproved, 0), apps, null);
        if (!ticket.Spend()) return new(new(ApprovedRestoreStatus.AlreadyUsed, 0), apps, null);

        var windows = new List<IRequestedWindow>(apps);
        var indices = new List<int>(apps);
        try
        {
            var result = engine.Execute(this, token, windows, indices);
            // All pins and the durable writer are released before any observation delay.
            if (result.Status != ApprovedRestoreStatus.RequestsRecorded) return new(result, apps, null);
            ApprovedRestoreResult WithPlacement() => result with
            {
                LayoutStatus=PlacementObservation.Layout(windows.Select(window=>window.LayoutStatus),layouts),
                DesktopStatus=PlacementObservation.Desktop(windows.Select(window=>window.DesktopStatus),desktops)
            };
            if (windows.Count == 0 || indices.Count!=windows.Count)
                return new(WithPlacement(), apps, null);
            var seen = new bool[windows.Count];
            int count = 0;
            var elapsed = Stopwatch.StartNew();
            try
            {
                do
                {
                    token.ThrowIfCancellationRequested();
                    for (int i = 0; i < windows.Count; ++i)
                    {
                        if (seen[i] || !windows[i].HasWindow()) continue;
                        seen[i] = true;
                        count++;
                    }
                    if (count == windows.Count) break;
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
                while (elapsed.Elapsed < TimeSpan.FromSeconds(15));
                return new(WithPlacement(), apps, windows.Count == apps ? count : null)
                {
                    SeenIndices=indices.Where((_,i)=>seen[i]).ToArray(),
                    AbsentIndices=indices.Where((_,i)=>!seen[i]).ToArray()
                };
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A stopped or unavailable observation never changes an acknowledged request.
                return new(result with { LayoutStatus=layouts>0 ? 6 : 0,
                    DesktopStatus=desktops>0 ? DesktopPlacementStatus.Unverified : DesktopPlacementStatus.NotRequested }, apps, null);
            }
        }
        finally { foreach (var window in windows) window.Dispose(); }
    }
}
