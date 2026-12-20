using System.Diagnostics;

namespace SessionRecovery.Core;

internal interface IRequestedWindow : IDisposable
{
    bool HasWindow();
    int LayoutStatus => 0;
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
        if (approval is not Approval ticket || !ReferenceEquals(Volatile.Read(ref approved), ticket))
            return new(new(ApprovedRestoreStatus.NotApproved, 0), apps, null);
        if (!ticket.Spend()) return new(new(ApprovedRestoreStatus.AlreadyUsed, 0), apps, null);

        var windows = new List<IRequestedWindow>(apps);
        var indices = new List<int>(apps);
        try
        {
            var result = engine.Execute(this, token, windows, indices);
            // All pins and the durable writer are released before any observation delay.
            if (result.Status != ApprovedRestoreStatus.RequestsRecorded || windows.Count == 0 || indices.Count!=windows.Count)
                return new(result, apps, null);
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
                result=result with { LayoutStatus=windows.Max(window=>window.LayoutStatus) };
                return new(result, apps, windows.Count == apps ? count : null)
                {
                    SeenIndices=indices.Where((_,i)=>seen[i]).ToArray(),
                    AbsentIndices=indices.Where((_,i)=>!seen[i]).ToArray()
                };
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A stopped or unavailable observation never changes an acknowledged request.
                return new(result, apps, null);
            }
        }
        finally { foreach (var window in windows) window.Dispose(); }
    }
}
