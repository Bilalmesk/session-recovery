using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;

internal static class StudioBenchmark
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private static string Results(int count, int total) => $"Showing {count} of {total}";

    internal static void Run(string exe, string directory, int rows, bool commonOnly)
    {
        // The first process is first for this row count in this invocation, not a flushed OS cache.
        // The next five fresh processes are warm. No desktop screenshots or ETW
        // recording of other processes; all observations are scoped to this app.
        var warm = new Dictionary<string, List<double>>();
        for (int i = 0; i < 6; i++)
        {
            bool first = i == 0;
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = directory
            };
            start.ArgumentList.Add("--preview-en");
            start.ArgumentList.Add("--preview-benchmark");
            start.ArgumentList.Add(rows == 10000 ? "--preview-stress-10000" : "--preview-stress");
            long launched = Stopwatch.GetTimestamp();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No synthetic preview.");
            try
            {
                void Wait(string check, Func<bool> predicate)
                {
                    var until = Stopwatch.GetTimestamp();
                    do
                    {
                        if (process.HasExited) throw new InvalidOperationException("Preview exited during " + check);
                        try { if (predicate()) return; }
                        catch (ElementNotAvailableException) { }
                        Thread.Sleep(12);
                    } while (Stopwatch.GetElapsedTime(until) < TimeSpan.FromSeconds(12));
                    throw new TimeoutException("Studio benchmark: " + check);
                }

                Wait("owned preview HWND", () => { process.Refresh(); return process.MainWindowHandle != 0; });
                var window = AutomationElement.FromHandle(process.MainWindowHandle);
                if (window.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong UIA root.");

                AutomationElement? Find(string id) => window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, id));

                T Pattern<T>(string id, AutomationPattern pattern) where T : class =>
                    Find(id)?.GetCurrentPattern(pattern) as T ?? throw new InvalidOperationException("Missing " + id);

                void Measure(string phase, string id, string? expected, long from)
                {
                    long timestamp = 0;
                    Wait(phase, () =>
                    {
                        var element = Find(id);
                        if (element is null || element.Current.IsOffscreen ||
                            (expected is not null && element.Current.Name != expected)) return false;
                        string[] marker = element.Current.HelpText.Split(' ');
                        return marker.Length == 4 && marker[0] == "StudioBench" && marker[1] == phase &&
                               long.TryParse(marker[3], NumberStyles.None, CultureInfo.InvariantCulture, out timestamp) &&
                               timestamp > from && timestamp <= Stopwatch.GetTimestamp();
                    });

                    double duration = Stopwatch.GetElapsedTime(from, timestamp).TotalMilliseconds;
                    Console.WriteLine(FormattableString.Invariant(
                        $"STUDIO {rows} {(first ? "first-for-size" : "warm")} phase={phase} ms={duration:F2}"));
                    if (first) return;
                    if (!warm.TryGetValue(phase, out var samples)) warm.Add(phase, samples = []);
                    samples.Add(duration);
                }

                Measure("ready", "ResultCount", Results(rows, rows), launched);
                if (first)
                {
                    var bounds = window.Current.BoundingRectangle;
                    Console.WriteLine(FormattableString.Invariant(
                        $"STUDIO ENV window={bounds.Width:N0}x{bounds.Height:N0} dpi={GetDpiForWindow(process.MainWindowHandle)} logicalCpus={Environment.ProcessorCount} windows={Environment.OSVersion.Version}"));
                }
                var search = Pattern<ValuePattern>("TimelineFilter", ValuePattern.Pattern);
                long action = Stopwatch.GetTimestamp();
                search.SetValue("timetable");
                Measure("search", "ResultCount", Results(rows / 4, rows), action);
                action = Stopwatch.GetTimestamp();
                search.SetValue("");
                Measure("search", "ResultCount", Results(rows, rows), action);

                if (!commonOnly)
                {
                    var filter = Find("TimelineStatusFilter") ??
                        throw new InvalidOperationException("Missing visible status filter.");
                    ((ExpandCollapsePattern)filter.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                    AutomationElement? Option(string text) => window.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.NameProperty, text),
                        new PropertyCondition(AutomationElement.IsSelectionItemPatternAvailableProperty, true)));
                    Wait("visible status options", () => Option("Needs attention") is not null);
                    action = Stopwatch.GetTimestamp();
                    ((SelectionItemPattern)Option("Needs attention")!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    Measure("filter", "ResultCount", Results(rows / 2, rows), action);
                    ((ExpandCollapsePattern)filter.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                    Wait("visible all-status option", () => Option("All statuses") is not null);
                    action = Stopwatch.GetTimestamp();
                    ((SelectionItemPattern)Option("All statuses")!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    Measure("filter", "ResultCount", Results(rows, rows), action);
                }

                var scroll = Pattern<ScrollPattern>("PreviewTimeline", ScrollPattern.Pattern);
                if (!scroll.Current.VerticallyScrollable) throw new InvalidOperationException("Stress list did not expose a scrollable viewport.");
                foreach (double position in new[] { 20d, 55d, 90d, 0d })
                {
                    action = Stopwatch.GetTimestamp();
                    scroll.SetScrollPercent(ScrollPattern.NoScroll, position);
                    Measure("scroll", "PreviewTimeline", null, action);
                    Wait("scroll reached requested position", () => Math.Abs(scroll.Current.VerticalScrollPercent - position) <= 2);
                }

                // Filtering can retain a different selected row. Return to a
                // known snapshot, rather than timing review of an unknown item.
                action = Stopwatch.GetTimestamp();
                search.SetValue("timetable");
                Measure("search", "ResultCount", Results(rows / 4, rows), action);
                action = Stopwatch.GetTimestamp();
                Pattern<InvokePattern>("OpenPreview", InvokePattern.Pattern).Invoke();
                Measure("preview", "ReviewStatus", "7 items", action);
                action = Stopwatch.GetTimestamp();
                Pattern<InvokePattern>("ReviewNext", InvokePattern.Pattern).Invoke();
                Measure("review", "ReviewStatus", "7 items", action);
            }
            finally
            {
                if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
                    throw new InvalidOperationException("Close the synthetic preview manually. No process was force-stopped.");
            }
        }

        foreach (var (phase, timings) in warm.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            timings.Sort();
            double Percentile(double p) => timings[Math.Max(0, (int)Math.Ceiling(p * timings.Count) - 1)];
            Console.WriteLine(FormattableString.Invariant(
                $"STUDIO SUMMARY rows={rows} phase={phase} n={timings.Count} p50_ms={Percentile(0.5):F2} p95_ms={Percentile(0.95):F2}"));
        }
    }
}
