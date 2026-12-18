using System.Runtime.InteropServices;

// The ONLY injected key is Escape, addressed to the focused HWND of the
// synthetic process we started. Never uses SendInput or foreground broadcast.
internal static class OwnedPreviewKeyboard
{
    internal static void PostEscape(nint root, int processId)
    {
        uint thread = GetWindowThreadProcessId(root, out uint owner);
        if (root == 0 || thread == 0 || owner != (uint)processId)
            throw new InvalidOperationException("Preview input root no longer belongs to the test process.");
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread, ref info) || info.Focus == 0 ||
            (info.Focus != root && !IsChild(root, info.Focus)) ||
            GetWindowThreadProcessId(info.Focus, out uint focusOwner) != thread || focusOwner != (uint)processId)
            throw new InvalidOperationException("No owned, focused synthetic window for Escape.");

        const uint keyDown = 0x0100, keyUp = 0x0101;
        const nuint escape = 0x1b;
        if (!PostMessage(info.Focus, keyDown, escape, 0x00010001) ||
            !PostMessage(info.Focus, keyUp, escape, unchecked((nint)0xc0010001)))
            throw new InvalidOperationException("Could not enqueue Escape to the synthetic preview.");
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
