#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.Win32;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace SessionRecovery.Preview;

internal sealed class DesktopTray : IDisposable
{
    internal const int PauseCommand = 3, ResumeBackgroundCommand = 9;
    private const string AutoKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoValue = "Bilalmesk.SessionRecovery.Studio53";
    private static string Command => "\"" + Environment.ProcessPath + "\" --sign-in";
    internal static bool AtSignIn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AutoKey);
        return string.Equals(key?.GetValue(AutoValue) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    internal static void SetSignIn(bool enabled)
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk", "Session Recovery Studio 5.3", "SessionRecovery.DesktopTest.exe");
        if (!string.Equals(installed, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
            Command.Length > 260) throw new IOException();
        using var key = Registry.CurrentUser.CreateSubKey(AutoKey);
        var old = key.GetValue(AutoValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (old != null && !string.Equals(old as string, Command, StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        if (enabled) key.SetValue(AutoValue, Command, RegistryValueKind.String);
        else if (old != null) key.DeleteValue(AutoValue);
        if (AtSignIn() != enabled) throw new IOException();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, Mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    private delegate nint Procedure(nint hwnd, uint msg, nuint wp, nint lp, nuint id, nuint context);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, Procedure proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, Procedure proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wp, nint lp);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint command, ref NotifyData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint ExtractIconW(nint module, string file, uint index);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string title);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Position position);
    [StructLayout(LayoutKind.Sequential)] private struct Position { public int X, Y; }
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd,int id);
    private const int CaptureKey=4702;
    internal bool ShortcutActive { get; private set; }

    internal static bool Idle(int minutes=15)
    {
        var last=new LastInput {Size=(uint)Marshal.SizeOf<LastInput>()};
        return GetLastInputInfo(ref last) && unchecked((uint)Environment.TickCount-last.Time)>=minutes*60000L;
    }

    internal static bool Fullscreen() => SHQueryUserNotificationState(out var state)==0 && state is 2 or 3 or 4 or 7;

    internal void SetShortcut(bool active)
    {
        if(disposed || active==ShortcutActive) return;
        if(active) ShortcutActive=RegisterHotKey(icon.Window,CaptureKey,0x4003,0x53);
        else if(UnregisterHotKey(icon.Window,CaptureKey)) ShortcutActive=false;
    }

    internal void NotifySaved()
    {
        if(!Active || disposed) return;
        var notice=icon;
        notice.Flags=16;
        notice.InfoFlags=1;
        notice.Title="Session Recovery";
        notice.Info="Automatic snapshot saved locally.";
        Shell_NotifyIconW(1,ref notice);
    }

    private const uint Callback = 0x8351;
    private readonly Procedure callback;
    private readonly Window owner;
    internal bool MonitorOnly { get; init; }
    internal void Notice(string message)
    {
        if(!Active || disposed) return;
        var notice=icon;
        notice.Flags=16;
        notice.InfoFlags=1;
        notice.Title="Session Recovery Studio";
        notice.Info=message;
        Shell_NotifyIconW(1,ref notice);
    }
    private readonly Action<int> invoke;
    private readonly Func<bool> paused;
    private readonly uint recreated;
    private NotifyData icon;
    private bool disposed, hidden;
    internal bool Active { get; private set; }
    private bool enabled;

    internal DesktopTray(Window owner, Action<int> invoke, Func<bool> paused)
    {
        this.owner = owner;
        this.invoke = invoke;
        this.paused = paused;
        callback = Handle;
        recreated = RegisterWindowMessageW("TaskbarCreated");
        icon = new NotifyData { Size = (uint)Marshal.SizeOf<NotifyData>(), Window = WinRT.Interop.WindowNative.GetWindowHandle(owner),
            Id = 17, Message = Callback, Flags = 7, Tip = "Session Recovery", Title = "", Info = "" };
        if (!SetWindowSubclass(icon.Window, callback, 4701, 0)) throw new IOException();
        owner.Closed += (_, _) => Dispose();
    }

    internal void Enable(bool value)
    {
        if (disposed) return;
        enabled = value;
        if (value && !Active)
        {
            if (icon.Icon == 0) icon.Icon = ExtractIconW(0, Environment.ProcessPath!, 0);
            Active = icon.Icon > 1 && Shell_NotifyIconW(0, ref icon);
            if (!Active && hidden) Show();
        }
        else if (!value && Active)
        {
            if (hidden) Show();
            Shell_NotifyIconW(2, ref icon);
            Active = false;
        }
        if (Active)
        {
            icon.Tip = paused() ? "Session Recovery · Paused" : "Session Recovery · Open Studio";
            Shell_NotifyIconW(1, ref icon);
        }
    }

    internal void Hide()
    {
        if (!Active || disposed) return;
        owner.AppWindow.Hide();
        hidden = true;
    }

    private void Show()
    {
        if (disposed) return;
        if(MonitorOnly) { invoke(1); return; }
        hidden = false;
        owner.AppWindow.Show();
        owner.Activate();
        SetForegroundWindow(icon.Window);
    }

    private void Menu()
    {
        if (disposed || !Active || !GetCursorPos(out var point)) return;
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        uint choice;
        try
        {
            AppendMenuW(menu, 0, 1, "Open Studio");
            if(!MonitorOnly) AppendMenuW(menu, 0, 2, "Review a capture…");
            bool isPaused = paused();
            var pauseAction = MonitorOnly && isPaused ? ResumeBackgroundCommand : PauseCommand;
            AppendMenuW(menu, 0, (nuint)pauseAction, isPaused ? "Resume protection" : "Pause protection");
            if(!MonitorOnly) AppendMenuW(menu, 0, 7, "Workspaces…");
            if(!MonitorOnly) AppendMenuW(menu, 0, 8, "Review last undo…");
            if(!MonitorOnly) AppendMenuW(menu, 0, 6, "Hibernate with checkpoint…");
            AppendMenuW(menu, 0, 4, MonitorOnly?"Stop background protection":"Quit");
            SetForegroundWindow(icon.Window);
            choice = TrackPopupMenu(menu, 0x102, point.X, point.Y, 0, icon.Window, 0);
        }
        finally { DestroyMenu(menu); }
        if (choice is 1 or 2 or 6 or 7 or 8) Show();
        if (choice is 2 or PauseCommand or ResumeBackgroundCommand or 4 or 6 or 7 or 8) invoke((int)choice);
    }

    private nint Handle(nint hwnd, uint msg, nuint wp, nint lp, nuint id, nuint context)
    {
        try
        {
            if(msg==0x16 && wp!=0) RecoveryStartup.End(); // WM_ENDSESSION after Windows confirms sign-out
            if(msg==0x312 && wp==CaptureKey && ShortcutActive)
            {
                owner.DispatcherQueue.TryEnqueue(()=>{ if(!disposed && ShortcutActive) { Show(); invoke(2); } });
                return 0;
            }
            if (msg == Callback && wp == icon.Id && Active)
            {
                if ((int)lp == 0x202) owner.DispatcherQueue.TryEnqueue(Show);
                if ((int)lp == 0x205) owner.DispatcherQueue.TryEnqueue(Menu);
                return 0;
            }
            if (msg == recreated && recreated != 0 && enabled)
            {
                Active = false;
                owner.DispatcherQueue.TryEnqueue(() => Enable(enabled));
            }
            if (msg == 0x218 && wp == 4) owner.DispatcherQueue.TryEnqueue(() => invoke(5));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return DefSubclassProc(hwnd, msg, wp, lp);
    }

    public void Dispose()
    {
        if (disposed) return;
        SetShortcut(false);
        disposed = true;
        if (Active) Shell_NotifyIconW(2, ref icon);
        RemoveWindowSubclass(icon.Window, callback, 4701);
        if (icon.Icon > 1) DestroyIcon(icon.Icon);
        Active = false;
    }
}
#endif
