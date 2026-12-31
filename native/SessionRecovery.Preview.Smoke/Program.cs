using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Automation;

if (args.Length == 0 && Path.GetFileName(Environment.ProcessPath) is "SRDesktopFixture.exe" or "SRUndoFixture.exe")
{
    HostedFinishSmoke.RunDesktopFixture();
    return;
}

if (LocalCaptureLaunchSmoke.IsFixtureExecutable)
{
    LocalCaptureLaunchSmoke.OpenOwnedWindow(args);
    return;
}

if (args is ["--desktop-wizard", var setupId, "checked" or "unchecked"])
{
    try { HostedFinishSmoke.Drive(int.Parse(setupId), false, args[2] == "checked", desktop: true); }
    catch (Exception ex) { Console.WriteLine($"W01 {ex.GetType().Name} {new StackTrace(ex, true).GetFrame(0)?.GetFileLineNumber()}"); Environment.ExitCode = 1; }
    return;
}
if (args is ["--desktop-home", var desktopId])
{
    try { HostedFinishSmoke.VerifyHome(int.Parse(desktopId), desktop: true); }
    catch (Exception ex) { Console.WriteLine($"W02 {ex.GetType().Name} {new StackTrace(ex, true).GetFrames().FirstOrDefault(frame => frame.GetMethod()?.Name == "ReviewReport")?.GetFileLineNumber() ?? 0}"); Environment.ExitCode = 1; }
    return;
}

if (args is ["--hosted-wizard", var wizardId, "en" or "ar", "checked" or "unchecked"])
{
    HostedFinishSmoke.Drive(int.Parse(wizardId), args[2] == "ar", args[3] == "checked");
    return;
}
if (args is ["--hosted-launched-home", var appId])
{
    HostedFinishSmoke.VerifyHome(int.Parse(appId));
    return;
}

// Only bundled samples, or the same exact preview just installed on the approved disposable runner.
// Use UIA ValuePattern rather than system-wide keyboard injection.
if (args is ["--local-capture-owned-window"])
{
    LocalCaptureSmoke.OpenFixtureWindow();
    return;
}
bool localCaptureFixture = args is ["--local-capture-fixture"];
bool localCaptureLaunchFixture = args is ["--local-capture-launch-fixture"];
bool ownedLayoutFixture = args is ["--owned-layout-fixture"];
bool selectedFileFixture = args is ["--selected-file-fixture"];
bool fromDisposableInstaller = args is ["--hosted-installed-preview"];
// The Windows-surface fixture runs the app from the folder the installer uses, because
// start at sign-in refuses to register any other copy, so it takes that path explicitly.
if (args is ["--surface-fixture", var surfaceExecutable] && Path.IsPathFullyQualified(surfaceExecutable))
{
    SurfaceFixtureSmoke.Verify(surfaceExecutable, Path.GetDirectoryName(surfaceExecutable)!);
    return;
}
// Proves storage health and quarantine on Windows, in the desktop-test build.
if (args is ["--quarantine-fixture", var quarantineExecutable] && Path.IsPathFullyQualified(quarantineExecutable))
{
    QuarantineFixtureSmoke.Verify(quarantineExecutable, Path.GetDirectoryName(quarantineExecutable)!);
    return;
}
// Hosts one window for the window-identity fixture, so the capture sees an app other
// than this process.
if (args is ["--window-identity-host", "dirty" or "clean" or "title" or "blocked"])
{
    WindowIdentityFixtureSmoke.Host(args[1]);
    return;
}
// Prints the app's real windows for a design review, in English and in Arabic.
if (args is ["--ui-surfaces", var uiExecutable, var uiOutput] && Path.IsPathFullyQualified(uiExecutable) &&
    Path.IsPathFullyQualified(uiOutput))
{
    UiSurfacesSmoke.Verify(uiExecutable, Path.GetDirectoryName(uiExecutable)!, uiOutput);
    return;
}
// Hosts the window the checkpoint-signal fixture churns.
if (args is ["--checkpoint-signal-host"])
{
    CheckpointSignalFixtureSmoke.Host();
    return;
}
// Proves that a desktop transition produces one checkpoint and that meaningless title
// churn produces none, on Windows.
if (args is ["--checkpoint-signal"])
{
    CheckpointSignalFixtureSmoke.Verify();
    return;
}
// Proves per-window identity and unsaved-work evidence, including a window that never
// answers, on Windows.
if (args is ["--window-identity"])
{
    WindowIdentityFixtureSmoke.Verify();
    return;
}
// Sets Studio's own theme, leaving the app open for the picture under that theme.
if (args is ["--surface-theme", var themedExecutable, "light" or "dark"] && Path.IsPathFullyQualified(themedExecutable))
{
    SurfaceFixtureSmoke.SetTheme(themedExecutable, Path.GetDirectoryName(themedExecutable)!, args[2]);
    return;
}
var directory = fromDisposableInstaller ? HostedInstallScope.Require() : Path.Combine(AppContext.BaseDirectory, "preview");
int benchRows = args switch
{
    ["--studio-bench" or "--studio-common-bench", "2000"] => 2000,
    ["--studio-bench" or "--studio-common-bench", "10000"] => 10000,
    _ => 0
};
string? docsImageDirectory = args switch
{
    [] => null,
    _ when benchRows != 0 || fromDisposableInstaller || selectedFileFixture || ownedLayoutFixture || localCaptureFixture || localCaptureLaunchFixture => null,
    ["--doc-images", var path] when Path.IsPathFullyQualified(path) && Directory.Exists(path) &&
        !Directory.EnumerateFileSystemEntries(path).Any() => path,
    _ => throw new ArgumentException("Documentation images require a new, empty absolute output folder.")
};
var exe = Path.Combine(directory, "SessionRecovery.Preview.exe");
if (!File.Exists(exe)) throw new FileNotFoundException("Publish the preview into the smoke folder first.");
var samples = Path.Combine(directory, "Samples");
string Fingerprints() => string.Join(";", Directory.EnumerateFiles(samples).Order().Select(file =>
    Path.GetFileName(file) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));
