using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SessionRecovery.Core;

public sealed record LocalCaptureChoice(int Index, LocalCaptureTargetKind Kind, string Name)
{
    public string Summary { get; init; } = "";
}

/// <summary>An in-memory review of app/folder names, not a process or command list.</summary>
public sealed class LocalCaptureDraft
{
    internal IReadOnlyList<LocalCaptureTarget> Targets { get; }
    internal LocalCaptureService Owner { get; }
    public IReadOnlyList<LocalCaptureChoice> Items { get; }
    public int Excluded { get; }
    internal DateTime InspectedUtc { get; init; } = DateTime.UtcNow;
    public bool NeedsBrowserRetry => Targets.Any(t=>t.Context is {Browser:1 or 2,Resources.Length:0});
    public bool Limited { get; }

    internal LocalCaptureDraft(LocalCaptureService owner, IEnumerable<LocalCaptureTarget> targets, bool limited, int excluded = 0)
    {
        Excluded = excluded;
        Owner = owner;
        Targets = Array.AsReadOnly(targets.ToArray());
        Items = Array.AsReadOnly(Targets.Select((entry, index) => new LocalCaptureChoice(index, entry.Kind,
            Label(entry, index)) { Summary = entry.Context?.Summary ?? "" }).ToArray());
        Limited = limited;
    }

    public string[] PrivacySuggestions()
    {
        string[] terms=["password","vault","authenticator","keepass","bitwarden","bank","paypal","wallet","mail","outlook","proton","whatsapp","telegram","signal","discord","slack","health","medical","facebook","instagram"];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in Targets)
        {
            if (target.Kind != LocalCaptureTargetKind.Application) continue;
            var app=BrowserProfiles.Leaf(target.Path);
            if (terms.Any(t=>app.Contains(t,StringComparison.OrdinalIgnoreCase))) names.Add(app);
            if (target.Context is {Browser:>0} details)
                foreach (var line in details.Lines)
                {
                    string host=new Uri(line.Split('\t')[1]).IdnHost;
                    if (terms.Any(t=>host.Contains(t,StringComparison.OrdinalIgnoreCase))) names.Add(host);
                }
        }
        return names.Take(60).ToArray();
    }

    private static string Label(LocalCaptureTarget target, int index)
    {
        var leaf = target.Path.Length == 3 ? target.Path : target.Path[(target.Path.LastIndexOf('\\') + 1)..];
        // Leave supported non-Latin names intact, but don't give a file
        // name control of the direction or invisibility of adjacent copy.
        return leaf.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is
            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            ? $"{index + 1}" : leaf;
    }
}

/// <summary>
/// Discover without saving, then save only the targets the user has reviewed.
/// Neither operation invokes an application, opens a folder, or runs at startup.
/// </summary>
public sealed partial class LocalCaptureService
{
    private readonly LocalCaptureStore store;
    private readonly Func<CancellationToken, (IReadOnlyList<LocalCaptureTarget> Targets, bool Limited)> discover;
    private readonly Func<LocalCaptureTarget, bool> verify;
    private readonly ICheckpointWriteLease checkpointLease;
    private readonly Func<DesktopPreferences>? preferences;
    private int discovering;

    public static LocalCaptureService OpenPreviewProfile() => OpenProfile(CaptureDataProfile.Preview);

    public static LocalCaptureService OpenProfile(CaptureDataProfile profile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return new(LocalCaptureStore.OpenProfile(profile), profile == CaptureDataProfile.DesktopTest ? WindowsLocalCapture.ScanDesktop : WindowsLocalCapture.Scan, LocalCapturePath.VerifyLocalTarget,
            profile == CaptureDataProfile.DesktopTest ? DesktopPreferenceStore.ForCurrentUser().Read : null);
    }

