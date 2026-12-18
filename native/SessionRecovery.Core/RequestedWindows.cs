using System.Diagnostics;

namespace SessionRecovery.Core;

internal interface IRequestedWindow : IDisposable
{
    bool HasWindow();
}

// This observation belongs only to the completed request. No identifiers or titles escape.
public sealed record WindowObservation(ApprovedRestoreResult Result, int Applications, int? Observed);

public sealed partial class ApprovedRestorePlan
{
    public async Task<WindowObservation> ExecuteAndObserveAsync(IApproval? approval, CancellationToken token)
    {
        int apps = Targets.Count(t => t.Kind == ApprovedRestoreKind.Application);
        if (approval is not Approval ticket || !ReferenceEquals(Volatile.Read(ref approved), ticket))
            return new(new(ApprovedRestoreStatus.NotApproved, 0), apps, null);
        if (!ticket.Spend()) return new(new(ApprovedRestoreStatus.AlreadyUsed, 0), apps, null);

        var windows = new List<IRequestedWindow>(apps);
        try
        {
            var result = engine.Execute(this, token, windows);
            // All pins and the durable writer are released before any observation delay.
            if (result.Status != ApprovedRestoreStatus.RequestsRecorded || apps == 0 || windows.Count != apps)
                return new(result, apps, null);
            var seen = new bool[apps];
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
                    if (count == apps) break;
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
                while (elapsed.Elapsed < TimeSpan.FromSeconds(6));
                return new(result, apps, count);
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
