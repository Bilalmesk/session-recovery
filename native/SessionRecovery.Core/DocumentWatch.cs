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
[SupportedOSPlatform("windows")]
public sealed class DocumentWatch : IDisposable
{
    private const uint ObjectCreate = 0x8000;
    private const uint ObjectDestroy = 0x8001;
    private const uint ObjectNameChange = 0x800C;
    private const uint OutOfContext = 0;
    private const uint SkipOwnProcess = 2;
    private const uint Quit = 0x0012;

    private readonly DocumentWatchRule rule = new();
    private readonly Action<CheckpointSignal> emit;
    private readonly HookProcedure procedure;
    private readonly ManualResetEventSlim ready = new(false);
    private readonly Thread thread;
    private nint hook;
    private uint threadId;
    private Exception? failure;

    public static DocumentWatch Attach(Action<CheckpointSignal> emit)
    {
        ArgumentNullException.ThrowIfNull(emit);
        return new DocumentWatch(emit);
    }

    private DocumentWatch(Action<CheckpointSignal> emit)
    {
        this.emit = emit;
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
            hook = SetWinEventHook(ObjectCreate, ObjectNameChange, 0, procedure, 0, 0, OutOfContext | SkipOwnProcess);
            if (hook == 0) throw new InvalidOperationException("Windows refused the window event hook.");
            ready.Set();
            while (GetMessageW(out Message message, 0, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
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
        // Top-level windows only: a control changing its name is not a document transition.
        if (window == 0 || idObject != 0 || idChild != 0) return;
        try
        {
            if (type == ObjectDestroy)
            {
                Signal(rule.Forget(window));
                return;
            }
            if (!IsWindowVisible(window) || GetWindowThreadProcessId(window, out uint owner) == 0 ||
                owner == (uint)Environment.ProcessId) return;
            // Caption only, never automation: this callback must never wait on an app.
            Signal(rule.Observe(window, WindowRecovery.HasMarker(WindowRecovery.Caption(window))));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failed observation must not kill the pump: the timer still covers this desktop.
        }
    }

    private void Signal(DocumentSignal signal)
    {
        if (signal == DocumentSignal.None) return;
        emit(signal == DocumentSignal.SetChanged ? CheckpointSignal.Workspace : CheckpointSignal.TitleOnly);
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
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
