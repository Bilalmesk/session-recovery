using System.Collections.Concurrent;
using System.Text;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;

internal static class SelectedFileSmoke
{
    private const uint GwOwner = 4;

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback action, nint parameter);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder buffer, int capacity);

    internal static void Verify(string executable, string directory)
    {
        // No input arguments or existing profile data. Exercise the actual OS
        // picker with one temporary copy of our published synthetic fixture.
        var scratch = Directory.CreateTempSubdirectory("sr-selected-file-smoke-");
        try
        {
            string valid = Path.Combine(scratch.FullName, "explicit-fictional-snapshot.json");
            string damaged = Path.Combine(scratch.FullName, "explicit-damaged-snapshot.json");
            File.Copy(Path.Combine(directory, "Samples", "session-20261213-161500.json"), valid);
            File.WriteAllText(damaged, "{ synthetic invalid snapshot");
            byte[] expected = Hash(valid);
            byte[] damage = Hash(damaged);
            foreach (bool arabic in new[] { false, true })
                VerifyWindow(executable, directory, valid, damaged, arabic);
            if (!expected.SequenceEqual(Hash(valid)) || !damage.SequenceEqual(Hash(damaged)) ||
                scratch.GetFiles().Length != 2 || scratch.GetDirectories().Length != 0)
                throw new InvalidOperationException("Selected-file review changed its isolated fixtures.");
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    private static void VerifyWindow(string executable, string directory, string valid, string damaged, bool arabic)
    {
        string Language(string en, string ar) => arabic ? ar : en;
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = directory, RedirectStandardError = true
        };
        info.ArgumentList.Add(arabic ? "--preview-ar" : "--preview-en");
        info.ArgumentList.Add("--preview-picker-probe");
        if (arabic) info.ArgumentList.Add("--preview-compact");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No isolated test preview.");
        const string prefix = "SR synthetic file picker: ";
        var phases = new ConcurrentQueue<string>();
        process.ErrorDataReceived += (_, message) =>
        {
            if (message.Data is not { Length: >= 27 and <= 80 } line ||
                !line.StartsWith(prefix, StringComparison.Ordinal) || phases.Count >= 20) return;
            string phase = line[prefix.Length..];
            if (phase is "start" or "constructed" or "awaiting native picker" or "cancelled" or "returned one file" ||
                (phase.StartsWith("failed 0x", StringComparison.Ordinal) && phase.Length == 17 &&
                 phase.AsSpan(9).ToString().All(Uri.IsHexDigit)))
                phases.Enqueue(phase);
        };
        process.BeginErrorReadLine();
        AutomationElement? pendingDialog = null;
        try
        {
            void Wait(string check, Func<bool> predicate)
            {
                long began = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(15))
                {
                    if (process.HasExited) throw new InvalidOperationException("Preview exited during " + check);
                    try { if (predicate()) return; }
                    catch (ElementNotAvailableException) { }
                    Thread.Sleep(40);
                }
                throw new TimeoutException("Selected-file native UI: " + check);
            }

            Wait("owned app window", () => { process.Refresh(); return process.MainWindowHandle != 0; });
            var owner = process.MainWindowHandle;
            var root = AutomationElement.FromHandle(owner);
            if (root.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong preview UIA root.");
            static Condition Id(string id) => new PropertyCondition(AutomationElement.AutomationIdProperty, id);
            AutomationElement? Find(string id) => root.FindFirst(TreeScope.Descendants, Id(id));
            bool Shown(string id) => Find(id) is { Current.IsOffscreen: false };
            bool CanUse(string id) => Find(id) is { Current.IsEnabled: true, Current.IsOffscreen: false };
            void Invoke(AutomationElement element) => ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            void Use(string id) => Invoke(Find(id) ?? throw new InvalidOperationException("Missing test command " + id));

            int ownedWindowCount = 0;
            int ownedCommonDialogs = 0;
            bool captionMatched = false;

            AutomationElement? FindOwnedDialog()
            {
                // Some hosted desktops omit the shell dialog from the root
                // UIA children. Discover handles by HWND ownership first.
                var candidates = new List<nint>();
                int owned = 0;
                EnumWindows((window, _) =>
                {
                    if (window == owner || !IsWindowVisible(window) || GetWindow(window, GwOwner) != owner)
                        return true;
                    owned++;
                    var className = new StringBuilder(64);
                    GetClassName(window, className, className.Capacity);
                    if (className.ToString() == "#32770") candidates.Add(window);
                    return true;
                }, 0);
                ownedWindowCount = owned;
                ownedCommonDialogs = candidates.Count;
                captionMatched = false;
                // Do not act with multiple matches, and verify the filename
                // control and cancel button independently of localization.
                if (candidates.Count != 1) return null;
                var dialog = AutomationElement.FromHandle(candidates[0]);
                captionMatched = dialog.Current.Name == Language("Choose one Session Recovery snapshot",
                    "اختر لقطة واحدة من استعادة الجلسة");
                var field = dialog.FindFirst(TreeScope.Descendants, Id("1148"));
                var cancel = dialog.FindFirst(TreeScope.Descendants, Id("2"));
                return field is not null && cancel is { Current.ControlType: var type } && type == ControlType.Button
                    ? dialog : null;
            }

            void OpenDialog(string action, string? file)
            {
                if (FindOwnedDialog() is not null)
                    throw new InvalidOperationException("A picker was already open before the explicit action.");
                Use(action);
                try
                {
                    Wait("owned native snapshot picker", () => (pendingDialog = FindOwnedDialog()) is not null);
                }
                catch (TimeoutException error)
                {
                    // Counts, phase labels and limited HRESULT only, never a
                    // foreign window, raw dialog caption, or selected path.
                    throw new TimeoutException($"{error.Message}; phases={string.Join(",", phases)}; " +
                        $"owned={ownedWindowCount}; owned common dialogs={ownedCommonDialogs}; " +
                        $"custom caption matched={captionMatched}.", error);
                }
                var dialog = pendingDialog ?? throw new InvalidOperationException("No exact owned picker.");
                if (file is null)
                {
                    Invoke(dialog.FindFirst(TreeScope.Descendants, Id("2"))
                        ?? throw new InvalidOperationException("Missing Cancel on owned picker."));
                    Wait("cancelled native picker", () => FindOwnedDialog() is null);
                    pendingDialog = null;
                    return;
                }

                var field = dialog.FindFirst(TreeScope.Descendants, Id("1148"))
                    ?? throw new InvalidOperationException("Missing known filename field on owned picker.");
                if (!field.TryGetCurrentPattern(ValuePattern.Pattern, out object value))
                {
                    field = field.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
                        ?? throw new InvalidOperationException("Missing filename edit control.");
                    value = field.GetCurrentPattern(ValuePattern.Pattern);
                }
                ((ValuePattern)value).SetValue(file);
                var commit = dialog.FindFirst(TreeScope.Descendants,
                    new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.NameProperty, Language("Open for review", "فتح للمراجعة"))))
                    ?? throw new InvalidOperationException("Missing review commit button on owned picker.");
                Invoke(commit);
                Wait("native picker returned its explicit selection", () => FindOwnedDialog() is null);
                pendingDialog = null;
            }

            Wait("Home file action, latest sample ready", () => CanUse("HomeOpenSnapshotFile") && CanUse("HomeInspectLatest"));
            OpenDialog("HomeOpenSnapshotFile", null);
            Wait("Home focus preserved after picker cancellation", () => Shown("RecoveryHomeTitle") &&
                Find("HomeOpenSnapshotFile")?.Current.HasKeyboardFocus == true);
            OpenDialog("HomeOpenSnapshotFile", valid);
            Wait("local file from Home reaches the existing overview", () =>
                Find("ReviewStatus")?.Current.Name == Language("7 items", "7 من العناصر") &&
                Find("ReviewTrust")?.Current.Name.Contains(Language("Source unconfirmed", "المصدر غير مؤكد")) == true &&
                CanUse("ReviewNext") && !Shown("PreviewTimeline"));
            var browser = (TogglePattern)(Find("ReviewIncludeBrowsers")?.GetCurrentPattern(TogglePattern.Pattern)
                ?? throw new InvalidOperationException("Missing browser option."));
            if (browser.Current.ToggleState != ToggleState.On) throw new InvalidOperationException("Unexpected initial option.");
            browser.Toggle();
            Use("ReviewNext");
            Wait("browser excluded in no-launch file review", () =>
                Find("ReviewStatus")?.Current.Name == Language("6 items", "6 من العناصر") &&
                Shown("NoRestore") && !Shown("ReviewNext"));
            Use("ReviewBack");
            Wait("back to the same local file preview", () => CanUse("ReviewNext"));
            Use("ReviewBack");
            Wait("Home focus restored after closing ephemeral file", () =>
                Find("HomeOpenSnapshotFile")?.Current.HasKeyboardFocus == true && !Shown("ReviewTitle"));

            Use("HomeOpenStudio");
            Wait("sample timeline not replaced by local file", () => CanUse("StudioOpenSnapshotFile") &&
                Find("ResultCount")?.Current.Name == Language("Showing 4 of 4", "عرض 4 من 4"));
            OpenDialog("StudioOpenSnapshotFile", damaged);
            Wait("damaged local file leaves sample timeline intact and retries possible", () =>
                Find("StudioOpenFileStatus")?.Current.Name.Contains(Language("could not be validated", "تعذّر التحقق")) == true &&
                Find("StudioOpenSnapshotFile")?.Current.HasKeyboardFocus == true && Shown("PreviewTimeline") &&
                !Shown("ReviewTitle"));
            Console.WriteLine("PASS native single-file picker cancel, preview, scoped review, back/focus and damaged isolated file (" +
                Language("en", "ar compact") + ").");
        }
        finally
        {
            if (pendingDialog is { } dialog)
            {
                try
                {
                    if (dialog.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "2")) is { } cancel)
                        ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                }
                catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException) { }
            }
            if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000)))
                throw new InvalidOperationException("Close the isolated preview manually. No process was force-stopped.");
        }
    }
}
