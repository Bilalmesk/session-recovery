using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;

// Proves the four Windows surfaces that no contract can reach, on the desktop-test
// build where they exist: the palette list, the tray, the Ctrl+Alt+S registration
// and the start-at-sign-in entry. The app is launched the way a person launches it,
// with no arguments, and every assertion is made either through UI Automation or
// through the Windows state the app itself writes.
internal static class SurfaceFixtureSmoke
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Bilalmesk.SessionRecovery.Studio53";
    // Alt | Control | No repeat, the same chord DesktopTray registers.
    private const uint ShortcutModifiers = 0x4003;
    private const uint ShortcutKey = 0x53;
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private static readonly string[] Palettes =
    [
        "Default", "Aurora", "Daylight", "Midnight", "Forest", "Ember", "Neon", "Sakura", "Paper",
        "Synthwave", "Voltage", "Frostbite", "Magma", "Aqua", "Solar"
    ];

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint window, int id);

    internal static void Verify(string executable, string directory)
    {
        if (!File.Exists(executable))
            throw new FileNotFoundException("Publish the desktop-test build before the surface fixture.");
        // Start at sign-in refuses to register any copy that is not the installed one,
        // so the fixture has to run the app from the folder the installer uses.
        var installed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Studio 5.3", "SessionRecovery.DesktopTest.exe");
        if (!string.Equals(Path.GetFullPath(installed), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Run the fixture against the installed copy at " + installed + ", which is the only copy allowed to register start at sign-in.");
        if (SignInEntry() is not null)
            throw new InvalidOperationException(
                "The account already carries a start-at-sign-in entry, so the toggle would prove nothing. Use a clean runner.");

        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = directory };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No desktop-test process.");
        try
        {
            void Wait(string check, Func<bool> predicate)
            {
                long start = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(start).TotalSeconds < 30)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException($"The Studio exited with 0x{unchecked((uint)process.ExitCode):X8} during {check}.");
                    try { if (predicate()) return; }
                    catch (ElementNotAvailableException) { /* UIA can race a layout change. */ }
                    Thread.Sleep(50);
                }
                throw new TimeoutException("Surface fixture: " + check);
            }

            Wait("own window", () => { process.Refresh(); return process.MainWindowHandle != 0; });
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            if (window.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong UIA root.");

            AutomationElement? Find(string id) => window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            AutomationElement? FindNamed(string name, ControlType type) => window.FindFirst(TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, name),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, type)));
            bool Visible(string id) => Find(id) is { Current.IsOffscreen: false };
            void Invoke(string id)
            {
                Wait("action " + id, () => Find(id) is { Current.IsEnabled: true });
                var element = Find(id) ?? throw new InvalidOperationException("Missing action " + id);
                if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object scroll))
                    ((ScrollItemPattern)scroll).ScrollIntoView();
                // A rail destination is selected, not invoked; both are a way to reach the page.
                if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object invoke))
                { ((InvokePattern)invoke).Invoke(); return; }
                ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            }

            void Toggle(string id, bool on)
            {
                Wait("option " + id, () => Find(id) is { Current.IsEnabled: true });
                var element = Find(id) ?? throw new InvalidOperationException("Missing option " + id);
                if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object scroll))
                    ((ScrollItemPattern)scroll).ScrollIntoView();
                var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
                for (int attempt = 0; attempt < 3 && (toggle.Current.ToggleState == ToggleState.On) != on; attempt++)
                {
                    toggle.Toggle();
                    Thread.Sleep(80);
                }
                if ((toggle.Current.ToggleState == ToggleState.On) != on)
                    throw new InvalidOperationException("Could not set option " + id);
            }

            void SaveDialog()
            {
                Wait("dialog save", () => FindNamed("Save", ControlType.Button) is { Current.IsEnabled: true });
                var save = FindNamed("Save", ControlType.Button)
                    ?? throw new InvalidOperationException("The dialog offers no Save button.");
                ((InvokePattern)save.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }

            bool HotkeyFree()
            {
                if (!RegisterHotKey(nint.Zero, 0x5A17, ShortcutModifiers, ShortcutKey))
                    return Marshal.GetLastWin32Error() != ErrorHotkeyAlreadyRegistered;
                UnregisterHotKey(nint.Zero, 0x5A17);
                return true;
            }

            Wait("Studio utilities", () => Visible("DesktopNavProtection") && Visible("DesktopNavSettings"));

            // One pass through the protection dialog turns on all three switches the
            // tray, the shortcut and the sign-in entry depend on.
            if (!HotkeyFree())
                throw new InvalidOperationException("Ctrl+Alt+S is already registered before the app started it.");
            Invoke("DesktopNavProtection");
            Wait("protection dialog", () => Find("ProtectionStartup") is not null);
            Toggle("ProtectionStartup", true);
            Toggle("ProtectionTray", true);
            Toggle("CaptureShortcut", true);
            SaveDialog();
            Wait("sign-in entry written", () => SignInEntry() is { } entry &&
                entry.Equals("\"" + Path.GetFullPath(executable) + "\" --sign-in", StringComparison.OrdinalIgnoreCase));
            Wait("shortcut held by the app", () => !HotkeyFree());
            Wait("tray button appears", () => Visible("DesktopTrayHide"));
            Console.WriteLine("PASS tray icon, Ctrl+Alt+S registration and start-at-sign-in entry.");

            // Turning them back off has to leave nothing behind on this account.
            Invoke("DesktopNavProtection");
            Wait("protection dialog again", () => Find("ProtectionStartup") is not null);
            Toggle("ProtectionStartup", false);
            Toggle("ProtectionTray", false);
            Toggle("CaptureShortcut", false);
            SaveDialog();
            Wait("sign-in entry removed", () => SignInEntry() is null);
            Wait("shortcut released", HotkeyFree);
            Wait("tray button gone", () => !Visible("DesktopTrayHide"));
            Console.WriteLine("PASS the three switches turn back off and leave no entry and no shortcut.");

            // The palette list is the fourteen themes row: Default plus the fourteen
            // named palettes, and a choice survives a save and reopen.
            Invoke("DesktopNavSettings");
            // The palette lives on the Appearance tab now; open it the way a person does.
            Wait("settings tabs", () => Find("SettingsTabAppearance") is { Current.IsEnabled: true });
            Invoke("SettingsTabAppearance");
            Wait("settings dialog", () => FindNamed("Colour palette", ControlType.ComboBox) is not null);
            var combo = FindNamed("Colour palette", ControlType.ComboBox)!;
            ((ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            Wait("palette list open", () =>
            {
                return Offered().Length >= Palettes.Length;
            });
            AutomationElement[] Offered()
            {
                var inside = combo.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                // A WinUI popup can be its own top-level window; fall back to the desktop
                // tree and keep only the palette names so nothing else is counted.
                var source = inside.Count >= Palettes.Length
                    ? inside.Cast<AutomationElement>()
                    : AutomationElement.RootElement.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                      .Cast<AutomationElement>().Where(item => Palettes.Contains(item.Current.Name, StringComparer.Ordinal));
                return source.Where(item => Palettes.Contains(item.Current.Name, StringComparer.Ordinal)).ToArray();
            }
            var offered = Offered().Select(item => item.Current.Name).ToArray();
            var missing = Palettes.Where(name => !offered.Contains(name, StringComparer.Ordinal)).ToArray();
            if (missing.Length != 0)
                throw new InvalidOperationException("The palette list is missing " + string.Join(", ", missing) + ".");
            var aurora = Offered().First(item => item.Current.Name == "Aurora");
            ((SelectionItemPattern)aurora.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            ((ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Collapse();
            SaveDialog();
            Wait("settings dialog closed", () => FindNamed("Colour palette", ControlType.ComboBox) is null);
            Invoke("DesktopNavSettings");
            Wait("settings tabs again", () => Find("SettingsTabAppearance") is { Current.IsEnabled: true });
            Invoke("SettingsTabAppearance");
            Wait("settings dialog reopened", () => FindNamed("Colour palette", ControlType.ComboBox) is not null);
            Wait("Aurora still chosen", () =>
            {
                var again = FindNamed("Colour palette", ControlType.ComboBox)!;
                var selected = ((SelectionPattern)again.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
                return selected.Length == 1 && selected[0].Current.Name == "Aurora";
            });
            SaveDialog();
            Console.WriteLine($"PASS {Palettes.Length - 1} named palettes beyond Default, and the chosen one survives a save.");
        }
        finally
        {
            // The job that takes the pictures leaves the Studio open on purpose, so the
            // artifact shows the window this fixture just drove rather than a blank desktop.
            if (Environment.GetEnvironmentVariable("SR_SURFACE_KEEP_OPEN") != "1")
            {
                try { if (!process.HasExited) process.CloseMainWindow(); } catch (InvalidOperationException) { }
                if (!process.WaitForExit(15000)) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
            }
            else Console.WriteLine("Leaving the Studio open for the screenshot.");
        }
    }

    // Sets the app's own theme with the palette back on Default, because any other
    // palette decides the theme itself and the setting would then change nothing.
    internal static void SetTheme(string executable, string directory, string theme)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("Publish the desktop-test build first.");
        var wanted = theme switch
        {
            "light" => "Light",
            "dark" => "Dark",
            _ => throw new ArgumentException("The theme must be light or dark.")
        };
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = directory };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("No desktop-test process.");
        // Probe: a theme change is the one moment the app may legitimately be busy, and two
        // different failures have landed in this method. Every automation call below is timed and
        // the worst one is printed whether the run passes or throws, so the next failure says
        // whether the window stalled or answered throughout instead of leaving it to be guessed.
        var timings = new List<(string What, double Ms)>();
        T Timed<T>(string what, Func<T> call)
        {
            long at = Stopwatch.GetTimestamp();
            try { return call(); }
            finally { timings.Add((what, Stopwatch.GetElapsedTime(at).TotalMilliseconds)); }
        }
        void TimedCall(string what, Action call) => Timed<object?>(what, () => { call(); return null; });
        void ReportProbe()
        {
            if (timings.Count == 0) return;
            var worst = timings.OrderByDescending(entry => entry.Ms).First();
            Console.WriteLine($"PROBE automation calls {timings.Count}, worst {worst.Ms:N0} ms ({worst.What}), " +
                $"over 500 ms {timings.Where(entry => entry.Ms > 500).Count()}, over 2000 ms {timings.Where(entry => entry.Ms > 2000).Count()}.");
        }
        try
        {
            void Wait(string check, Func<bool> predicate)
            {
                long start = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(start).TotalSeconds < 30)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException($"The Studio exited with 0x{unchecked((uint)process.ExitCode):X8} during {check}.");
                    try { if (predicate()) return; }
                    catch (ElementNotAvailableException) { }
                    Thread.Sleep(50);
                }
                throw new TimeoutException("Surface theme: " + check);
            }

            Wait("own window", () => { process.Refresh(); return process.MainWindowHandle != 0; });
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            if (window.Current.ProcessId != process.Id) throw new InvalidOperationException("Wrong UIA root.");
            AutomationElement? Find(string id) => Timed("find " + id, () => window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id)));
            AutomationElement? FindNamed(string name, ControlType type) => Timed("find " + name, () => window.FindFirst(TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, name),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, type))));
            void Invoke(string id)
            {
                Wait("action " + id, () => Find(id) is { Current.IsEnabled: true });
                var element = Find(id) ?? throw new InvalidOperationException("Missing action " + id);
                // Settings is a rail destination now, and a destination is selected rather than
                // invoked; both are ways of reaching the page.
                if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object invoke))
                { TimedCall("invoke " + id, () => ((InvokePattern)invoke).Invoke()); return; }
                TimedCall("select " + id, () => ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select());
            }

            void ChooseIn(AutomationElement combo, string value)
            {
                var expand = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                if (expand.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expand.Expand();
                AutomationElement[] Items()
                {
                    var items = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
                    var inside = combo.FindAll(TreeScope.Descendants, items);
                    if (inside.Count > 0) return inside.Cast<AutomationElement>().ToArray();
                    // A WinUI combo's popup is not inside the combo in the automation tree. The old
                    // fallback searched the whole desktop for list items, which finds every rail
                    // destination first and can take longer than the wait itself, so a popup that
                    // had simply not been realised yet looked like a combo with no items. The popup
                    // belongs to the app's own process: look there, so each poll is cheap and the
                    // wait is a wait rather than one slow search.
                    var found = new List<AutomationElement>();
                    var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
                    foreach (AutomationElement window in windows)
                        found.AddRange(window.FindAll(TreeScope.Descendants, items).Cast<AutomationElement>());
                    return found.ToArray();
                }
                try { Wait("options for the combo", () => Items().Any(item => item.Current.Name == value)); }
                catch (TimeoutException)
                {
                    // A wait that never finds its item has to say what it did see, or the next
                    // occurrence is another guess about a popup nobody looked at.
                    string seen;
                    try
                    {
                        var names = Items().Select(item => item.Current.Name).ToArray();
                        seen = names.Length == 0 ? "nothing" : $"{names.Length}: " + string.Join(", ", names.Select(name => "\"" + name + "\""));
                    }
                    catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
                    { seen = "an unreadable list (" + ex.GetType().Name + ")"; }
                    throw new TimeoutException($"Surface theme: options for the combo \"{combo.Current.Name}\" wanted \"{value}\", saw {seen}.");
                }
                var target = Items().First(item => item.Current.Name == value);
                TimedCall("select " + value, () => ((SelectionItemPattern)target.GetCurrentPattern(SelectionItemPattern.Pattern)).Select());
                if (expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded) TimedCall("collapse", () => expand.Collapse());
            }
            void Choose(string header, string value)
            {
                Wait("combo " + header, () => FindNamed(header, ControlType.ComboBox) is not null);
                ChooseIn(FindNamed(header, ControlType.ComboBox)!, value);
            }
            void ChooseById(string id, string value)
            {
                Wait("combo " + id, () => Find(id) is not null);
                ChooseIn(Find(id)!, value);
            }

            Wait("Studio utilities", () => Find("DesktopNavSettings") is { Current.IsEnabled: true });
            Invoke("DesktopNavSettings");
            // Settings has tabs now, and the theme lives on Appearance, so the fixture opens that tab
            // the way a person does rather than expecting every control to be on one page.
            Wait("settings tabs", () => Find("SettingsTabAppearance") is { Current.IsEnabled: true });
            Invoke("SettingsTabAppearance");
            Wait("appearance tab", () => FindNamed("Colour palette", ControlType.ComboBox) is not null);
            Choose("Colour palette", "Default");
            ChooseById("SettingsTheme", wanted);
            Wait("dialog save", () => FindNamed("Save", ControlType.Button) is { Current.IsEnabled: true });
            // Diagnostic only. The wait above and the assertion below are unchanged; the theme step
            // died on this line twice, right after the light picture, and the log could not say
            // whether the app had gone or the find had failed. This only names which world it is.
            var save = FindNamed("Save", ControlType.Button);
            if (save is null)
            {
                string windowState;
                try { windowState = $"the window element still answers for pid {window.Current.ProcessId}"; }
                catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
                { windowState = $"the window element is stale ({ex.GetType().Name})"; }
                process.Refresh();
                throw new InvalidOperationException(process.HasExited
                    ? $"Save was gone after the wait found it, and Studio had exited with 0x{unchecked((uint)process.ExitCode):X8}; {windowState}."
                    : $"Save was gone after the wait found it; Studio is still running (pid {process.Id}, handle 0x{process.MainWindowHandle:X}); {windowState}.");
            }
            ((InvokePattern)save.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Wait("settings dialog closed", () => FindNamed("Colour palette", ControlType.ComboBox) is null);
            ReportProbe();
            Console.WriteLine($"PASS app theme set to {wanted} with the palette on Default.");
        }
        catch
        {
            ReportProbe();
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    private static string? SignInEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) as string;
    }
}
