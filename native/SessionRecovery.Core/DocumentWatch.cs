using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SessionRecovery.Core;

/// <summary>What an observed window event is worth to a checkpoint.</summary>
public enum DocumentSignal
{
    None,
    // A window joined or left the desktop, so the set of open documents changed.
    SetChanged,
    // A document went from clean to dirty: the moment work becomes unsaved.
    BecameDirty
}

/// <summary>
/// Decides which desktop transitions are worth a checkpoint, and nothing else. It holds no
/// timers: the coordinator owns quiet periods and cooldowns, so this layer must not add a
/// second one or the two fight and the timing stops being explainable.
///
/// A title change is not a signal by itself. Editors rewrite their title on every
/// keystroke, browsers on every navigation and terminals on every directory change, so the
/// test is the transition, not the event: a window whose marked state did not change is
/// ignored no matter how often it announces itself, and one transition signals once.
/// </summary>
public sealed class DocumentWatchRule
{
    private readonly Dictionary<nint, bool> last = new();

    public DocumentSignal Observe(nint window, bool marked)
    {
        if (!last.TryGetValue(window, out bool prior))
        {
            last[window] = marked;
            return DocumentSignal.SetChanged;
        }
        if (prior == marked) return DocumentSignal.None;
        last[window] = marked;
        // Becoming dirty is worth a checkpoint; becoming clean is not, but it is recorded so
        // the next clean-to-dirty is a new transition rather than a repeat.
        return marked ? DocumentSignal.BecameDirty : DocumentSignal.None;
    }

    public DocumentSignal Forget(nint window) =>
        last.Remove(window) ? DocumentSignal.SetChanged : DocumentSignal.None;

    public int Count => last.Count;
}

/// <summary>
/// Turns desktop window events into checkpoint signals. The hook is the signal; the rule
/// decides; the coordinator times. Two things are deliberate:
///
/// The hook never reads a window through automation, only its caption, which Windows keeps
/// cached, so an app that has stopped answering cannot block this callback.
///
/// The periodic timer stays and is not replaced. A hook can miss events - an app whose
/// thread never pumps never reports one, and the desktop fixture already proves the capture
/// survives that - so the timer covers what the hook cannot see and the hook covers the
/// moments between ticks. Neither is sufficient alone.
/// </summary>
public enum WatchRange
{
    // Window created, destroyed and renamed: what a document transition looks like.
    Documents,
    // The foreground window changing: a coarser signal, offered so a desktop that delivers
    // one class and not the other can still be covered, and so the difference is testable.
    Foreground
}

[SupportedOSPlatform("windows")]
public sealed class DocumentWatch : IDisposable
{
    private const uint ObjectCreate = 0x8000;
    private const uint ObjectDestroy = 0x8001;
    private const uint ObjectNameChange = 0x800C;
    private const uint SystemForeground = 0x0003;
    private const uint OutOfContext = 0;
    private const uint SkipOwnProcess = 2;
    private const uint Quit = 0x0012;

    private readonly DocumentWatchRule rule = new();
    private readonly Action<CheckpointSignal, string> emit;
    private readonly HookProcedure procedure;
    private readonly ManualResetEventSlim ready = new(false);
    private readonly Thread thread;
    private nint hook;
    private uint threadId;
    private Exception? failure;
    private int lastMessage = int.MinValue;

    /// <summary>Whether the hook handle exists on the watching thread.</summary>
    public bool Installed => hook != 0;

    /// <summary>
    /// What desktop this process is actually on. A window event hook is delivered per window
    /// station and desktop, so a process in a non-interactive station installs the hook
    /// successfully and is never called: knowing that first stops a whole class of
    /// diagnosis that blames the code.
    /// </summary>
    public static string DescribeDesktop()
    {
        var text = new System.Text.StringBuilder();
        _ = ProcessIdToSessionId((uint)Environment.ProcessId, out uint session);
        text.Append(FormattableString.Invariant($"session {session}, active console {WTSGetActiveConsoleSessionId()}"));
        text.Append(FormattableString.Invariant($", window station {Name(GetProcessWindowStation())}"));
        text.Append(FormattableString.Invariant($", thread desktop {Name(GetThreadDesktop(GetCurrentThreadId()))}"));
        return text.ToString();
    }

    /// <summary>The last value the watching thread's message loop returned, for diagnosis.</summary>
    public int LastMessage => Volatile.Read(ref lastMessage);

