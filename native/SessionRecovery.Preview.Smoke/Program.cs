using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Automation;

// The harness can only start the sibling synthetic preview, never the installed app.
// Use UIA ValuePattern rather than system-wide keyboard injection.
var directory = Path.Combine(AppContext.BaseDirectory, "preview");
var exe = Path.Combine(directory, "SessionRecovery.Preview.exe");
if (!File.Exists(exe)) throw new FileNotFoundException("Publish the preview into the smoke folder first.");
var samples = Path.Combine(directory, "Samples");
string Fingerprints() => string.Join(";", Directory.EnumerateFiles(samples).Order().Select(file =>
    Path.GetFileName(file) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));
var before = Fingerprints();
foreach (bool arabic in new[] { false, true })
{
    var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = directory };
    info.ArgumentList.Add(arabic ? "--preview-ar" : "--preview-en");
    if (arabic)
    {
        info.ArgumentList.Add("--preview-stress");
        info.ArgumentList.Add("--preview-paused");
    }
    long start = Stopwatch.GetTimestamp();
    using var process = Process.Start(info) ?? throw new InvalidOperationException("No preview process.");
    try
    {
        void Eventually(string check, Func<bool> test)
        {
            long began = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(began).TotalSeconds < 15)
            {
                if (process.HasExited) throw new InvalidOperationException("The preview exited during " + check);
                try { if (test()) return; }
                catch (ElementNotAvailableException) { /* UIA can race a layout change. */ }
                Thread.Sleep(40);
            }
            throw new TimeoutException(check);
        }

        Eventually("preview window", () => { process.Refresh(); return process.MainWindowHandle != 0; });
        var window = AutomationElement.FromHandle(process.MainWindowHandle);
        if (window.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong UIA root.");
        AutomationElement? Find(string id) =>
            window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        void ExpectCount(string label) => Eventually("results: " + label, () => Find("ResultCount")?.Current.Name == label);
        string count = arabic ? "عرض 2000 من 2000" : "Showing 4 of 4";
        ExpectCount(count);
        Eventually("first selection", () => Find("SnapshotDetails")?.Current.Name.Contains(arabic ? "المتصفحات" : "Browsers") == true);
        Console.WriteLine($"PASS preview readiness ({(arabic ? "ar stress" : "en")}), {Stopwatch.GetElapsedTime(start).TotalMilliseconds:N0} ms including UIA polling");
        var search = Find("TimelineFilter") ?? throw new InvalidOperationException("Missing search field.");
        if (!search.Current.IsKeyboardFocusable || Find("PreviewTimeline") is null)
            throw new InvalidOperationException("Timeline or keyboard-accessible search unavailable.");
        var value = (ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern);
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
        if (Find("ReviewNext") is { Current.IsOffscreen: false })
            throw new InvalidOperationException("Review stage exposed a forward action.");
        Invoke("ReviewBack");
        Eventually("back to preview", () =>
            Find("ReviewStatus")?.Current.Name == (arabic ? "7 من العناصر" : "7 items"));
        Invoke("ReviewBack");
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
        Eventually("focus returned to preview button", () => Find("OpenPreview")?.Current.HasKeyboardFocus == true);
        Console.WriteLine("PASS timeline, preview, explicit choices, read-only review and back focus");
        value = (ValuePattern)(Find("TimelineFilter")?.GetCurrentPattern(ValuePattern.Pattern)
            ?? throw new InvalidOperationException("Missing timeline search on return."));
        value.SetValue("20261211");
        ExpectCount(arabic ? "عرض 500 من 2000" : "Showing 1 of 4");
        Invoke("OpenPreview");
        Eventually("unreadable snapshot does not advance", () =>
            Find("ReviewStatus")?.Current.Name == (arabic
                ? "محتوى هذه اللقطة غير متاح للمراجعة."
                : "This snapshot’s contents are not available for review.") &&
            Find("ReviewNext") is null or { Current.IsOffscreen: true });
        Console.WriteLine("PASS unavailable capture has no review action");
    }
    finally
    {
        if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
            throw new InvalidOperationException("Close the preview manually. No process was force-stopped.");
    }
}
if (before != Fingerprints()) throw new InvalidOperationException("The preview changed sample files.");
Console.WriteLine("PASS sample files unchanged");
