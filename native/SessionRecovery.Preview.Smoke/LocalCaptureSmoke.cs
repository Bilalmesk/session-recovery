using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Automation;

internal static class LocalCaptureSmoke
{
    private static bool IsIntegrationMerge()
    {
        static string? Get(string key) => Environment.GetEnvironmentVariable(key);
        return Get("GITHUB_HEAD_REF") == "codex/native-recovery-integration" &&
             Get("GITHUB_BASE_REF") == "main" && Get("GITHUB_JOB") == "integration" &&
             Get("GITHUB_WORKFLOW_REF") == "Bilalmesk/session-recovery/.github/workflows/native-integration.yml@" + Get("GITHUB_REF") &&
             Get("GITHUB_REF") == $"refs/pull/{Get("SR_NATIVE_CAPTURE_PR")}/merge" &&
             Get("GITHUB_SHA") == Get("SR_NATIVE_CAPTURE_HEAD");
    }

    private static bool OnDisposableRunner() =>
        OperatingSystem.IsWindows() && Environment.UserInteractive &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Process.GetCurrentProcess().SessionId != 0 &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows" &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RUNNER_TEMP")) &&
        string.Equals(Environment.GetEnvironmentVariable("GITHUB_REPOSITORY"), "Bilalmesk/session-recovery",
            StringComparison.OrdinalIgnoreCase) &&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") == "pull_request" &&
        (IsIntegrationMerge() || (Environment.GetEnvironmentVariable("GITHUB_REF") == "refs/pull/15/merge" &&
        Environment.GetEnvironmentVariable("GITHUB_BASE_REF") == "bilalmesk/native-preview-ci" &&
        Environment.GetEnvironmentVariable("GITHUB_HEAD_REF") == "bilalmesk/native-recovery-parity" &&
        Environment.GetEnvironmentVariable("SR_NATIVE_CAPTURE_PR") == "15")) &&
        System.Text.RegularExpressions.Regex.IsMatch(Environment.GetEnvironmentVariable("SR_NATIVE_CAPTURE_HEAD") ?? "",
            @"\A[0-9a-f]{40}\z");

    internal static void OpenFixtureWindow()
    {
        if (!OnDisposableRunner()) throw new InvalidOperationException("This fixture requires disposable hosted Windows.");
        CaptureFixtureDiagnostics.Stage(Console.WriteLine, CaptureFixtureDiagnostics.ChildStage.Entry);
        var thread = new Thread(() =>
        {
            CaptureFixtureDiagnostics.Stage(Console.WriteLine, CaptureFixtureDiagnostics.ChildStage.Sta);
            var application = new System.Windows.Application();
            var window = new System.Windows.Window
            {
                Title = "SNAPSHOT-TEST-CAPTION-NOT-CAPTURED",
                Width = 420,
                Height = 160,
                Content = "A dedicated Session Recovery capture fixture."
            };
            window.SourceInitialized += (_, _) => CaptureFixtureDiagnostics.Stage(Console.WriteLine,
                CaptureFixtureDiagnostics.ChildStage.SourceInitialized);
            window.ContentRendered += OnFirstRender;
            void OnFirstRender(object? sender, EventArgs args)
            {
                window.ContentRendered -= OnFirstRender;
                CaptureFixtureDiagnostics.Stage(Console.WriteLine, CaptureFixtureDiagnostics.ChildStage.ContentRendered);
            }
            application.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    internal static void Verify(string appExe, string directory)
    {
        if (!OnDisposableRunner()) throw new InvalidOperationException("Capture smoke requires disposable hosted Windows.");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string profile = Path.Combine(local, "Bilalmesk", "Session Recovery Preview Data");
        string legacy = Path.Combine(local, "SessionRecovery");
        string installed = Path.Combine(local, "Bilalmesk", "Session Recovery Preview");
        if (Found(profile) || Found(legacy) || Found(installed))
            throw new InvalidOperationException("Capture smoke needs a clean account; no existing data was touched.");
        string harness = Path.Combine(AppContext.BaseDirectory, "SessionRecovery.Preview.Smoke.exe");
        if (!string.Equals(Environment.ProcessPath, harness, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Launch the exact smoke apphost to run the capture fixture.");
        using var fixture = Start(harness, AppContext.BaseDirectory, "--local-capture-owned-window");
        try
        {
            try { Wait(fixture, "sole owned fixture window", () => Window(fixture) != 0); }
            catch (TimeoutException)
            {
                CaptureFixtureDiagnostics.Report(() => SampleOwnedFixtureWindows(fixture), Console.WriteLine);
                throw;
            }
            string folder = Path.Combine(profile, "Local Captures");
            DriveApp(appExe, directory, Path.GetFileName(harness), folder, before: 0, arabic: false);
            DriveApp(appExe, directory, Path.GetFileName(harness), folder, before: 1, arabic: true);
            if (Found(legacy) || Found(installed) || Directory.GetFileSystemEntries(profile).Length != 1)
                throw new InvalidOperationException("Side-by-side capture wrote outside its own local history.");
        }
        finally { Close(fixture); }
        Console.WriteLine("PASS capture and restore review: EN and AR save two protected fixtures and no launch requests.");
        Console.WriteLine("No actual restore launch was requested by this hosted capture fixture.");
    }

    private static void DriveApp(string exe, string directory, string fixtureName, string folder, int before, bool arabic)
    {
        using var app = Start(exe, directory, arabic ? "--preview-ar" : "--preview-en",
            arabic ? "--preview-compact" : "--preview-wide");
        try
        {
            Wait(app, "main preview window", () => Window(app) != 0);
            var root = AutomationElement.FromHandle(app.MainWindowHandle);
            if (root.Current.ProcessId != app.Id) throw new InvalidOperationException("Wrong UIA scope.");
            AutomationElement? Find(string id) =>
                root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            void Invoke(string id) => ((InvokePattern)(Find(id)?.GetCurrentPattern(InvokePattern.Pattern)
                ?? throw new InvalidOperationException("Missing control: " + id))).Invoke();
            bool Says(string label) => Find("LocalCaptureStatus")?.Current.Name.Contains(label) == true;
            Wait(app, "capture navigation", () => Find("CaptureDestination")?.Current.IsEnabled == true);
            var nav = Find("CaptureDestination")!;
            if (nav.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object selection))
                ((SelectionItemPattern)selection).Select();
            else Invoke("CaptureDestination");
            Wait(app, "path-free local history", () => Says(arabic ? "تبقى هذه" : "No local captures yet"));
            int Published() => Directory.Exists(folder) ? Directory.GetFiles(folder, "capture-*.srse").Length : 0;
            if (Published() != before) throw new InvalidOperationException("History read changed the capture store.");

            void OpenChoices()
            {
                Invoke("LocalCaptureStart");
                Wait(app, "explicit project consent", () => Says(arabic ? "اختر العناصر" : "Choose the items"));
                if (Find("LocalCaptureSave")?.Current.IsEnabled != false)
                    throw new InvalidOperationException("Discovery selected items without consent.");
                if (Published() != before) throw new InvalidOperationException("Inspecting wrote a record.");
            }

            OpenChoices();
            Invoke("LocalCaptureCancel");
            Wait(app, "cancel notice", () => Says(arabic ? "أُلغي" : "Capture cancelled."));
            if (Published() != before) throw new InvalidOperationException("Cancel wrote a record.");

            OpenChoices();
            SelectionItemPattern? fixtureItem = null;
            Wait(app, "owned fixture row", () =>
            {
                var choices = Find("LocalCaptureChoices");
                if (choices is null) return false;
                foreach (AutomationElement item in choices.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    if (!item.Current.Name.Contains(fixtureName, StringComparison.OrdinalIgnoreCase)) continue;
                    for (var target = item; target is not null && !target.Equals(choices);
                        target = TreeWalker.ControlViewWalker.GetParent(target))
                        if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object row))
                        {
                            fixtureItem = (SelectionItemPattern)row;
                            return true;
                        }
                }
                return false;
            });
            fixtureItem!.Select();
            Wait(app, "save enabled only after selection", () =>
                Find("LocalCaptureSave")?.Current.IsEnabled == true && Says(arabic ? "العناصر المحددة:" : "Selected:"));
            Invoke("LocalCaptureSave");
            Wait(app, "saved exact one app", () =>
                Says(arabic ? "تم حفظ اللقطة · التطبيقات: 1 · المجلدات: 0" : "Capture saved · Apps: 1 · Folders: 0"));
            Wait(app, "history lists the selected counts", () => Find("LocalCaptureHistory")?.FindAll(
                TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                .Any(x => x.Current.Name.Contains(arabic ? "التطبيقات: 1 · المجلدات: 0" : "Apps: 1 · Folders: 0")) == true);
            if (Published() != before + 1 ||
                Directory.GetFiles(folder, "capture-*.srse").Any(file =>
                    !File.ReadAllBytes(file).AsSpan().StartsWith("SRSE\r\n\u001a\n"u8)) ||
                Directory.GetFiles(folder, "*.part").Length != 0)
                throw new InvalidOperationException("Capture did not publish one complete protected record.");

            Wait(app, "capture history available", () => Find("LocalCaptureOpenRestore") is not null);
            if (Find("LocalCaptureOpenRestore")?.Current.IsEnabled != false)
                throw new InvalidOperationException("No local capture was explicitly selected.");
            SelectByName("LocalCaptureHistory", arabic ? "التطبيقات: 1 · المجلدات: 0" : "Apps: 1 · Folders: 0");
            Wait(app, "selected protected history entry enables only review", () =>
                Find("LocalCaptureOpenRestore")?.Current.IsEnabled == true);
            Invoke("LocalCaptureOpenRestore");
            bool RestoreSays(string label) => Find("LocalRestoreStatus")?.Current.Name.Contains(label) == true;
            Wait(app, "restore selection starts empty", () => RestoreSays(arabic ? "لم يُحدد أي" : "Nothing is selected."));
            if (Find("LocalRestoreNext")?.Current.IsEnabled != false ||
                Find("LocalRestoreOpen")?.Current.IsEnabled == true)
                throw new InvalidOperationException("An empty selection exposed consent or launch.");
            var back = Find("LocalRestoreBack") ?? throw new InvalidOperationException("No restore back action.");
            var next = Find("LocalRestoreNext") ?? throw new InvalidOperationException("No restore review action.");
            if (back.Current.IsOffscreen || next.Current.IsOffscreen || back.Current.BoundingRectangle.IsEmpty ||
                next.Current.BoundingRectangle.IsEmpty ||
                (back.Current.BoundingRectangle.Left > next.Current.BoundingRectangle.Left) != arabic)
                throw new InvalidOperationException("Restore actions are clipped or use the wrong reading direction.");
            back.SetFocus();
            OwnedPreviewKeyboard.PostEscape(app.MainWindowHandle, app.Id);
            Wait(app, "Escape returns to capture history", () => Find("LocalCaptureOpenRestore")?.Current.IsEnabled == true &&
                Find("LocalRestoreBack")?.Current.IsOffscreen != false);
            Invoke("LocalCaptureOpenRestore");
            Wait(app, "second restore selection starts empty", () => RestoreSays(arabic ? "لم يُحدد أي" : "Nothing is selected."));
            SelectByName("LocalRestoreChoices", fixtureName);
            Wait(app, "selected restore entry permits review only", () => Find("LocalRestoreNext")?.Current.IsEnabled == true);
            Invoke("LocalRestoreNext");
            using var account = WindowsIdentity.GetCurrent();
            bool elevated = new WindowsPrincipal(account).IsInRole(WindowsBuiltInRole.Administrator);
            if (elevated)
            {
                Wait(app, "elevated runner refuses restore review", () =>
                    RestoreSays(arabic ? "تعذّر التحقق" : "could not be verified.") &&
                    Find("LocalRestoreOpen")?.Current.IsEnabled != true);
                Console.WriteLine($"PASS elevation refused before restore consent ({(arabic ? "AR" : "EN")}).");
            }
            else
            {
                Wait(app, "exact confirmation appears", () => Find("LocalRestoreConsentCheck")?.Current.IsOffscreen == false);
                var consent = (TogglePattern)Find("LocalRestoreConsentCheck")!.GetCurrentPattern(TogglePattern.Pattern);
                Wait(app, "safe default focus in restore confirmation", () =>
                    Find("LocalRestoreBack")?.Current.HasKeyboardFocus == true);
                if (consent.Current.ToggleState != ToggleState.Off || Find("LocalRestoreOpen")?.Current.IsEnabled != false ||
                    Find("LocalRestoreExactItems")?.Current.IsOffscreen != false)
                    throw new InvalidOperationException("Restore confirmation opened without checking the exact selection.");
                Invoke("LocalRestoreBack");
                Wait(app, "cancelling exact review returns to choices", () => RestoreSays(arabic ? "أُلغيت المراجعة" : "Review cancelled."));
            }
            if (Found(Path.Combine(Path.GetDirectoryName(folder)!, "Restore Requests")) || Published() != before + 1)
                throw new InvalidOperationException("Review or cancellation wrote a restore request.");

            void SelectByName(string listId, string itemLabel)
            {
                SelectionItemPattern? rowPattern = null;
                Wait(app, "select synthetic review row", () =>
                {
                    if (Find(listId) is not { } list) return false;
                    foreach (AutomationElement item in list.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                    {
                        if (!item.Current.Name.Contains(itemLabel, StringComparison.OrdinalIgnoreCase)) continue;
                        for (var target = item; target is not null && !target.Equals(list);
                            target = TreeWalker.ControlViewWalker.GetParent(target))
                            if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object row))
                            { rowPattern = (SelectionItemPattern)row; return true; }
                    }
                    return false;
                });
                rowPattern!.Select();
            }
        }
        finally { Close(app); }
    }

    private static bool Found(string name) => Directory.Exists(name) || File.Exists(name);
    private static nint Window(Process process) { process.Refresh(); return process.MainWindowHandle; }

    private static Process Start(string exe, string dir, params string[] args)
    {
        var info = new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = false };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start the owned capture fixture.");
    }

    private static void Wait(Process process, string phase, Func<bool> condition)
    {
        long started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20))
        {
            if (process.HasExited) throw new InvalidOperationException("Fixture exited during " + phase);
            try { if (condition()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(35);
        }
        throw new TimeoutException("Capture smoke: " + phase);
    }

    // Only this smoke process's freshly launched fixture, after the unchanged
    // readiness check fails. Do not query titles, paths, UIA, or other windows.
    private static CaptureFixtureDiagnostics.Counts? SampleOwnedFixtureWindows(Process fixture)
    {
        const uint GwOwner = 4;
        fixture.Refresh();
        if (fixture.HasExited) return null;
        var counts = CaptureFixtureDiagnostics.Observe((uint)fixture.Id,
            fixture.Threads.Cast<ProcessThread>().Select(thread => (uint)thread.Id),
            (thread, visit) => _ = EnumThreadWindows(thread, (window, _) => visit(window), 0),
            window =>
            {
                uint thread = GetWindowThreadProcessId(window, out uint process);
                return (process, thread);
            },
            IsWindowVisible, window => GetWindow(window, GwOwner) == 0);
        return fixture.HasExited ? null : counts;
    }

    private delegate bool VisitThreadWindow(nint window, nint parameter);
    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint thread, VisitThreadWindow callback, nint parameter);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    private static void Close(Process process)
    {
        if (process.HasExited) return;
        process.CloseMainWindow();
        if (!process.WaitForExit(3000) && !process.HasExited)
        {
            process.Kill();
            process.WaitForExit(3000);
        }
    }
}
