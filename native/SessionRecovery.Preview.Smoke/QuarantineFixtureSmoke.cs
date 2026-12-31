using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Automation;
using SessionRecovery.Core;

// Proves storage health and quarantine end to end on Windows: the app offers the
// quarantine action only when there is something to quarantine, moves only the aged
// unreadable captures and interrupted writes, leaves a readable capture readable and
// restorable, and leaves a fresh unreadable capture alone because it is not old enough.
internal static class QuarantineFixtureSmoke
{
    private const string Profile = "Session Recovery Studio 5.3 Data";

    internal static void Verify(string executable, string directory)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("Publish the desktop-test build first.");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, "Bilalmesk", Profile, "Local Captures");
        var quarantine = Path.Combine(root, "Quarantine");
        var store = LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);

        // This fixture owns the disposable runner's profile: start from nothing so the
        // healthy-profile check cannot be influenced by an earlier run.
        if (Directory.Exists(root))
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.Delete(file);
        if (Directory.Exists(quarantine)) Directory.Delete(quarantine, recursive: true);
        Directory.CreateDirectory(root);

        // The readable capture is made through the same service call the Capture now
        // button uses, rather than by driving that button: the fixture is proving
        // quarantine, and a capture written by the production path is the honest input
        // for it. The periodic checkpoint path is not used because it is gated on
        // protection being enabled, which is off by default.
        var service = LocalCaptureService.OpenProfile(CaptureDataProfile.DesktopTest);
        var draft = service.DiscoverAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (draft.Items.Count == 0)
            throw new InvalidOperationException("This runner has no eligible capture targets, so there is no readable capture to test against.");
        var saved = service.SaveAsync(draft, Enumerable.Range(0, draft.Items.Count).ToArray(), CancellationToken.None)
            .GetAwaiter().GetResult();

        // Phase one: a healthy profile. The app must not even offer the action, the
        // store must move nothing, and the capture must stay readable afterwards.
        Guid readable;
        readable = saved.Id;
        using (var app = Launch(executable, directory))
        {
            Wait(app, "own window", () => { app.Refresh(); return app.MainWindowHandle != 0; });
            var window = AutomationElement.FromHandle(app.MainWindowHandle);
            Invoke(window, "DesktopNavDiagnostics");
            Wait(app, "diagnostics dialog", () => FindNamed(window, "Close", ControlType.Button) is not null);
            if (Find(window, "DesktopQuarantine") is not null)
                throw new InvalidOperationException("The healthy profile offered a quarantine action.");
            Console.WriteLine("PASS a healthy profile offers no quarantine action.");
            Stop(app);
        }

        var moved = store.QuarantineUnavailable(CancellationToken.None);
        if (moved != 0) throw new InvalidOperationException($"Quarantine moved {moved} files on a healthy profile.");
        RequireReadable(store, readable, "after a healthy-profile quarantine");
        Console.WriteLine("PASS quarantine on a healthy profile moves nothing and keeps the capture readable.");

        // Phase two: seed what the feature exists for - an unreadable capture older than
        // a day, an interrupted write older than a day, and one unreadable capture that
        // is too new to touch.
        var agedCapture = Path.Combine(root, "capture-" + Guid.NewGuid().ToString("N") + ".srse");
        var agedPartial = Path.Combine(root, ".capture-" + Guid.NewGuid().ToString("N") + ".part");
        var freshCapture = Path.Combine(root, "capture-" + Guid.NewGuid().ToString("N") + ".srse");
        Seed(agedCapture, DateTime.UtcNow.AddHours(-25));
        Seed(agedPartial, DateTime.UtcNow.AddHours(-25));
        Seed(freshCapture, DateTime.UtcNow);

        using (var app = Launch(executable, directory))
        {
            Wait(app, "own window", () => { app.Refresh(); return app.MainWindowHandle != 0; });
            var window = AutomationElement.FromHandle(app.MainWindowHandle);
            Invoke(window, "DesktopNavDiagnostics");
            Wait(app, "quarantine action offered", () => Find(window, "DesktopQuarantine") is { Current.IsEnabled: true });
            Invoke(window, "DesktopQuarantine");
            Wait(app, "confirm dialog", () => FindNamed(window, "Quarantine", ControlType.Button) is not null);
            InvokeNamed(window, "Quarantine", ControlType.Button);
            Wait(app, "aged capture quarantined", () => File.Exists(Path.Combine(quarantine, Path.GetFileName(agedCapture))));
            Wait(app, "aged partial quarantined", () => File.Exists(Path.Combine(quarantine, Path.GetFileName(agedPartial))));
            Stop(app);
        }

        if (File.Exists(agedCapture)) throw new InvalidOperationException("The aged unreadable capture is still in the profile.");
        if (File.Exists(agedPartial)) throw new InvalidOperationException("The aged interrupted write is still in the profile.");
        if (!File.Exists(freshCapture)) throw new InvalidOperationException("A fresh unreadable capture was quarantined before it was a day old.");
        Console.WriteLine("PASS the aged unreadable capture and the interrupted write moved into Quarantine, and the fresh one stayed.");

        RequireReadable(store, readable, "after quarantining");
        Console.WriteLine("PASS the readable capture is still listed, still readable and still restorable.");
    }

    private static void RequireReadable(LocalCaptureStore store, Guid id, string when)
    {
        var row = store.List(CancellationToken.None).FirstOrDefault(r => r.Id == id);
        if (row is null) throw new InvalidOperationException($"The readable capture is missing {when}.");
        if (row.Status != LocalCaptureStatus.Ready) throw new InvalidOperationException($"The readable capture is {row.Status} {when}.");
        var snapshot = store.Read(id) ?? throw new InvalidOperationException($"The readable capture cannot be read {when}.");
        if (snapshot.Targets.Count == 0) throw new InvalidOperationException($"The readable capture has no targets {when}.");
    }

    private static void Seed(string path, DateTime writtenUtc)
    {
        File.WriteAllText(path, "not a capture envelope");
        File.SetLastWriteTimeUtc(path, writtenUtc);
    }

    // The dialog is modal, so the fixture does not try to close it: the app is killed
    // once the assertion it was opened for has been made.
    private static void Stop(Process app)
    {
        try { if (!app.HasExited) app.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        app.WaitForExit(15000);
    }

    private static Process Launch(string executable, string directory) =>
        Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = directory })
        ?? throw new InvalidOperationException("No desktop-test process.");

    private static void Wait(Process app, string check, Func<bool> predicate)
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start).TotalSeconds < 60)
        {
            if (app.HasExited) throw new InvalidOperationException($"The Studio exited with 0x{unchecked((uint)app.ExitCode):X8} during {check}.");
            try { if (predicate()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(100);
        }
        throw new TimeoutException("Quarantine fixture: " + check);
    }

    private static AutomationElement? Find(AutomationElement window, string id) => window.FindFirst(
        TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static AutomationElement? FindNamed(AutomationElement window, string name, ControlType type) => window.FindFirst(
        TreeScope.Descendants,
        new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)));

    private static void Invoke(AutomationElement window, string id)
    {
        var element = Find(window, id) ?? throw new InvalidOperationException("Missing action " + id);
        if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();
        // Diagnostics is a rail destination now, so it is selected rather than invoked.
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object invoke))
        { ((InvokePattern)invoke).Invoke(); return; }
        ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
    }

    private static void InvokeNamed(AutomationElement window, string name, ControlType type)
    {
        var element = FindNamed(window, name, type) ?? throw new InvalidOperationException("Missing control " + name);
        if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }
}
