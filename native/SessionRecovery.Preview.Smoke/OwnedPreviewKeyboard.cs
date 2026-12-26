using System.Runtime.InteropServices;
using System.Windows.Automation;

// The ONLY injected keys are Escape and Space, addressed to the focused HWND of the
// synthetic process we started. Never uses SendInput or foreground broadcast.
internal static class OwnedPreviewKeyboard
{
    internal static void PostEscape(nint root, int processId) => PostOwnedKey(root, processId, 0x1b, 0x01, null);
    internal static void PostEscape(nint root, int processId, AutomationElement focused) => PostOwnedKey(root, processId, 0x1b, 0x01, focused);
    internal static void PostSpace(nint root, int processId, AutomationElement focused) => PostOwnedKey(root, processId, 0x20, 0x39, focused);

    private static void PostOwnedKey(nint root, int processId, nuint key, int scan, AutomationElement? expectedFocus)
    {
        uint thread = GetWindowThreadProcessId(root, out uint owner);
        if (root == 0 || thread == 0 || owner != (uint)processId)
            throw new InvalidOperationException("Preview input root no longer belongs to the test process.");
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread, ref info) || info.Focus == 0 ||
            (info.Focus != root && !IsChild(root, info.Focus)) ||
            GetWindowThreadProcessId(info.Focus, out uint focusOwner) != thread || focusOwner != (uint)processId)
            throw new InvalidOperationException("No owned, focused synthetic window for the test key.");

        if (expectedFocus is not null && (!expectedFocus.Current.HasKeyboardFocus ||
            expectedFocus.Current.ProcessId != processId || !expectedFocus.Equals(AutomationElement.FocusedElement)))
            throw new InvalidOperationException("The exact synthetic control no longer owns keyboard focus.");

        const uint keyDown = 0x0100, keyUp = 0x0101;
        int keyParameters = (scan << 16) | 1;
        if (!PostMessage(info.Focus, keyDown, key, keyParameters) ||
            !PostMessage(info.Focus, keyUp, key, unchecked((nint)((uint)keyParameters | 0xc0000000))))
            throw new InvalidOperationException("Could not enqueue the test key to the synthetic preview.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nuint key, nint parameters);
}