    internal static LocalCaptureService OpenForProtection()
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return new(LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest),WindowsLocalCapture.ScanProtected,
            LocalCapturePath.VerifyLocalTarget,DesktopPreferenceStore.ForCurrentUser().Read);
    }

    public static LocalCaptureService OpenForReview(CaptureDataProfile profile)
    {
        if(profile!=CaptureDataProfile.DesktopTest) return OpenProfile(profile);
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return new(LocalCaptureStore.OpenProfile(profile),WindowsLocalCapture.ScanForReview,
            LocalCapturePath.VerifyLocalTarget,DesktopPreferenceStore.ForCurrentUser().Read);
    }

    internal LocalCaptureService(LocalCaptureStore store,
        Func<CancellationToken, (IReadOnlyList<LocalCaptureTarget> Targets, bool Limited)> discover,
        Func<LocalCaptureTarget, bool> verify, Func<DesktopPreferences>? preferences = null)
    {
        this.preferences = preferences;
        (this.store, this.discover, this.verify) = (store, discover, verify);
        checkpointLease = store.CreateCheckpointWriteLease();
    }

    public async Task<LocalCaptureDraft> DiscoverAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref discovering, 1, 0) != 0)
            throw new InvalidOperationException("A capture inspection is already running.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var scanToken = timeout.Token;
        var completion = new TaskCompletionSource<LocalCaptureDraft>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            // Explorer automation stays on a private STA, not WinUI's UI thread.
            var worker = new Thread(() =>
            {
                try
                {
                    var (targets, limited) = discover(scanToken);
                    token.ThrowIfCancellationRequested();
                    var rules = preferences?.Invoke();
                    int excluded = 0;
                    var filtered = targets.Where(x => LocalCapturePath.IsLocalSyntax(x.Path, x.Kind))
                        .DistinctBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                        .Where(x =>
                        {
                            if (rules?.Excludes(x) != true) return true;
                            excluded++;
                            return false;
                        }).Take(LocalCaptureStore.MaxTargets + 1)
                        .ToArray();
                    completion.TrySetResult(new LocalCaptureDraft(this, filtered.Take(LocalCaptureStore.MaxTargets),
                        limited || filtered.Length > LocalCaptureStore.MaxTargets, excluded));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                { completion.TrySetCanceled(token); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                { completion.TrySetException(new IOException("This desktop could not be inspected for capture.")); }
                finally { Interlocked.Exchange(ref discovering, 0); }
            })
            { IsBackground = true, Name = "Session Recovery capture inspection" };
            if (OperatingSystem.IsWindows()) worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        catch
        {
            Interlocked.Exchange(ref discovering, 0);
            throw;
        }
        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(35), token).ConfigureAwait(false); }
        finally { timeout.Cancel(); }
    }

    public Task<LocalCaptureSnapshot> SaveAsync(LocalCaptureDraft draft, IReadOnlyCollection<int> selection,
        CancellationToken token = default)
    {
        var selected = ReviewedTargets(draft, selection);
        return Task.Run(() =>
        {
            using var held = checkpointLease.TryAcquire(token) ?? throw new LocalCaptureBusyException();
            if (!AllowedByCurrentRules(selected, out bool omitDesktopIds) || !StillAvailable(selected, verify, token))
                throw new IOException("A reviewed target is no longer a supported local location.");
            var saved=store.Save(selected, DateTimeOffset.UtcNow, token, omitDesktopIds);
            if(!store.IsDesktopTest) return saved;
            return store.Read(saved.Id,saved.SourceSha256) ?? throw new IOException("Capture read-back failed.");
        }, token);
    }

    // Manual and scheduled callers hold the same cross-process lease as preference writes.
    internal bool AllowedByCurrentRules(LocalCaptureTarget[] selected) => AllowedByCurrentRules(selected, out _);

    private bool AllowedByCurrentRules(LocalCaptureTarget[] selected, out bool omitDesktopIds)
    {
        omitDesktopIds = true;
        try
        {
            var rules = preferences?.Invoke();
            omitDesktopIds = rules?.Protection.VirtualDesktops != true;
            return rules is null || !selected.Any(t => rules.Excludes(t) || t.Context?.Allowed(rules,t.Path) == false || t.Context is {Browser:2,Resources.Length:0});
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    // A composition primitive for a future approved host, not an opt-in or a
    // trigger. Freeze the reviewed selection; never run desktop discovery here.
    // Only the coordinator owns the outer lease for its automatic writer.
    internal AutomaticCheckpointCoordinator CreateCheckpointCoordinatorForReviewedTargets(
        LocalCaptureDraft draft, IReadOnlyCollection<int> selection, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new(clock, checkpointLease, new ReviewedCheckpointWriter(
            store, ReviewedTargets(draft, selection), verify, clock));
    }

    // The user approved exactly this selection for this window lifetime.
    // Later scans can narrow this set but cannot add another application or folder.
    public AutomaticCheckpointCoordinator StartReviewedSchedule(LocalCaptureDraft draft,
        IReadOnlyCollection<int> selection, int minutes)
    {
        if (!store.IsDesktopTest || !OperatingSystem.IsWindows()) throw new NotSupportedException();
        var writer = new DesktopPeriodicWriter(this, store, ReviewedTargets(draft, selection), verify,
            DesktopConditions.MayCapture, TimeProvider.System);
        var host = new AutomaticCheckpointCoordinator(TimeProvider.System, checkpointLease, writer);
        host.SetPolicy(new AutomaticCheckpointPolicy { Enabled = true, Period = TimeSpan.FromMinutes(minutes) });
        host.SetSession(CheckpointSession.Ready);
        return host;
    }

    private LocalCaptureTarget[] ReviewedTargets(LocalCaptureDraft draft, IReadOnlyCollection<int> selection)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(selection);
        if (!ReferenceEquals(draft.Owner, this) || selection.Count is <= 0 or > LocalCaptureStore.MaxTargets)
            throw new ArgumentException("Select items from this capture review.");
        var indexes = selection.Take(LocalCaptureStore.MaxTargets + 1).ToHashSet();
        if (indexes.Count != selection.Count || indexes.Any(i => (uint)i >= (uint)draft.Targets.Count))
            throw new ArgumentException("Select items from this capture review.");
        return draft.Targets.Where((_, i) => indexes.Contains(i)).ToArray();
    }

    private static bool StillAvailable(IReadOnlyList<LocalCaptureTarget> selected,
        Func<LocalCaptureTarget, bool> verify, CancellationToken token)
    {
        foreach (var target in selected)
        {
            token.ThrowIfCancellationRequested();
            if (!verify(target)) return false;
        }
        token.ThrowIfCancellationRequested();
        return true;
    }

    private sealed class ReviewedCheckpointWriter(LocalCaptureStore store, LocalCaptureTarget[] selected,
        Func<LocalCaptureTarget, bool> verify, TimeProvider clock) : IAutomaticCheckpointWriter
    {
        public ValueTask<CheckpointResult> WriteAsync(CheckpointReason reason, CancellationToken token)
        {
            if (!StillAvailable(selected, verify, token))
                return ValueTask.FromResult(CheckpointResult.Blocked);

            return ValueTask.FromResult(store.SaveAutomatic(selected, clock.GetUtcNow(), token) switch
            {
                LocalCaptureStore.AutomaticSaveResult.CapacityReached => CheckpointResult.CapacityReached,
                LocalCaptureStore.AutomaticSaveResult.Published(var saved) => Confirm(saved),
                _ => CheckpointResult.Unknown
            });
        }

        private CheckpointResult Confirm(LocalCaptureSnapshot saved)
        {
            // Once publication completed a late cancellation cannot undo it.
            // Reopen only this ID and digest; an unavailable receipt is never
            // safe to retry as if no file had been written.
            try
            {
                return store.Read(saved.Id, saved.SourceSha256) is not null
                    ? CheckpointResult.Saved : CheckpointResult.Unknown;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { return CheckpointResult.Unknown; }
        }
    }
}

internal sealed class LocalCaptureBusyException() : IOException("A capture is already being saved. Try again.");

internal static class WindowsLocalCapture
{
    private const int MaxWindows = 2048;
    private static readonly HashSet<string> AppExclusions = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemSettings.exe", "ApplicationFrameHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "TextInputHost.exe", "RuntimeBroker.exe", "Taskmgr.exe", "backgroundTaskHost.exe",
        "explorer.exe", "rundll32.exe", "regsvr32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "conhost.exe",
        "wscript.exe", "cscript.exe", "mshta.exe", "mmc.exe", "msiexec.exe",
        "chrome.exe", "msedge.exe", "msedgewebview2.exe", "firefox.exe", "brave.exe", "vivaldi.exe",
        "opera.exe", "opera_gx.exe", "chromium.exe", "waterfox.exe", "librewolf.exe", "zen.exe", "iexplore.exe",
        "tor.exe", "floorp.exe", "palemoon.exe", "arc.exe", "browser.exe"
    };

    internal static bool TryExplorerFolder(string location, out string path)
    {
        path = "";
        // Parse only a file URL obtained from an already verified Explorer
        // window. Never visit it, resolve a host or try a shell namespace.
        if (!Uri.TryCreate(location, UriKind.Absolute, out Uri? file) || !file.IsFile || file.IsUnc ||
            file.Host.Length != 0 || file.UserInfo.Length != 0 || file.Query.Length != 0 || file.Fragment.Length != 0)
            return false;
        // Recheck escaped source segments before Uri normalization can erase
        // a traversal segment. Encoded separators or object namespace paths
        // aren't needed for ordinary Explorer locations.
        if (!location.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) || location.Contains('\\') ||
            location.Contains("%2F", StringComparison.OrdinalIgnoreCase) ||
            location.Contains("%5C", StringComparison.OrdinalIgnoreCase)) return false;
        string decoded = Uri.UnescapeDataString(location[8..]).Replace('/', '\\');
        if (decoded.Length > 3) decoded = decoded.TrimEnd('\\');
        if (!LocalCapturePath.IsLocalSyntax(decoded, LocalCaptureTargetKind.Folder)) return false;
        path = decoded;
        return true;
    }

    [SupportedOSPlatform("windows")]
    internal static (IReadOnlyList<LocalCaptureTarget>, bool) Scan(CancellationToken token) => Inspect(token, null);

    [SupportedOSPlatform("windows")]
    internal static (IReadOnlyList<LocalCaptureTarget>, bool) ScanDesktop(CancellationToken token) =>
        Inspect(token, DesktopPreferenceStore.ForCurrentUser().Read());

    [SupportedOSPlatform("windows")]
    internal static (IReadOnlyList<LocalCaptureTarget>, bool) ScanProtected(CancellationToken token) =>
        Inspect(token,DesktopPreferenceStore.ForCurrentUser().Read(),automatic:true);

    [SupportedOSPlatform("windows")]
    internal static (IReadOnlyList<LocalCaptureTarget>, bool) ScanForReview(CancellationToken token) =>
        Inspect(token, DesktopPreferenceStore.ForCurrentUser().Read(),true);

    [SupportedOSPlatform("windows")]
    private static (IReadOnlyList<LocalCaptureTarget>, bool) Inspect(CancellationToken token, DesktopPreferences? preferences,bool manual=false,bool automatic=false)
    {
        if (!Environment.UserInteractive || !ProcessIdToSessionId((uint)Environment.ProcessId, out uint session) || session == 0)
            throw new IOException("An interactive Windows session is required.");
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        using var current = WindowsIdentity.GetCurrent();
        var user = current.User ?? throw new IOException("Current user could not be identified.");

        nint shell = GetShellWindow();
        _ = GetWindowThreadProcessId(shell, out uint shellPid);
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        // Restricted to the current desktop's verified system Explorer process.
        bool shellVerified = shellPid != 0 && string.Equals(OwnProcessPath(shellPid, session, user), explorer,
            StringComparison.OrdinalIgnoreCase);
        var windows = new List<nint>();
        bool truncated = false;
        bool enumerationFinished = EnumWindows((hwnd, _) =>
        {
            if (token.IsCancellationRequested) return false;
            if (windows.Count >= MaxWindows) { truncated = true; return false; }
            windows.Add(hwnd);
            return true;
        }, 0);
        token.ThrowIfCancellationRequested();
        if (!enumerationFinished && !truncated) throw new Win32Exception(Marshal.GetLastWin32Error());

        var result = new List<LocalCaptureTarget>();
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<nint>();
        var processes = new Dictionary<uint, string?>();
        var hints = new SiblingWindowHints();
        using var owners = new HintProcessOwners(session,user);
        var thumbnailSources = new List<(int Index,nint Window,uint Pid)>();
        foreach (nint hwnd in windows)
        {
            token.ThrowIfCancellationRequested();
            // Skip owned/tool/cloaked windows; minimized visible apps are OK.
            if (hwnd == shell || !IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != 0 ||
                (GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */).ToInt64() & 0x08000080) != 0 ||
                DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) != 0 ||
                cloaked != 0 || GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == (uint)Environment.ProcessId)
                continue;

            if (shellVerified && pid == shellPid)
            {
                var className = new StringBuilder(128);
                if (GetClassName(hwnd, className, className.Capacity) > 0 &&
                    className.ToString() is "CabinetWClass" or "ExploreWClass") folders.Add(hwnd);
                continue;
            }

            if (!processes.TryGetValue(pid, out string? path)) processes[pid] = path = OwnProcessPath(pid, session, user);
            // Reconfirm the window still belongs to the same process.
            if (path is null || (AppExclusions.Contains(Path.GetFileName(path)) &&
                !(preferences?.Protection.Browser is > 0 && BrowserProfiles.Supported(path))) ||
                string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                GetWindowThreadProcessId(hwnd, out uint actualPid) == 0 || actualPid != pid) continue;
            var target = new LocalCaptureTarget(LocalCaptureTargetKind.Application, path);
            if (!distinct.Add(path))
            {
                hints.AddIfTracked(path,hwnd,pid);
                continue;
            }
            if (!LocalCapturePath.VerifyLocalTarget(target)) continue;
            hints.Track(target,hwnd,pid,preferences,owners.Pin);
            if (preferences is not null && !preferences.Excludes(target))
            {
                var context = AppContextData.Inspect(path, hwnd, preferences,pid,automatic ? token : null);
                if (BrowserProfiles.Supported(path) && context.Browser == 0)
                {
                    if(!manual || preferences.Protection.Browser is not (1 or 2)) continue;
                    context=context with {Browser=preferences.Protection.Browser};
                }
                target = target with { Context = context };
                if(manual && preferences.Protection.Thumbnails && !BrowserProfiles.Supported(path))
                    thumbnailSources.Add((result.Count,hwnd,pid));
            }
            result.Add(target);
        }

        hints.Complete(result,thumbnailSources,owners.Read,WindowThumbnail.Attach,token);

        bool missingFolders = false;
        if (folders.Count != 0)
            foreach (string path in ExplorerFolders(folders, shellPid, token, out missingFolders))
            {
                var target = new LocalCaptureTarget(LocalCaptureTargetKind.Folder, path);
                if (distinct.Add(path) && LocalCapturePath.VerifyLocalTarget(target)) result.Add(target);
            }
        if (preferences != null) result = result.OrderByDescending(t => t.Context?.Unsaved == true).ToList();
        return (result.AsReadOnly(), truncated || missingFolders);
    }

    [SupportedOSPlatform("windows")]
    private sealed class HintProcessOwners(uint session,SecurityIdentifier user) : IDisposable
    {
        private readonly Dictionary<uint,SafeProcessHandle> handles=new();

        // Pin the first process before capturing its context. Never reopen a PID later to read a caption.
        internal bool Pin(nint window,uint pid,string image)
        {
            var process=OpenProcess(0x00101000 /* SYNCHRONIZE | QUERY_LIMITED_INFORMATION */,false,pid);
            bool retained=false;
            try
            {
                if (process.IsInvalid || !Current(process,window,pid) ||
                    !string.Equals(OwnProcessPath(process,pid,session,user),image,StringComparison.OrdinalIgnoreCase) ||
                    !Current(process,window,pid) || !handles.TryAdd(pid,process)) return false;
                retained=true;
                return true;
            }
            finally { if (!retained) process.Dispose(); }
        }

        internal bool Read(nint window,uint pid,string image)
        {
            if (!handles.TryGetValue(pid,out var process)) return false;
            return SiblingWindowHints.ReadVerified(image,OwnProcessPath(process,pid,session,user),
                ()=>Current(process,window,pid),()=>SiblingWindowHints.CompleteMarker(WindowRecovery.Caption(window)));
        }

        // WAIT_TIMEOUT means the original process object is still alive; WAIT_FAILED and all other
        // results fail closed. A new process with a recycled numeric PID cannot satisfy this check.
        private static bool Current(SafeProcessHandle process,nint window,uint pid) =>
            GetWindowThreadProcessId(window,out uint livePid)!=0 && livePid==pid &&
            IsWindowVisible(window) && GetWindow(window,4)==0 && (GetWindowLongPtr(window,-20).ToInt64()&0x08000080)==0 &&
            DwmGetWindowAttribute(window,14,out int hidden,sizeof(int))==0 && hidden==0 && WaitForSingleObject(process,0)==258;

        public void Dispose() { foreach (var process in handles.Values) process.Dispose(); }
    }

    [SupportedOSPlatform("windows")]
    internal static bool HasRequestedWindow(System.Diagnostics.Process process, string expected)
    {
        // Keep the process returned by CreateProcess. Never look up a replacement by name.
        process.Refresh();
        if (process.HasExited || process.MainWindowHandle == 0 ||
            !ProcessIdToSessionId((uint)Environment.ProcessId, out uint session) || session == 0) return false;
        nint window = process.MainWindowHandle;
        if (GetWindowThreadProcessId(window, out uint pid) == 0 || pid != (uint)process.Id) return false;
        using var current = WindowsIdentity.GetCurrent();
        return current.User is { } user &&
            string.Equals(OwnProcessPath(pid, session, user), expected, StringComparison.OrdinalIgnoreCase) &&
            GetWindow(window, 4) == 0 && IsWindowVisible(window) &&
            DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked == 0 &&
            GetWindowThreadProcessId(window, out uint owner) != 0 && owner == pid && !process.HasExited;
    }

    [SupportedOSPlatform("windows")]
    private static string? OwnProcessPath(uint pid, uint session, SecurityIdentifier user)
    {
        using var process = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        return process.IsInvalid ? null : OwnProcessPath(process,pid,session,user);
    }

    [SupportedOSPlatform("windows")]
    private static string? OwnProcessPath(SafeProcessHandle process,uint pid,uint session,SecurityIdentifier user)
    {
        if (!ProcessIdToSessionId(pid, out uint actual) || actual != session ||
            !OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out var token)) return null;
        using (token)
        {
            try
            {
                using var identity = new WindowsIdentity(token.DangerousGetHandle());
                if (identity.User is not { } candidate || !user.Equals(candidate)) return null;
                var result = new StringBuilder(1025);
                int chars = result.Capacity;
                return QueryFullProcessImageName(process, 0, result, ref chars) && chars is > 0 and <= 1024
                    ? result.ToString() : null;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or ArgumentException)
            { return null; }
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<string> ExplorerFolders(HashSet<nint> allowed, uint shellPid, CancellationToken token,
        out bool missing)
    {
        var result = new List<string>();
        object? collection = null;
        var matched = new HashSet<nint>();
        missing = false;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!;
            collection = Activator.CreateInstance(type) ?? throw new COMException();
            dynamic windows = collection;
            int count = (int)windows.Count;
            missing = count > MaxWindows;
            for (int i = 0; i < Math.Min(MaxWindows, count); i++)
            {
                token.ThrowIfCancellationRequested();
                object? item = null;
                try
                {
                    item = windows.Item(i);
                    if (item is null) continue;
                    dynamic candidate = item;
                    object raw = candidate.HWND;
                    var hwnd = (nint)Convert.ToInt64(raw);
                    if (!allowed.Contains(hwnd) || !IsWindowVisible(hwnd) ||
                        GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != shellPid ||
                        !matched.Add(hwnd)) continue;
                    if (candidate.LocationURL is string location && TryExplorerFolder(location, out var path))
                        result.Add(path);
                }
                catch (Exception ex) when (IsComFailure(ex)) { missing = true; }
                finally { Release(item); }
            }
        }
        catch (Exception ex) when (IsComFailure(ex)) { missing = true; }
        finally { Release(collection); }
        missing |= !allowed.SetEquals(matched);
        return result;
    }

    private static bool IsComFailure(Exception ex) =>
        ex is COMException or InvalidCastException or OverflowException or FormatException or UnauthorizedAccessException or
        Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    [SupportedOSPlatform("windows")]
    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) _ = Marshal.ReleaseComObject(value);
    }

    private delegate bool EnumWindow(nint hwnd, nint param);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumWindow callback, nint param);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int length);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle handle, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, uint flags, StringBuilder buffer, ref int size);
}
