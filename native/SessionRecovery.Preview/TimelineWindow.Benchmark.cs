using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private int _benchmarkFrame;
    private readonly Dictionary<FrameworkElement, int> _benchmarkTickets = [];
    private ScrollViewer? _benchScroller;

    // Enabled only with the synthetic benchmark switch. Neither the input text
    // nor a path is reported. The smoke app times its own UIA calls over QPC.
    private async Task MarkBenchmarkFrameAsync(FrameworkElement marker, string phase,
        Func<bool> isCurrent, CancellationToken token)
    {
        int ticket = _benchmarkTickets.TryGetValue(marker, out int previous) ? checked(previous + 1) : 1;
        _benchmarkTickets[marker] = ticket;
        var frame = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendered(object? sender, RenderedEventArgs args)
        {
            if (isCurrent() && _benchmarkTickets[marker] == ticket)
                frame.TrySetResult(Stopwatch.GetTimestamp());
        }
        CompositionTarget.Rendered += OnRendered;
        try
        {
            long renderedAt = await frame.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            if (isCurrent() && ticket == _benchmarkTickets[marker] && !token.IsCancellationRequested)
                AutomationProperties.SetHelpText(marker, $"StudioBench {phase} {++_benchmarkFrame} {renderedAt}");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (TimeoutException)
        {
            // Fail the external benchmark by not reporting a successful frame.
            SyntheticStartupDiagnostics.Mark("benchmark frame unavailable");
        }
        finally { CompositionTarget.Rendered -= OnRendered; }
    }

    private async void QueueBenchmarkFrame(FrameworkElement marker, string phase, Func<bool> isCurrent) =>
        await MarkBenchmarkFrameAsync(marker, phase, isCurrent, _lifetime.Token);

    private void ObserveScrollBenchmark()
    {
        if (_benchScroller is not null) return;
        _benchScroller = SearchScrollViewer(Sessions);
        if (_benchScroller is not null)
            _benchScroller.ViewChanged += (_, e) =>
            {
                if (!e.IsIntermediate && _stage == ReviewStage.Timeline && _pending is null)
                    QueueBenchmarkFrame(Sessions, "scroll", () => _stage == ReviewStage.Timeline);
            };
    }

    private static ScrollViewer? SearchScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (SearchScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