var before = Fingerprints();
if (localCaptureLaunchFixture)
{
    LocalCaptureLaunchSmoke.Verify(exe, directory);
    if (before != Fingerprints()) throw new InvalidOperationException("Native restore changed bundled samples.");
    return;
}
if (localCaptureFixture)
{
    LocalCaptureSmoke.Verify(exe, directory);
    if (before != Fingerprints()) throw new InvalidOperationException("Local capture changed bundled samples.");
    return;
}
if (ownedLayoutFixture)
{
    OwnedLayoutSmoke.Verify(exe, directory);
    if (before != Fingerprints()) throw new InvalidOperationException("Own-window test changed the published sample files.");
    return;
}
if (selectedFileFixture)
{
    SelectedFileSmoke.Verify(exe, directory);
    if (before != Fingerprints()) throw new InvalidOperationException("Selected-file test changed published sample files.");
    return;
}
if (fromDisposableInstaller)
{
    StudioHomeSmoke.Verify(exe, directory);
    if (before != Fingerprints()) throw new InvalidOperationException("Installed preview changed its bundled samples.");
    Console.WriteLine("PASS installed app default launch, preview/review, clean exit and unchanged samples.");
    return;
}
if (benchRows != 0)
{
    StudioBenchmark.Run(exe, directory, benchRows, args[0] == "--studio-common-bench");
    if (before != Fingerprints()) throw new InvalidOperationException("The benchmark changed sample files.");
    return;
}
foreach (bool arabic in new[] { false, true })
{
    var info = new ProcessStartInfo(exe)
    {
        UseShellExecute = false,
        WorkingDirectory = directory,
        RedirectStandardError = true
    };
    info.ArgumentList.Add(arabic ? "--preview-ar" : "--preview-en");
    info.ArgumentList.Add("--preview-render-probe");
    if (!arabic && docsImageDirectory is null) info.ArgumentList.Add("--preview-wide");
    if (!arabic && docsImageDirectory is not null)
    {
        info.ArgumentList.Add("--preview-doc-images");
        info.Environment["SR_SYNTHETIC_DOC_IMAGES"] = docsImageDirectory;
    }
    if (arabic)
    {
        info.ArgumentList.Add("--preview-stress");
        info.ArgumentList.Add("--preview-compact");
        info.ArgumentList.Add("--preview-paused");
    }
    long start = Stopwatch.GetTimestamp();
    using var process = Process.Start(info) ?? throw new InvalidOperationException("No preview process.");
    var startup = new ConcurrentQueue<string>();
    process.ErrorDataReceived += (_, item) =>
    {
        // No raw host, system or UI text is kept. The preview writes only fixed
        // phase labels, types, HRESULTs and method names under this prefix.
        if (item.Data is { Length: > 0 and <= 256 } text &&
            text.StartsWith("SR synthetic startup: ", StringComparison.Ordinal) &&
            text.All(ch => ch is >= ' ' and <= '~') && startup.Count < 32)
            startup.Enqueue(text);
    };
    process.BeginErrorReadLine();
    string Trace() => string.Join("; ", startup);
    try
    {
        void Eventually(string check, Func<bool> test)
        {
            long began = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(began).TotalSeconds < 15)
            {
                if (process.HasExited)
                {
                    process.WaitForExit(); // flush the filtered asynchronous stderr reader
                    throw new InvalidOperationException(
                        $"The preview exited with 0x{unchecked((uint)process.ExitCode):X8} during {check}. {Trace()}");
                }
                try { if (test()) return; }
                catch (ElementNotAvailableException) { /* UIA can race a layout change. */ }
                Thread.Sleep(40);
            }
            throw new TimeoutException($"{check}. {Trace()}");
        }

        Eventually("preview window", () => { process.Refresh(); return process.MainWindowHandle != 0; });
        var window = AutomationElement.FromHandle(process.MainWindowHandle);
        if (window.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong UIA root.");
        AutomationElement? Find(string id) =>
            window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        void ExpectCount(string label) => Eventually("results: " + label, () => Find("ResultCount")?.Current.Name == label);
        void ExpectRendered(string id)
        {
            try
            {
                Eventually("nonblank sample surface: " + id, () =>
                {
                    var element = Find(id);
                    return element is not null && !element.Current.IsOffscreen && !element.Current.BoundingRectangle.IsEmpty &&
                        element.Current.HelpText.StartsWith("Synthetic render verified ", StringComparison.Ordinal);
                });
            }
            catch (TimeoutException ex)
            {
                var element = Find(id);
                if (element is null) throw;
                var bounds = element.Current.BoundingRectangle;
                var report = element.Current.HelpText;
                string state = report.StartsWith("Synthetic render verified ", StringComparison.Ordinal) ? "nonblank" :
                    report == "Synthetic render unavailable" ? "unavailable" : "not reported";
                throw new TimeoutException($"{ex.Message} App-owned UIA marker offscreen={element.Current.IsOffscreen}; bounds={bounds.Width:N0}x{bounds.Height:N0}; render={state}.");
            }
        }
        if (!arabic && docsImageDirectory is not null)
        {
            Eventually("real default Aurora overview", () =>
                Find("RecoveryHomeTitle") is { Current.IsOffscreen: false } &&
                Find("HomeLatestStatus")?.Current.HelpText.StartsWith("Synthetic render verified ", StringComparison.Ordinal) == true);
            ExpectDocImage("home.png");
            Invoke("HomeOpenStudio");
        }
        string count = arabic ? "عرض 2000 من 2000" : "Showing 4 of 4";
        ExpectCount(count);
        ExpectRendered("ResultCount");
        if (arabic)
            Eventually("compact window", () => window.Current.BoundingRectangle is { Width: >= 800 and <= 920, Height: >= 580 and <= 690 });
        Eventually("first selection", () => Find("SnapshotDetails")?.Current.Name.Contains(arabic ? "المتصفحات" : "Browsers") == true);
        Eventually("Recovery Studio identity and status filter", () =>
            Find("StudioIdentity") is { Current.IsOffscreen: false } &&
            Find("TimelineOverview") is { Current.IsOffscreen: false } &&
            Find("TimelineStatusFilter") is { Current.IsKeyboardFocusable: true });
        Eventually("wide detail rail or compact detail below the list", () =>
        {
            var list = Find("PreviewTimeline");
            var detail = Find("SnapshotDetails");
            if (list is null || detail is null) return false;
            var listRect = list.Current.BoundingRectangle;
            var detailRect = detail.Current.BoundingRectangle;
            return arabic ? listRect.Bottom <= detailRect.Top : listRect.Right <= detailRect.Left;
        });
        Console.WriteLine($"PASS preview readiness ({(arabic ? "ar stress" : "en")}), {Stopwatch.GetElapsedTime(start).TotalMilliseconds:N0} ms including UIA polling");
        var search = Find("TimelineFilter") ?? throw new InvalidOperationException("Missing search field.");
        if (!search.Current.IsKeyboardFocusable || Find("PreviewTimeline") is null)
            throw new InvalidOperationException("Timeline or keyboard-accessible search unavailable.");
        var value = (ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern);
        void ExpectDocImage(string filename)
        {
            if (arabic || docsImageDirectory is null) return;
            Eventually("native documentation image: " + filename, () =>
            {
                string path = Path.Combine(docsImageDirectory, filename);
                if (!File.Exists(path)) return false;
                FileStream input;
                try { input = File.OpenRead(path); }
                catch (IOException) { return false; } // the exact app writer may still own the short write
                using (input)
                {
                    Span<byte> header = stackalloc byte[24];
                    input.ReadExactly(header);
                    if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                        !header[12..16].SequenceEqual("IHDR"u8) || input.Length < 4096 ||
                        BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) is < 800 or > 1600 ||
                        BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) is < 500 or > 1200)
                        throw new InvalidDataException("Invalid synthetic documentation PNG: " + filename);
                }
                Console.WriteLine("PASS native documentation image: " + filename);
                return true;
            });
        }
        // In hosted docs mode the first image must be ready with all four
        // fixtures and the real wide details rail before search changes it.
        ExpectDocImage("timeline.png");
        value.SetValue("not present");
        ExpectCount(arabic ? "لا توجد نتائج. جرّب بحثًا آخر." : "No matches. Try another search.");
        Eventually("details clear", () => Find("SnapshotDetails") is null or { Current.IsOffscreen: true });
        value.SetValue("timetable");
        value.SetValue("2026-12-13");
        value.SetValue("Notebook");
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
        Eventually("latest filter wins", () => Find("SnapshotDetails")?.Current.Name.Contains(arabic ? "التنبيهات" : "Warnings") == true);
        value.SetValue("");
        ExpectCount(count);
        Console.WriteLine("PASS no matches, rapid successive edits, restored list");
        value.SetValue("timetable");
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
        if (arabic)
            Eventually("pause banner is readable", () =>
                Find("SamplePauseStatus")?.Current.Name.Contains("متوقف مؤقتًا") == true);
        void Invoke(string id) => ((InvokePattern)(Find(id)?.GetCurrentPattern(InvokePattern.Pattern)
            ?? throw new InvalidOperationException("Missing button " + id))).Invoke();
        Invoke("OpenPreview");
        Eventually("preview targets", () =>
            Find("ReviewStatus")?.Current.Name == (arabic ? "7 من العناصر" : "7 items"));
        Eventually("mirrored review header", () =>
        {
            var back = Find("ReviewBack");
            var title = Find("ReviewTitle");
            return back is not null && title is not null && !back.Current.IsOffscreen && !title.Current.IsOffscreen &&
                (arabic ? back.Current.BoundingRectangle.Left > title.Current.BoundingRectangle.Left
                        : back.Current.BoundingRectangle.Left < title.Current.BoundingRectangle.Left);
        });
        var browsers = (TogglePattern)(Find("ReviewIncludeBrowsers")?.GetCurrentPattern(TogglePattern.Pattern)
            ?? throw new InvalidOperationException("Missing browser choice."));
        if (browsers.Current.ToggleState != ToggleState.On)
            throw new InvalidOperationException("Browser choice should start checked.");
        browsers.Toggle();
        Invoke("ReviewNext");
        Eventually("restore review with browser items excluded", () =>
            Find("ReviewTitle")?.Current.Name == (arabic ? "مراجعة الاستعادة" : "Restore review") &&
            Find("ReviewStatus")?.Current.Name == (arabic ? "6 من العناصر" : "6 items") &&
            Find("NoRestore")?.Current.Name.Contains(arabic ? "لن تُفتح" : "No files, apps or links") == true);
        ExpectRendered("ReviewStatus");
        ExpectDocImage("restore-review.png");
        if (Find("ReviewNext") is { Current.IsOffscreen: false })
            throw new InvalidOperationException("Review stage exposed a forward action.");
        void Escape()
        {
            Eventually("review Back has focus before Escape", () => Find("ReviewBack")?.Current.HasKeyboardFocus == true);
            OwnedPreviewKeyboard.PostEscape(process.MainWindowHandle, process.Id);
        }
        Escape();
        Eventually("Escape returns to preview", () =>
            Find("ReviewStatus")?.Current.Name == (arabic ? "7 من العناصر" : "7 items"));
        Escape();
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
        Eventually("focus returned to preview button", () => Find("OpenPreview")?.Current.HasKeyboardFocus == true);
        Console.WriteLine("PASS rendered timeline and read-only review, mirror layout, Escape and restored focus");
        value = (ValuePattern)(Find("TimelineFilter")?.GetCurrentPattern(ValuePattern.Pattern)
            ?? throw new InvalidOperationException("Missing timeline search on return."));
        value.SetValue("20261211");
        // The old and new selections intentionally have the same result count.
        // Wait for the actual damaged row and its actionable Preview button.
        Eventually("new query selects the damaged fixture", () =>
            Find("SnapshotDetails")?.Current.Name == (arabic ? "لم يتم تغيير الملف الأصلي." : "The original file was not changed.") &&
            Find("OpenPreview")?.Current.IsEnabled == true);
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
        Invoke("OpenPreview");
        Eventually("unreadable snapshot does not advance", () =>
            Find("ReviewStatus")?.Current.Name == (arabic
                ? "محتوى هذه اللقطة غير متاح للمراجعة."
                : "This snapshot’s contents are not available for review.") &&
            Find("ReviewNext") is null or { Current.IsOffscreen: true });
        Console.WriteLine("PASS unavailable capture has no review action");
        Invoke("ReviewBack");
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
    }
    finally
    {
        if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
            throw new InvalidOperationException("Close the preview manually. No process was force-stopped.");
    }
}
if (docsImageDirectory is null) StudioHomeSmoke.Verify(exe, directory);
if (before != Fingerprints()) throw new InvalidOperationException("The preview changed sample files.");
Console.WriteLine("PASS sample files unchanged");
