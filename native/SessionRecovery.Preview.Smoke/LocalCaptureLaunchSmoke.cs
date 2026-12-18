using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

internal static class LocalCaptureLaunchSmoke
{
    private const string FixtureExe = "SROwnedCaptureApp.exe";
    private const string FixtureCaption = "SR owned restore fixture";
    private const string FixtureFolder = "SR-Owned-Capture-Folder";
    private const string FixtureRootVariable = "SR_NATIVE_CAPTURE_FIXTURE_ROOT";
    private const string ProofMarker = "synthetic-scope.txt";
    private const string HarnessExe = "SessionRecovery.Preview.Smoke.exe";
    private static readonly StringComparison WindowsPath = StringComparison.OrdinalIgnoreCase;

    internal static bool IsFixtureExecutable =>
        string.Equals(Path.GetFileName(Environment.ProcessPath), FixtureExe, WindowsPath);

    private static string RequireDisposableStandardUser()
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name);
        string? head = Env("SR_NATIVE_CAPTURE_HEAD");
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive || !Environment.Is64BitProcess ||
            Process.GetCurrentProcess().SessionId == 0 ||
            Env("SR_NATIVE_CAPTURE_LAB") != "1" || Env("SR_NATIVE_CAPTURE_PR") != "15" ||
            head is null || !Regex.IsMatch(head, "\\A[0-9a-f]{40}\\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("This test requires the verified disposable Windows #15 capture laboratory.");
        if (Env("GITHUB_ACTIONS") is not null &&
            (Env("GITHUB_ACTIONS") != "true" || Env("RUNNER_ENVIRONMENT") != "github-hosted" ||
             Env("GITHUB_REPOSITORY") != "Bilalmesk/session-recovery" || Env("GITHUB_EVENT_NAME") != "pull_request" ||
             Env("GITHUB_REF") != "refs/pull/15/merge" || Env("GITHUB_HEAD_REF") != "bilalmesk/native-recovery-parity" ||
             Env("GITHUB_BASE_REF") != "bilalmesk/native-preview-ci"))
            throw new InvalidOperationException("This is not Session Recovery's own reviewed PR fixture.");
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Positive restore requires a standard-user desktop. No request was made.");
        return head;
    }

    internal static void OpenOwnedWindow(string[] args)
    {
        string head = RequireDisposableStandardUser();
        string? root = Environment.GetEnvironmentVariable(FixtureRootVariable);
        if (args.Length != 0 || root is null || !TrustedFixtureRoot(root) ||
            !string.Equals(Environment.ProcessPath, Path.Combine(root, FixtureExe), WindowsPath) ||
            File.ReadAllText(Path.Combine(root, ProofMarker)) != head)
            throw new InvalidOperationException("Only the generated no-argument fixture app may start.");
        var thread = new Thread(() =>
        {
            var application = new System.Windows.Application();
            application.Run(new System.Windows.Window
            {
                Title = FixtureCaption, Width = 420, Height = 160,
                Content = "Synthetic recovery test. No user files are open."
            });
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    internal static void Verify(string appExe, string directory)
    {
        string head = RequireDisposableStandardUser();
        string smoke = Path.Combine(AppContext.BaseDirectory, HarnessExe);
        if (!string.Equals(Environment.ProcessPath, smoke, WindowsPath) ||
            !string.Equals(directory, Path.Combine(AppContext.BaseDirectory, "preview"), WindowsPath) ||
            !string.Equals(appExe, Path.Combine(directory, "SessionRecovery.Preview.exe"), WindowsPath))
            throw new InvalidOperationException("Use the exact standalone smoke apphost and its adjacent preview payload.");

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string profile = Path.Combine(local, "Bilalmesk", "Session Recovery Preview Data");
        string legacy = Path.Combine(local, "SessionRecovery");
        string installed = Path.Combine(local, "Bilalmesk", "Session Recovery Preview");
        if (Exists(profile) || Exists(legacy) || Exists(installed) || !OrdinaryFixedPath(local))
            throw new InvalidOperationException("This test must start on a clean disposable profile; existing data was not touched.");

        RequireNoCabinets();
        string root = Directory.CreateTempSubdirectory("sr-capture-launch-").FullName;
        if (!TrustedFixtureRoot(root))
            throw new InvalidOperationException("Synthetic fixture root must be a new ordinary fixed-drive directory.");
        string fixture = Path.Combine(root, FixtureExe);
        string explorerFolder = Path.Combine(root, FixtureFolder);
        string captureDir = Path.Combine(profile, "Local Captures");
        string journal = Path.Combine(profile, "Restore Requests");
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process? original = null, app = null;
        nint seedExplorer = 0;
        bool keepExplorerFixture = false;
        try
        {
            var assembly = typeof(LocalCaptureLaunchSmoke).Assembly;
            string stem = assembly.GetName().Name ?? throw new InvalidOperationException("Smoke assembly has no name.");
            File.Copy(smoke, fixture);
            foreach (string ext in new[] { ".dll", ".deps.json", ".runtimeconfig.json" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, stem + ext), Path.Combine(root, stem + ext));
            File.WriteAllText(Path.Combine(root, ProofMarker), head);
            Directory.CreateDirectory(explorerFolder);

            original = Start(fixture, root, root);
            Wait("visible owned unprivileged application", () => FixtureWindow(original!, fixture) != 0, original);
            int originalPid = original.Id;

            // Fail before launching the folder seed if any cabinet exists,
            // even a hidden one or one owned outside the primary shell.
            RequireNoCabinets();
            keepExplorerFixture = true; // Leave an unverified seed untouched.
            using (Start(explorer, root, null, explorerFolder)) { }
            Wait("one new cabinet reports the owned synthetic folder", () =>
                (seedExplorer = OnlyFixtureCabinet(explorerFolder, explorer)) != 0);

            app = Start(appExe, directory, root, "--preview-en", "--preview-wide");
            Wait("native preview window", () => MainWindow(app!) != 0, app);
            var ui = AutomationElement.FromHandle(MainWindow(app));
            if (ui.Current.ProcessId != app.Id) throw new InvalidOperationException("Preview window is outside the owned process.");
            AutomationElement? Find(string id) => ui.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            AutomationElement Control(string id) => Find(id) ?? throw new InvalidOperationException("Missing control " + id);
            bool Enabled(string id) => Find(id) is { Current.IsEnabled: true, Current.IsOffscreen: false };
            void Invoke(string id) => ((InvokePattern)Control(id).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            bool Says(string id, string phrase) => Find(id)?.Current.Name.Contains(phrase, StringComparison.Ordinal) == true;
            void UiWait(string phase, Func<bool> condition) => Wait(phase, condition, app);
            string[] Captures() => Directory.Exists(captureDir) ? Directory.GetFiles(captureDir, "capture-*.srse") : [];
            void NoRestoreYet()
            {
                if (Exists(journal) || OwnedApps(fixture).Length != 0 || CabinetWindows().Length != 0)
                    throw new InvalidOperationException("Recent review/consent opened a synthetic target before confirmation.");
            }

            UiWait("Capture navigation", () => Enabled("CaptureDestination"));
            if (Control("CaptureDestination").TryGetCurrentPattern(SelectionItemPattern.Pattern, out object selection))
                ((SelectionItemPattern)selection).Select();
            else Invoke("CaptureDestination");
            UiWait("empty local history", () => Says("LocalCaptureStatus", "No local captures yet"));
            Invoke("LocalCaptureStart");
            UiWait("capture starts with empty selection", () => Says("LocalCaptureStatus", "Choose the items"));
            if (Enabled("LocalCaptureSave") || Captures().Length != 0)
                throw new InvalidOperationException("Inspection selected or saved a target without permission.");

            SelectionItemPattern Row(string listId, string label, bool exact = true)
            {
                SelectionItemPattern? found = null;
                UiWait("unique owned row in " + listId, () =>
                {
                    if (Find(listId) is not { } list) return false;
                    var matches = Descendants(list).Where(item =>
                    {
                        string name = item.Current.Name;
                        return exact
                            ? string.Equals(name, label, WindowsPath) ||
                              (listId == "LocalCaptureChoices" && name.StartsWith(label + ". ", WindowsPath))
                            : name.Contains(label, StringComparison.Ordinal);
                    }).Select(item => SelectionAncestor(item, list)).OfType<AutomationElement>()
                      .GroupBy(item => string.Join(",", item.GetRuntimeId())).Select(group => group.First()).ToArray();
                    if (matches.Length != 1) return false;
                    found = (SelectionItemPattern)matches.Single().GetCurrentPattern(SelectionItemPattern.Pattern);
                    return true;
                });
                return found!;
            }

            Row("LocalCaptureChoices", FixtureExe).Select();
            Row("LocalCaptureChoices", FixtureFolder).AddToSelection();
            UiWait("two explicit selected targets", () => Says("LocalCaptureStatus", "Selected: 2") && Enabled("LocalCaptureSave"));
            Invoke("LocalCaptureSave");
            UiWait("production saved an app and a folder", () => Says("LocalCaptureStatus", "Capture saved · Apps: 1 · Folders: 1"));
            string capture = Captures().Single();
            byte[] source = File.ReadAllBytes(capture);
            if (!source.AsSpan().StartsWith("SRSE\r\n\u001a\n"u8) || Directory.GetFiles(captureDir, "*.part").Length != 0)
                throw new InvalidOperationException("Expected one complete protected capture, not raw or staged data.");
            byte[] digest = SHA256.HashData(source);

            CloseOwnedProcess(original);
            original.Dispose();
            original = null;
            // Never close a foreign or stale Explorer HWND. Reconfirm the synthetic location.
            if (OnlyFixtureCabinet(explorerFolder, explorer) != seedExplorer ||
                !PostMessage(seedExplorer, 0x0010, 0, 0))
                throw new InvalidOperationException("Could not close the exact originally opened synthetic Explorer window.");
            Wait("the original owned Explorer window is gone", () => CabinetWindows().Length == 0);
            seedExplorer = 0;
            keepExplorerFixture = false;

            void RequestOnly(string exactPath, string excludedPath, Action verifyNoDispatch)
            {
                UiWait("restore starts empty", () => Says("LocalRestoreStatus", "Nothing is selected."));
                if (Enabled("LocalRestoreNext") || Enabled("LocalRestoreOpen"))
                    throw new InvalidOperationException("An empty restore scope offered an operation.");
                _ = Row("LocalRestoreChoices", excludedPath);
                Row("LocalRestoreChoices", exactPath).Select();
                UiWait("only one exact restore target is selected", () =>
                    Says("LocalRestoreStatus", "Selected: 1") && Enabled("LocalRestoreNext"));
                Invoke("LocalRestoreNext");
                UiWait("native review offered consent without dispatch", () =>
                    Enabled("LocalRestoreConsentCheck") && Find("LocalRestoreExactItems") is { Current.IsOffscreen: false });
                var exactItems = Descendants(Control("LocalRestoreExactItems")).Select(node => node.Current.Name).ToArray();
                if (!exactItems.Contains(exactPath, StringComparer.OrdinalIgnoreCase) ||
                    exactItems.Any(name => name.Contains(Path.GetFileName(excludedPath), WindowsPath)))
                    throw new InvalidOperationException("The exact review differs from the one approved synthetic target.");
                var consent = (TogglePattern)Control("LocalRestoreConsentCheck").GetCurrentPattern(TogglePattern.Pattern);
                if (consent.Current.ToggleState != ToggleState.Off || Enabled("LocalRestoreOpen"))
                    throw new InvalidOperationException("The exact target could open without explicit consent.");
                verifyNoDispatch();
                consent.Toggle();
                UiWait("consent enables explicit open but does not launch", () =>
                    consent.Current.ToggleState == ToggleState.On && Enabled("LocalRestoreOpen"));
                verifyNoDispatch();
                Invoke("LocalRestoreOpen");
                UiWait("core acknowledged one native request and finished", () =>
                    Says("LocalRestoreStatus", "Windows acknowledged 1 requests.") && Says("LocalRestoreBack", "Done"));
            }

            NoRestoreYet();
            if (Enabled("LocalCaptureOpenRestore")) throw new InvalidOperationException("One capture was implicitly selected.");
            Row("LocalCaptureHistory", "Apps: 1 · Folders: 1", exact: false).Select();
            UiWait("the explicit history selection enables only review", () => Enabled("LocalCaptureOpenRestore"));
            Invoke("LocalCaptureOpenRestore");
            // App-only first: the folder must stay closed.
            RequestOnly(fixture, explorerFolder, NoRestoreYet);
            int restoredPid = 0;
            Wait("Windows created exactly one new fixture window", () =>
            {
                var pids = OwnedApps(fixture);
                if (pids.Length != 1 || pids[0] == originalPid) return false;
                using var restored = Process.GetProcessById(pids.Single());
                if (FixtureWindow(restored, fixture) == 0) return false;
                restoredPid = restored.Id;
                return true;
            }, app);
            if (CabinetWindows().Length != 0)
                throw new InvalidOperationException("An unselected Explorer folder was reopened.");

            Guid id = Guid.ParseExact(Path.GetFileNameWithoutExtension(capture)["capture-".Length..], "N");
            var appTarget = new CaptureFixtureRestoreReceipts.Expected(CaptureFixtureRestoreReceipts.Kind.Application);
            var appReceipt = CaptureFixtureRestoreReceipts.Verify(journal, id, digest, appTarget).Single();
            if (Captures().Length != 1 || !source.SequenceEqual(File.ReadAllBytes(capture)) || Exists(legacy) || Exists(installed))
                throw new InvalidOperationException("The app request must preserve the exact original capture and other stores.");

            using (var restored = Process.GetProcessById(restoredPid))
            {
                if (FixtureWindow(restored, fixture) == 0)
                    throw new InvalidOperationException("Only the exact restored synthetic application may be closed.");
                CloseOwnedProcess(restored);
            }

            void NoFolderDispatchYet()
            {
                // A clean cabinet baseline prevents a background tab under
                // an existing visible HWND from passing as the folder effect.
                if (OwnedApps(fixture).Length != 0 || CabinetWindows().Length != 0 ||
                    CaptureFixtureRestoreReceipts.Verify(journal, id, digest, appTarget).Single() != appReceipt)
                    throw new InvalidOperationException("The folder proof requires no pre-existing cabinet, app, or folder receipt.");
            }

            NoFolderDispatchYet();
            Invoke("LocalRestoreBack"); // Done returns to history, not to a previous consent.
            UiWait("history returns before the folder review", () => Find("LocalCaptureHistory") is { Current.IsOffscreen: false });
            Row("LocalCaptureHistory", "Apps: 1 · Folders: 1", exact: false).Select();
            UiWait("the same explicit history row permits a new review", () => Enabled("LocalCaptureOpenRestore"));
            Invoke("LocalCaptureOpenRestore");
            // The proof is a location, not a separate Explorer process. Do
            // not close its cabinet or remove its fixture directory afterwards.
            keepExplorerFixture = true;
            RequestOnly(explorerFolder, fixture, NoFolderDispatchYet);
            Wait("a new visible cabinet reports the exact owned synthetic folder", () =>
                OnlyFixtureCabinet(explorerFolder, explorer) != 0, app);
            if (OwnedApps(fixture).Length != 0)
                throw new InvalidOperationException("The folder-only request reopened the unselected application.");

            var folderTarget = new CaptureFixtureRestoreReceipts.Expected(CaptureFixtureRestoreReceipts.Kind.Folder,
                1 - appReceipt.Index);
            var evidence = CaptureFixtureRestoreReceipts.Verify(journal, id, digest,
                appTarget with { Index = appReceipt.Index }, folderTarget);
            if (evidence[0] != appReceipt || Captures().Length != 1 || !source.SequenceEqual(File.ReadAllBytes(capture)) ||
                Exists(legacy) || Exists(installed))
                throw new InvalidOperationException("Both approved requests must preserve the original capture and prior receipt.");
            Console.WriteLine("PASS standard-user lab: one new owned app after its consent; unselected folder stayed closed.");
            Console.WriteLine("PASS standard-user lab: after separate folder-only consent one new visible cabinet reported the exact owned Explorer location; no app reopened; exact receipt pairs and source preserved.");
        }
        finally
        {
            if (app is not null) { CloseOwnedProcess(app); app.Dispose(); }
            if (original is not null) { CloseOwnedProcess(original); original.Dispose(); }
            foreach (int pid in OwnedApps(fixture))
            {
                using var process = Process.GetProcessById(pid);
                if (SameImage(process, fixture)) CloseOwnedProcess(process);
            }
            if (seedExplorer != 0)
            {
                try
                {
                    if (OnlyFixtureCabinet(explorerFolder, explorer) == seedExplorer)
                        _ = PostMessage(seedExplorer, 0x0010, 0, 0);
                }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                {
                    // When ownership cannot be re-proven, leave the lab seed
                    // untouched and preserve the original test failure.
                }
            }
            // Remove only exact, known files and empty fixture directories. Never
            // recursively delete anything, and leave the disposable profile evidence intact.
            if (TrustedFixtureRoot(root))
            {
                foreach (string file in new[] { FixtureExe, ProofMarker, "SessionRecovery.Preview.Smoke.dll",
                    "SessionRecovery.Preview.Smoke.deps.json", "SessionRecovery.Preview.Smoke.runtimeconfig.json" })
                    File.Delete(Path.Combine(root, file));
                if (!keepExplorerFixture)
                {
                    if (Directory.Exists(explorerFolder)) Directory.Delete(explorerFolder);
                    Directory.Delete(root);
                }
            }
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
    private static bool OrdinaryFixedPath(string path)
    {
        string? volume = Path.GetPathRoot(path);
        if (volume is not { Length: 3 } || !Path.IsPathFullyQualified(path) ||
            !string.Equals(path, Path.GetFullPath(path), WindowsPath) || new DriveInfo(volume).DriveType != DriveType.Fixed)
            return false;
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
                return false;
        return true;
    }

    private static bool TrustedFixtureRoot(string root) =>
        string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), WindowsPath) &&
        Path.GetFileName(root).StartsWith("sr-capture-launch-", StringComparison.Ordinal) && OrdinaryFixedPath(root);

    private static AutomationElement[] Descendants(AutomationElement root) =>
        root.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>().ToArray();

    private static AutomationElement? SelectionAncestor(AutomationElement item, AutomationElement list)
    {
        for (var row = item; row is not null && !row.Equals(list); row = TreeWalker.ControlViewWalker.GetParent(row))
            if (row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _)) return row;
        return null;
    }

    private static Process Start(string executable, string dir, string? root, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = dir, UseShellExecute = false };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        if (root is not null) info.Environment[FixtureRootVariable] = root;
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start the owned capture fixture.");
    }

    private static bool SameImage(Process process, string path)
    {
        try { return !process.HasExited && string.Equals(process.MainModule?.FileName, path, WindowsPath); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static int[] OwnedApps(string fixture) => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FixtureExe))
        .Select(process =>
        {
            using (process) return SameImage(process, fixture) ? process.Id : 0;
        }).Where(id => id != 0).ToArray();

    private static nint MainWindow(Process process) { process.Refresh(); return process.MainWindowHandle; }
    private static nint FixtureWindow(Process process, string fixture)
    {
        if (!SameImage(process, fixture)) return 0;
        var window = MainWindow(process);
        return window != 0 && process.MainWindowTitle == FixtureCaption ? window : 0;
    }

    private static void Wait(string phase, Func<bool> test, Process? scope = null)
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(24))
        {
            if (scope?.HasExited == true) throw new InvalidOperationException("Owned fixture exited during " + phase);
            try { if (test()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(75);
        }
        throw new TimeoutException("Native capture/restore fixture: " + phase);
    }

    private static void CloseOwnedProcess(Process process)
    {
        if (process.HasExited) return;
        _ = process.CloseMainWindow();
        if (!process.WaitForExit(4000) && !process.HasExited)
        {
            process.Kill();
            if (!process.WaitForExit(4000)) throw new TimeoutException("An exact fixture process did not exit.");
        }
    }

    private static void RequireNoCabinets()
    {
        if (CabinetWindows().Length != 0)
            throw new InvalidOperationException("Close all File Explorer cabinets in the disposable lab before running this test.");
    }

    private static nint[] CabinetWindows()
    {
        var census = new CaptureFixtureCabinetCensus();
        Func<nint, string?> readClass = window =>
        {
            var name = new StringBuilder(64);
            return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : null;
        };
        bool completed = EnumWindows((window, _) => census.Visit(window, readClass), 0);
        return census.Finish(completed);
    }

    private static nint OnlyFixtureCabinet(string path, string explorer)
    {
        var before = CabinetWindows();
        if (before.Length != 1) return 0;
        nint candidate = before[0];
        bool reported = false, failed = false;
        var thread = new Thread(() =>
        {
            try { reported = CabinetReportsFixture(candidate, path, explorer); }
            catch (Exception) { failed = true; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(4)))
            throw new TimeoutException("The synthetic Explorer location query did not return.");
        if (failed)
            throw new InvalidOperationException("Could not verify the disposable Explorer location.");
        return reported ? CaptureFixtureCabinetCensus.Corroborate(before, candidate, CabinetWindows()) : 0;
    }

    private static bool CabinetReportsFixture(nint cabinet, string path, string explorer)
    {
        _ = GetWindowThreadProcessId(GetShellWindow(), out uint shellPid);
        if (shellPid == 0) throw new InvalidOperationException("The Windows desktop has no Explorer shell.");
        using var shell = Process.GetProcessById((int)shellPid);
        if (!SameImage(shell, explorer) || shell.SessionId != Process.GetCurrentProcess().SessionId)
            throw new InvalidOperationException("The Explorer shell belongs to a different desktop.");
        if (GetWindowThreadProcessId(cabinet, out uint owner) == 0 || owner != shellPid || !IsWindowVisible(cabinet))
            return false; // Do not widen inspection to another process.
        var shellWindows = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!;
        object collection = Activator.CreateInstance(shellWindows) ?? throw new InvalidOperationException("Explorer automation unavailable.");
        int matches = 0;
        try
        {
            dynamic windows = collection;
            int count = Convert.ToInt32(windows.Count);
            if (count is < 0 or > 64) throw new InvalidOperationException("A clean test desktop is required.");
            for (int i = 0; i < count; i++)
            {
                object? item = windows.Item(i);
                if (item is null) return false;
                try
                {
                    dynamic view = item;
                    nint hwnd = (nint)Convert.ToInt64(view.HWND);
                    if (hwnd == 0) return false;
                    if (hwnd != cabinet) continue;
                    // Multiple reports for one cabinet do not show which tab
                    // or view is active. Refuse an ambiguous report.
                    if (++matches != 1 || view.LocationURL is not string location ||
                        !Uri.TryCreate(location, UriKind.Absolute, out var url) || !url.IsFile ||
                        url.Host != "" || url.Query.Length != 0 || url.Fragment.Length != 0 ||
                        !string.Equals(Path.GetFullPath(url.LocalPath), path, WindowsPath))
                        return false;
                }
                finally { if (Marshal.IsComObject(item)) _ = Marshal.FinalReleaseComObject(item); }
            }
            return matches == 1 && Convert.ToInt32(windows.Count) == count;
        }
        finally { _ = Marshal.FinalReleaseComObject(collection); }
    }

    private delegate bool VisitWindow(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(VisitWindow callback, nint parameter);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
