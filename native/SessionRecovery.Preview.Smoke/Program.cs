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
    if (arabic) info.ArgumentList.Add("--preview-stress");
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
    }
    finally
    {
        if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
            throw new InvalidOperationException("Close the preview manually. No process was force-stopped.");
    }
}
if (before != Fingerprints()) throw new InvalidOperationException("The preview changed sample files.");
Console.WriteLine("PASS sample files unchanged");