    private static string Name(nint handle)
    {
        if (handle == 0) return "none";
        var text = new System.Text.StringBuilder(128);
        return GetUserObjectInformationW(handle, 2 /* UOI_NAME */, text, 256, out _) ? text.ToString() : "unnamed";
    }

    public static DocumentWatch Attach(Action<CheckpointSignal, string> emit, WatchRange range = WatchRange.Documents)
    {
        ArgumentNullException.ThrowIfNull(emit);
        return new DocumentWatch(emit, range);
    }

    private readonly WatchRange range;
    private int callbacks;

    /// <summary>
    /// Feeds one window event through the same callback the hook calls. It exists because a
    /// hosted runner does not deliver real window events to this process: the fixture that
    /// proved that is in the smoke project. Injection proves everything below the OS -
    /// callback, rule, coordinator, writer, store - and the OS delivery itself is named as
    /// unproven wherever this is used, never assumed because this path is green.
    /// </summary>
    internal void Feed(uint type, nint window, int idObject = 0, int idChild = 0) =>
        OnEvent(0, type, window, idObject, idChild, 0, 0);

    /// <summary>Every callback received, before any filtering. Zero here means the hook is not being called at all.</summary>
    public int Callbacks => Volatile.Read(ref callbacks);

    private DocumentWatch(Action<CheckpointSignal, string> emit, WatchRange range)
    {
        this.emit = emit;
        this.range = range;
        // Keep the delegate alive for as long as the hook exists.
        procedure = OnEvent;
        thread = new Thread(Pump) { IsBackground = true, Name = "Session Recovery document watch" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(5)))
            throw new InvalidOperationException("The document watch did not start.");
        if (failure is not null) throw new InvalidOperationException("The document watch could not observe this desktop.", failure);
    }

    private void Pump()
    {
        try
        {
            threadId = GetCurrentThreadId();
            // Windows creates a thread's message queue lazily, and a hook installed before
            // the queue exists receives nothing: force the queue first.
            _ = PeekMessageW(out Message _, 0, 0, 0, 0 /* PM_NOREMOVE */);
            (uint first, uint last) = range == WatchRange.Foreground
                ? (SystemForeground, SystemForeground)
                : (ObjectCreate, ObjectNameChange);
            hook = SetWinEventHook(first, last, 0, procedure, 0, 0, OutOfContext | SkipOwnProcess);
            if (hook == 0) throw new InvalidOperationException("Windows refused the window event hook.");
            ready.Set();
            int result;
            while ((result = GetMessageW(out Message message, 0, 0, 0)) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
            Volatile.Write(ref lastMessage, result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
            ready.Set();
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            hook = 0;
        }
    }

    private void OnEvent(nint hooked, uint type, nint window, int idObject, int idChild, uint thread, uint time)
    {
        _ = Interlocked.Increment(ref callbacks);
        // Top-level windows only: a control changing its name is not a document transition.
        if (window == 0 || idObject != 0 || idChild != 0) return;
        try
        {
            if (type == ObjectDestroy)
            {
                Signal(rule.Forget(window), window);
                return;
            }
            if (!IsWindowVisible(window) || GetWindowThreadProcessId(window, out uint owner) == 0 ||
                owner == (uint)Environment.ProcessId) return;
            // Caption only, never automation: this callback must never wait on an app.
            Signal(rule.Observe(window, WindowRecovery.HasMarker(WindowRecovery.Caption(window))), window);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failed observation must not kill the pump: the timer still covers this desktop.
        }
    }

    private void Signal(DocumentSignal signal, nint window)
    {
        if (signal == DocumentSignal.None) return;
        // The window is the pacing key: one document's checkpoint must not delay another's.
        emit(signal == DocumentSignal.SetChanged ? CheckpointSignal.Workspace : CheckpointSignal.TitleOnly,
            "w" + window.ToString());
    }

    public void Dispose()
    {
        if (threadId != 0) PostThreadMessageW(threadId, Quit, 0, 0);
        _ = thread.Join(TimeSpan.FromSeconds(5));
        ready.Dispose();
    }

    private delegate void HookProcedure(nint hooked, uint type, nint window, int idObject, int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint window;
        public uint id;
        public nint w, l;
        public uint time;
        public int x, y;
    }

    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module,
        HookProcedure procedure, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("user32.dll")] private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, System.Text.StringBuilder value, uint size, out uint needed);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint process, out uint session);
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
