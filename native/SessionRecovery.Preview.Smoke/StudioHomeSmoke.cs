using System.Diagnostics;
using System.Windows.Automation;

internal static class StudioHomeSmoke
{
    internal static void Verify(string executable, string directory)
    {
        // The real default app entry point for both languages, not a startup
        // shortcut into timeline. All searches and reviews use bundled samples.
        foreach (bool arabic in new[] { false, true })
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = directory
            };
            info.Environment["SR_SYNTHETIC_HOME_RENDER_PROBE"] = "1";
            info.ArgumentList.Add(arabic ? "--preview-ar" : "--preview-en");
            if (arabic) info.ArgumentList.Add("--preview-compact");
            long launch = Stopwatch.GetTimestamp();
            using var process = Process.Start(info) ?? throw new InvalidOperationException("No sample preview process.");
            try
            {
                void Wait(string check, Func<bool> predicate)
                {
                    long start = Stopwatch.GetTimestamp();
                    while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(15))
                    {
                        if (process.HasExited)
                            throw new InvalidOperationException($"Default Home exited with 0x{unchecked((uint)process.ExitCode):X8} during {check}.");
                        try { if (predicate()) return; }
                        catch (ElementNotAvailableException) { }
                        Thread.Sleep(40);
                    }
                    throw new TimeoutException("Default Home: " + check);
                }

                Wait("owned window", () => { process.Refresh(); return process.MainWindowHandle != 0; });
                var window = AutomationElement.FromHandle(process.MainWindowHandle);
                if (window.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong UIA process.");
                AutomationElement? Find(string id) => window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                bool Visible(string id) => Find(id) is { Current.IsOffscreen: false };
                bool Actionable(string id) => Find(id) is { Current.IsEnabled: true, Current.IsKeyboardFocusable: true };
                void Invoke(string id) => ((InvokePattern)(Find(id)?.GetCurrentPattern(InvokePattern.Pattern)
                    ?? throw new InvalidOperationException("Missing Home action " + id))).Invoke();
                void RevealAction(string id)
                {
                    Wait("interactive action " + id, () => Actionable(id));
                    var element = Find(id) ?? throw new InvalidOperationException("Missing action " + id);
                    if (!Visible(id))
                    {
                        if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object pattern))
                            ((ScrollItemPattern)pattern).ScrollIntoView();
                        else element.SetFocus();
                    }
                    Wait("action in viewport " + id, () => Visible(id));
                }
                string Showing(int count) => arabic ? $"عرض {count} من 4" : $"Showing {count} of 4";

                Wait("overview and truthful synthetic count", () =>
                    Visible("RecoveryHomeTitle") &&
                    Find("HomeSampleCount")?.Current.Name.EndsWith(": 4", StringComparison.Ordinal) == true &&
                    Find("HomeLatestStatus") is { } marker &&
                    marker.Current.HelpText.StartsWith("Synthetic render verified ", StringComparison.Ordinal) &&
                    Actionable("HomeInspectLatest") &&
                    !Visible("PreviewTimeline"));
                Wait("Studio destination keeps its full accessible name", () =>
                    Find("StudioDestination")?.Current.Name == (arabic ? "استوديو الاستعادة" : "Recovery Studio"));
                Console.WriteLine($"PASS useful default Home ({(arabic ? "ar compact" : "en")}): {Stopwatch.GetElapsedTime(launch).TotalMilliseconds:N0} ms including UIA and pixel probe.");
                var themeBefore = Find("WorkspaceAppearance")?.Current.Name;
                Invoke("WorkspaceAppearance");
                Wait("accessible appearance label updates", () =>
                    Find("WorkspaceAppearance") is { Current.Name.Length: > 0 } next && next.Current.Name != themeBefore);
                Invoke("WorkspaceAppearance");
                Invoke("WorkspaceAppearance");

                Invoke("HomeOpenStudio");
                Wait("actual timeline with focused search", () =>
                    Find("ResultCount")?.Current.Name == Showing(4) &&
                    Find("TimelineFilter")?.Current.HasKeyboardFocus == true);
                var search = (ValuePattern)(Find("TimelineFilter")?.GetCurrentPattern(ValuePattern.Pattern)
                    ?? throw new InvalidOperationException("Missing Studio search."));
                search.SetValue("Notebook");
                Wait("search binds the known warning fixture", () => Find("ResultCount")?.Current.Name == Showing(1) &&
                    Find("SnapshotDetails")?.Current.Name.Contains(arabic ? "التنبيهات" : "Warnings") == true);
                var homeNav = (SelectionItemPattern)(Find("HomeDestination")?.GetCurrentPattern(SelectionItemPattern.Pattern)
                    ?? throw new InvalidOperationException("Missing native Home destination."));
                homeNav.Select();
                Wait("navigated back to Home", () => Visible("RecoveryHomeTitle") && Actionable("HomeInspectLatest"));

                RevealAction("HomeInspectLatest");
                Invoke("HomeInspectLatest");
                Wait("latest readable sample, independent of saved search", () =>
                    Find("ReviewStatus")?.Current.Name == (arabic ? "7 من العناصر" : "7 items") &&
                    Actionable("ReviewNext") && !Visible("RecoveryHomeTitle") &&
                    Find("ReviewBack")?.Current.Name == (arabic ? "العودة إلى النظرة العامة" : "Back to overview"));
                Invoke("ReviewNext");
                Wait("no-execution review", () => Visible("ReviewTitle") && Visible("NoRestore") &&
                    !Visible("ReviewNext"));
                Invoke("ReviewBack");
                Wait("back to exact preview", () => Actionable("ReviewNext"));
                Invoke("ReviewBack");
                bool HomeSelected() =>
                    Find("HomeDestination")?.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern) == true &&
                    ((SelectionItemPattern)pattern).Current.IsSelected;
                try
                {
                    Wait("back to Home and original action focus", () => HomeSelected() &&
                        Visible("HomeInspectLatest") && Find("HomeInspectLatest")?.Current.HasKeyboardFocus == true);
                }
                catch (TimeoutException ex)
                {
                    var target = Find("HomeInspectLatest");
                    throw new TimeoutException($"{ex.Message}: home selected={HomeSelected()}, " +
                        $"inspect visible={target?.Current.IsOffscreen == false}, inspect focused={target?.Current.HasKeyboardFocus == true}, " +
                        $"review visible={Visible("ReviewTitle")}.", ex);
                }
                Invoke("HomeOpenStudio");
                Wait("retained filter and exact warning selection after the home jump", () =>
                    Find("ResultCount")?.Current.Name == Showing(1) &&
                    Find("SnapshotDetails")?.Current.Name.Contains(arabic ? "التنبيهات" : "Warnings") == true);

                Console.WriteLine($"PASS default Recovery overview, genuine navigation/review and retained Studio filter ({(arabic ? "ar compact" : "en")}).");
            }
            finally
            {
                if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
                    throw new InvalidOperationException("Close the preview manually. No process was force-stopped.");
            }
        }
    }
}
