Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------
# Native helpers
# ---------------------------------------------------------------------------

function Initialize-SRNativeSessionHelpers {
    # Lazy on purpose: compiling this 750-line helper dominated module import.
    # Studio, Restore and control-only commands do not need it until they
    # actually capture or privacy-scan the desktop.
    if ('SessionRecovery.WindowEnumerator' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SessionRecovery
{
    public sealed class WindowInfo
    {
        public IntPtr Handle;
        public uint ProcessId;
        public string ProcessName;
        public string Title;
        public string ClassName;
        public bool Visible;
        public bool Minimized;
        public bool Maximized;
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    public static class WindowEnumerator
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int DWMWA_CLOAKED = 14;

        private static readonly HashSet<string> IgnoredClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW",
            "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow",
            "TaskListThumbnailWnd", "DV2ControlHost", "MsgrIMEWindowClass",
            "SysShadow", "Button", "tooltips_class32", "#32768"
        };

        public static WindowInfo[] GetVisibleWindows()
        {
            List<WindowInfo> result = new List<WindowInfo>();
            uint ownPid = (uint)Process.GetCurrentProcess().Id;

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                try
                {
                    if (!IsWindowVisible(hWnd)) return true;

                    int titleLength = GetWindowTextLength(hWnd);
                    if (titleLength <= 0) return true;

                    int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                    if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                    int cloaked = 0;
                    if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                        return true;

                    StringBuilder titleBuilder = new StringBuilder(titleLength + 1);
                    GetWindowText(hWnd, titleBuilder, titleBuilder.Capacity);
                    string title = titleBuilder.ToString().Trim();
                    if (title.Length == 0) return true;

                    StringBuilder classBuilder = new StringBuilder(256);
                    GetClassName(hWnd, classBuilder, classBuilder.Capacity);
                    string className = classBuilder.ToString();
                    if (IgnoredClasses.Contains(className)) return true;

                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid == 0 || pid == ownPid) return true;

                    string processName = "";
                    try { processName = Process.GetProcessById((int)pid).ProcessName; }
                    catch { }

                    WindowInfo info = new WindowInfo();
                    info.Handle = hWnd;
                    info.ProcessId = pid;
                    info.ProcessName = processName;
                    info.Title = title;
                    info.ClassName = className;
                    info.Visible = true;
                    info.Minimized = IsIconic(hWnd);
                    info.Maximized = IsZoomed(hWnd);

                    RECT rect;
                    if (GetWindowRect(hWnd, out rect))
                    {
                        info.X = rect.Left;
                        info.Y = rect.Top;
                        info.Width = rect.Right - rect.Left;
                        info.Height = rect.Bottom - rect.Top;
                    }

                    result.Add(info);
                }
                catch
                {
                    // A window disappearing mid-enumeration must not abort the scan.
                }
                return true;
            }, IntPtr.Zero);

            return result.ToArray();
        }
    }

    // Restores captured window bounds. Placement happens on one background
    // thread so a slow-starting application never blocks the restore loop.
    public static class WindowPlacer
    {
        private sealed class Placement
        {
            public int ProcessId;
            public int X;
            public int Y;
            public int Width;
            public int Height;
            public bool Maximized;
            public DateTime Deadline;
        }

        private static readonly Queue<Placement> Queue = new Queue<Placement>();
        private static readonly object Lock = new object();
        private static Thread worker;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const int SW_MAXIMIZE = 3;
        private const int SW_RESTORE = 9;
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        public static void QueueProcessWindow(int processId, int timeoutMs, int x, int y, int width, int height, bool maximized)
        {
            if (width <= 0 || height <= 0) return;
            Placement placement = new Placement();
            placement.ProcessId = processId;
            placement.X = x;
            placement.Y = y;
            placement.Width = width;
            placement.Height = height;
            placement.Maximized = maximized;
            placement.Deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(500, timeoutMs));
            lock (Lock)
            {
                Queue.Enqueue(placement);
                if (worker == null)
                {
                    worker = new Thread(new ThreadStart(ProcessQueue));
                    worker.IsBackground = true;
                    worker.Start();
                }
            }
        }

        private static void ProcessQueue()
        {
            while (true)
            {
                Placement placement;
                lock (Lock)
                {
                    if (Queue.Count == 0)
                    {
                        // Clear the worker while still holding the lock so an
                        // enqueue cannot slip in between the empty check and
                        // the thread exiting, leaving an item stranded.
                        worker = null;
                        return;
                    }
                    placement = Queue.Dequeue();
                }

                IntPtr handle = IntPtr.Zero;
                while (DateTime.UtcNow < placement.Deadline)
                {
                    try
                    {
                        System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(placement.ProcessId);
                        process.Refresh();
                        if (process.MainWindowHandle != IntPtr.Zero)
                        {
                            handle = process.MainWindowHandle;
                            break;
                        }
                    }
                    catch
                    {
                        // The launcher process exited (for example a stub that
                        // hands off to an already-running instance).
                        break;
                    }
                    System.Threading.Thread.Sleep(150);
                }

                if (handle != IntPtr.Zero)
                {
                    // Give the window a moment to finish its own initial
                    // layout before moving it, and re-read the handle because
                    // some apps swap main windows while starting.
                    System.Threading.Thread.Sleep(250);
                    try
                    {
                        System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(placement.ProcessId);
                        process.Refresh();
                        if (process.MainWindowHandle != IntPtr.Zero) handle = process.MainWindowHandle;
                    }
                    catch { }
                    Apply(handle, placement.X, placement.Y, placement.Width, placement.Height, placement.Maximized);
                }
            }
        }

        private static void Apply(IntPtr hWnd, int x, int y, int width, int height, bool maximized)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                // Clamp into the current virtual screen so a window captured
                // on a monitor that no longer exists stays reachable.
                int screenLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
                int screenTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
                int screenWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
                int screenHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
                if (screenWidth > 0 && screenHeight > 0)
                {
                    // Keep the whole window on the virtual desktop. If the
                    // capture came from a larger monitor layout, shrink it
                    // before clamping its origin.
                    int maxWidth = screenWidth;
                    int maxHeight = screenHeight;
                    if (width > maxWidth) width = maxWidth;
                    if (height > maxHeight) height = maxHeight;
                    if (x < screenLeft) x = screenLeft;
                    if (y < screenTop) y = screenTop;
                    if (x > screenLeft + screenWidth - width) x = screenLeft + screenWidth - width;
                    if (y > screenTop + screenHeight - height) y = screenTop + screenHeight - height;
                }
                if (IsIconic(hWnd)) ShowWindow(hWnd, SW_RESTORE);
                SetWindowPos(hWnd, IntPtr.Zero, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
                if (maximized) ShowWindow(hWnd, SW_MAXIMIZE);
            }
            catch
            {
                // Positioning is best-effort; the app still opened.
            }
        }
    }

    public static class CommandLineSplitter
    {
        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static string[] Split(string commandLine)
        {
            if (String.IsNullOrWhiteSpace(commandLine)) return new string[0];
            int argc;
            IntPtr argv = CommandLineToArgvW(commandLine, out argc);
            if (argv == IntPtr.Zero) return new string[0];
            try
            {
                string[] result = new string[argc];
                for (int i = 0; i < argc; i++)
                {
                    IntPtr ptr = Marshal.ReadIntPtr(argv, i * IntPtr.Size);
                    result[i] = Marshal.PtrToStringUni(ptr);
                }
                return result;
            }
            finally
            {
                LocalFree(argv);
            }
        }
    }

    public sealed class SessionTab
    {
        public int WindowId;
        public int TabId;
        public int TabOrder;
        public int VisualIndex;
        public bool Pinned;
        public string Url;
        public string Title;
    }

    public static class SessionFileReader
    {
        // Reads every closed-tab record (command 16) from a Chromium session
        // file. Each record carries the tab id and the time the tab was closed
        // in microseconds since the Windows epoch, so callers can tell whether
        // a tab was closed before or after a given History row.
        public static long[] ReadClosedTabTimes(byte[] data)
        {
            List<long> closed = new List<long>();
            if (data == null || data.Length < 8) return closed.ToArray();
            if (data[0] != (byte)'S' || data[1] != (byte)'N' || data[2] != (byte)'S' || data[3] != (byte)'S')
                return closed.ToArray();

            int pos = 8;
            while (pos + 2 <= data.Length)
            {
                int size = data[pos] | (data[pos + 1] << 8);
                pos += 2;
                if (size < 1 || pos + size > data.Length) break;
                int content = pos + 1;
                int contentLength = size - 1;
                byte command = data[pos];
                pos += size;
                if (command != 16 || contentLength < 16) continue;
                try
                {
                    // TabClosed layout: [tabId(4)][pad(4)][close time in
                    // Windows-epoch microseconds at +8]. The old code read
                    // +4 (padding, garbage) and returned Windows-epoch
                    // milliseconds, while every caller compares against
                    // Unix-epoch milliseconds - an 11.6 billion millisecond
                    // skew that made the recently-closed filter match
                    // nothing.
                    long micros = BitConverter.ToInt64(data, content + 8);
                    if (micros > 0) closed.Add((long)(micros / 1000) - 11644473600000L);
                }
                catch { }
            }
            return closed.ToArray();
        }

        private sealed class Navigation
        {
            public int Index;
            public string Url;
            public string Title;
        }

        private sealed class TabState
        {
            public int TabId;
            public int WindowId;
            public int VisualIndex;
            public int SelectedIndex;
            public int Order;
            public bool Pinned;
            public bool Closed;
            public SortedDictionary<int, Navigation> Navigations = new SortedDictionary<int, Navigation>();
        }

        private sealed class WindowState
        {
            public int WindowId;
            public int Type;
            public int Order;
            public bool Closed;
        }

        public static SessionTab[] ReadFile(string path)
        {
            using (System.IO.FileStream fs = new System.IO.FileStream(
                path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
            {
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
                {
                    fs.CopyTo(ms);
                    return Parse(ms.ToArray());
                }
            }
        }

        public static SessionTab[] Parse(byte[] data)
        {
            List<SessionTab> result = new List<SessionTab>();
            if (data == null || data.Length < 8) return result.ToArray();
            if (data[0] != (byte)'S' || data[1] != (byte)'N' || data[2] != (byte)'S' || data[3] != (byte)'S')
                return result.ToArray();

            Dictionary<int, TabState> tabs = new Dictionary<int, TabState>();
            Dictionary<int, WindowState> windows = new Dictionary<int, WindowState>();
            int order = 0;
            int pos = 8;

            while (pos + 2 <= data.Length)
            {
                int size = data[pos] | (data[pos + 1] << 8);
                pos += 2;
                if (size < 1 || pos + size > data.Length) break;
                int contentStart = pos;
                int contentLength = size - 1;
                byte command = data[pos];
                int content = pos + 1;
                pos += size;

                try
                {
                    switch (command)
                    {
                        case 0: // SetTabWindow: window_id, tab_id
                        {
                            if (contentLength < 8) break;
                            int windowId = BitConverter.ToInt32(data, content);
                            int tabId = BitConverter.ToInt32(data, content + 4);
                            TabState tab = GetTab(tabs, tabId, ref order);
                            tab.WindowId = windowId;
                            if (!windows.ContainsKey(windowId))
                                windows[windowId] = new WindowState { WindowId = windowId, Order = order++ };
                            break;
                        }
                        case 2: // SetTabIndexInWindow: tab_id, visual index
                        {
                            if (contentLength < 8) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            TabState tab = GetTab(tabs, tabId, ref order);
                            tab.VisualIndex = BitConverter.ToInt32(data, content + 4);
                            break;
                        }
                        case 5: // legacy prune from back: tab_id, index
                        {
                            if (contentLength < 8) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            int index = BitConverter.ToInt32(data, content + 4);
                            TabState tab = GetTab(tabs, tabId, ref order);
                            List<int> remove = new List<int>();
                            foreach (int key in tab.Navigations.Keys)
                                if (key >= index) remove.Add(key);
                            foreach (int key in remove) tab.Navigations.Remove(key);
                            break;
                        }
                        case 6: // UpdateTabNavigation: pickle size, tab_id, index, url, title16
                        {
                            if (contentLength < 16) break;
                            // This command's content is a serialized base::Pickle,
                            // including its leading 4-byte payload size. All
                            // alignment inside a Pickle is relative to the start
                            // of its payload, not to the file offset.
                            int payload = content + 4;
                            int commandEnd = contentStart + size;
                            int offset = payload;
                            int tabId = BitConverter.ToInt32(data, offset); offset += 4;
                            int navIndex = BitConverter.ToInt32(data, offset); offset += 4;
                            string url = ReadString(data, ref offset, payload, commandEnd);
                            string title = ReadString16(data, ref offset, payload, commandEnd);
                            TabState tab = GetTab(tabs, tabId, ref order);
                            Navigation nav = new Navigation();
                            nav.Index = navIndex;
                            nav.Url = url;
                            nav.Title = title;
                            tab.Navigations[navIndex] = nav;
                            break;
                        }
                        case 7: // SetSelectedNavigationIndex: tab_id, index
                        {
                            if (contentLength < 8) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            int index = BitConverter.ToInt32(data, content + 4);
                            GetTab(tabs, tabId, ref order).SelectedIndex = index;
                            break;
                        }
                        case 9: // SetWindowType: window_id, type
                        {
                            if (contentLength < 8) break;
                            int windowId = BitConverter.ToInt32(data, content);
                            WindowState window = GetWindow(windows, windowId, ref order);
                            window.Type = BitConverter.ToInt32(data, content + 4);
                            break;
                        }
                        case 11: // legacy prune from front: tab_id, count
                        {
                            if (contentLength < 8) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            int count = BitConverter.ToInt32(data, content + 4);
                            PruneRange(GetTab(tabs, tabId, ref order), 0, count);
                            break;
                        }
                        case 12: // SetPinnedState: tab_id, bool
                        {
                            if (contentLength < 5) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            GetTab(tabs, tabId, ref order).Pinned = data[content + 4] != 0;
                            break;
                        }
                        case 16: // TabClosed: tab_id, close time
                        {
                            if (contentLength < 4) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            TabState tab;
                            if (tabs.TryGetValue(tabId, out tab)) tab.Closed = true;
                            break;
                        }
                        case 17: // WindowClosed: window_id, close time
                        {
                            if (contentLength < 4) break;
                            int windowId = BitConverter.ToInt32(data, content);
                            WindowState window;
                            if (windows.TryGetValue(windowId, out window)) window.Closed = true;
                            break;
                        }
                        case 24: // TabNavigationPathPruned: tab_id, index, count
                        {
                            if (contentLength < 12) break;
                            int tabId = BitConverter.ToInt32(data, content);
                            int index = BitConverter.ToInt32(data, content + 4);
                            int count = BitConverter.ToInt32(data, content + 8);
                            PruneRange(GetTab(tabs, tabId, ref order), index, count);
                            break;
                        }
                        default:
                            break;
                    }
                }
                catch
                {
                    // A malformed command should not discard commands that were
                    // parsed successfully before it. Keep going.
                }

                // Keep the next iteration aligned even if we jumped past the
                // content due to an exception.
                pos = contentStart + size;
            }

            List<TabState> orderedTabs = new List<TabState>();
            foreach (TabState tab in tabs.Values)
            {
                if (tab.Closed || tab.WindowId == 0 || tab.Navigations.Count == 0) continue;
                WindowState window;
                if (!windows.TryGetValue(tab.WindowId, out window)) continue;
                if (window.Closed || window.Type == 4) continue;
                orderedTabs.Add(tab);
            }

            orderedTabs.Sort(delegate(TabState a, TabState b)
            {
                int cmp = a.WindowId.CompareTo(b.WindowId);
                if (cmp != 0) return cmp;
                cmp = a.VisualIndex.CompareTo(b.VisualIndex);
                if (cmp != 0) return cmp;
                return a.Order.CompareTo(b.Order);
            });

            foreach (TabState tab in orderedTabs)
            {
                Navigation selected = FindNavigation(tab);
                if (selected == null || String.IsNullOrWhiteSpace(selected.Url)) continue;

                SessionTab output = new SessionTab();
                output.WindowId = tab.WindowId;
                output.TabId = tab.TabId;
                output.TabOrder = tab.Order;
                output.VisualIndex = tab.VisualIndex;
                output.Pinned = tab.Pinned;
                output.Url = selected.Url;
                output.Title = selected.Title;
                result.Add(output);
            }

            return result.ToArray();
        }

        private static TabState GetTab(Dictionary<int, TabState> tabs, int id, ref int order)
        {
            TabState tab;
            if (!tabs.TryGetValue(id, out tab))
            {
                tab = new TabState();
                tab.TabId = id;
                tab.Order = order++;
                tabs[id] = tab;
            }
            return tab;
        }

        private static WindowState GetWindow(Dictionary<int, WindowState> windows, int id, ref int order)
        {
            WindowState window;
            if (!windows.TryGetValue(id, out window))
            {
                window = new WindowState();
                window.WindowId = id;
                window.Order = order++;
                windows[id] = window;
            }
            return window;
        }

        private static Navigation FindNavigation(TabState tab)
        {
            Navigation nav;
            if (tab.Navigations.TryGetValue(tab.SelectedIndex, out nav)) return nav;
            foreach (Navigation candidate in tab.Navigations.Values)
            {
                if (candidate.Index >= tab.SelectedIndex) return candidate;
            }
            if (tab.Navigations.Count == 0) return null;
            Navigation last = null;
            foreach (Navigation candidate in tab.Navigations.Values) last = candidate;
            return last;
        }

        private static void PruneRange(TabState tab, int index, int count)
        {
            if (count <= 0) return;
            List<int> remove = new List<int>();
            foreach (int key in tab.Navigations.Keys)
                if (key >= index && key < index + count) remove.Add(key);
            foreach (int key in remove) tab.Navigations.Remove(key);

            SortedDictionary<int, Navigation> shifted = new SortedDictionary<int, Navigation>();
            foreach (Navigation nav in tab.Navigations.Values)
            {
                int newIndex = nav.Index;
                if (newIndex >= index + count) newIndex -= count;
                nav.Index = newIndex;
                shifted[newIndex] = nav;
            }
            tab.Navigations = shifted;
        }

        private static int Align4(int value)
        {
            return (value + 3) & ~3;
        }

        private static string ReadString(byte[] data, ref int offset, int baseOffset, int endOffset)
        {
            if (offset + 4 > endOffset) throw new InvalidOperationException();
            int length = BitConverter.ToInt32(data, offset);
            offset += 4;
            if (length < 0 || offset + length > endOffset) throw new InvalidOperationException();
            string value = Encoding.UTF8.GetString(data, offset, length);
            offset = baseOffset + Align4(offset - baseOffset + length);
            if (offset > endOffset) throw new InvalidOperationException();
            return value;
        }

        private static string ReadString16(byte[] data, ref int offset, int baseOffset, int endOffset)
        {
            if (offset + 4 > endOffset) throw new InvalidOperationException();
            int chars = BitConverter.ToInt32(data, offset);
            offset += 4;
            if (chars < 0 || offset + chars * 2 > endOffset) throw new InvalidOperationException();
            string value = Encoding.Unicode.GetString(data, offset, chars * 2);
            offset = baseOffset + Align4(offset - baseOffset + chars * 2);
            if (offset > endOffset) throw new InvalidOperationException();
            return value;
        }
    }

    public static class MozLz4
    {
        public static byte[] Decompress(byte[] source)
        {
            if (source == null || source.Length < 12)
                throw new InvalidOperationException("Not a mozLz4 file.");
            if (!(source[0] == (byte)'m' && source[1] == (byte)'o' && source[2] == (byte)'z' &&
                  source[3] == (byte)'L' && source[4] == (byte)'z' && source[5] == (byte)'4' &&
                  source[6] == (byte)'0' && source[7] == 0))
                throw new InvalidOperationException("Not a mozLz4 file.");

            int expected = BitConverter.ToInt32(source, 8);
            if (expected <= 0 || expected > 256 * 1024 * 1024)
                throw new InvalidOperationException("Invalid mozLz4 output size.");

            byte[] output = new byte[expected];
            int ip = 12;
            int op = 0;

            while (ip < source.Length)
            {
                int token = source[ip++];
                int literals = token >> 4;
                if (literals == 15)
                {
                    int b;
                    do { b = source[ip++]; literals += b; } while (b == 255 && ip < source.Length);
                }
                if (op + literals > output.Length || ip + literals > source.Length)
                    throw new InvalidOperationException("Corrupt mozLz4 data.");
                Array.Copy(source, ip, output, op, literals);
                ip += literals;
                op += literals;

                if (ip >= source.Length) break;
                if (ip + 2 > source.Length) throw new InvalidOperationException("Corrupt mozLz4 data.");

                int distance = source[ip] | (source[ip + 1] << 8);
                ip += 2;
                if (distance <= 0 || distance > op) throw new InvalidOperationException("Corrupt mozLz4 data.");

                int match = token & 15;
                if (match == 15)
                {
                    int b;
                    do { b = source[ip++]; match += b; } while (b == 255 && ip < source.Length);
                }
                match += 4;
                if (op + match > output.Length) throw new InvalidOperationException("Corrupt mozLz4 data.");

                int matchPos = op - distance;
                for (int i = 0; i < match; i++) output[op++] = output[matchPos++];
            }

            if (op != expected) Array.Resize(ref output, op);
            return output;
        }
    }
}
'@ -ErrorAction Stop
}

# Modern Chromium browsers keep their session files locked, lazily flushed,
# or completely empty while the browser is running. Read the live tab strip
# through UI Automation and combine it with the local History database when
# the structured session file has nothing useful. This is deliberately a
# fallback: session files remain the exact source whenever they are available.
function Initialize-SRBrowserUiAutomation {
    # Kept lazy for the same reason as the window enumerator. The current
    # capture paths use browser session files first; call this explicitly
    # before using the UI Automation fallback.
    if ('SessionRecovery.BrowserUiAutomation' -as [type]) { return }
    try {
        Add-Type -AssemblyName UIAutomationClient -ErrorAction Stop
        Add-Type -AssemblyName UIAutomationTypes -ErrorAction Stop
        $uiaReferences = @(
            [System.Windows.Automation.AutomationElement].Assembly.Location,
            [System.Windows.Automation.ControlType].Assembly.Location,
            'System.Core'
        )
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace SessionRecovery
{
    public sealed class BrowserUiTab
    {
        public string Title;
        public bool Selected;
    }

    public sealed class BrowserUiInfo
    {
        public BrowserUiTab[] Tabs = new BrowserUiTab[0];
        public string CurrentUrl = "";
        public bool HasTabStrip;
        public string Error = "";
    }

    public static class BrowserUiAutomation
    {
        public static BrowserUiInfo Read(IntPtr hwnd, int timeoutMs)
        {
            if (hwnd == IntPtr.Zero) return new BrowserUiInfo();
            try
            {
                Task<BrowserUiInfo> task = Task.Factory.StartNew<BrowserUiInfo>(delegate { return ReadCore(hwnd); });
                if (!task.Wait(timeoutMs))
                {
                    BrowserUiInfo timedOut = new BrowserUiInfo();
                    timedOut.Error = "timeout";
                    return timedOut;
                }
                return task.Result;
            }
            catch (Exception ex)
            {
                BrowserUiInfo failed = new BrowserUiInfo();
                failed.Error = ex.Message;
                return failed;
            }
        }

        private static BrowserUiInfo ReadCore(IntPtr hwnd)
        {
            BrowserUiInfo info = new BrowserUiInfo();
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root == null) return info;

            List<BrowserUiTab> tabs = new List<BrowserUiTab>();
            Condition tabCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
            AutomationElementCollection foundTabs = root.FindAll(TreeScope.Descendants, tabCondition);
            foreach (AutomationElement tab in foundTabs)
            {
                try
                {
                    string name = tab.Current.Name ?? "";
                    if (name.Length == 0) continue;

                    // Chrome appends live memory/audio status to the accessible
                    // tab name. It is not part of the page title.
                    int suffix = name.IndexOf(" - Memory usage", StringComparison.OrdinalIgnoreCase);
                    if (suffix > 0) name = name.Substring(0, suffix).Trim();
                    suffix = name.IndexOf(" - Audio playing", StringComparison.OrdinalIgnoreCase);
                    if (suffix > 0) name = name.Substring(0, suffix).Trim();
                    suffix = name.IndexOf(" - Muted", StringComparison.OrdinalIgnoreCase);
                    if (suffix > 0) name = name.Substring(0, suffix).Trim();

                    bool selected = false;
                    try
                    {
                        SelectionItemPattern selection = (SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern);
                        if (selection != null) selected = selection.Current.IsSelected;
                    }
                    catch { }

                    BrowserUiTab item = new BrowserUiTab();
                    item.Title = name;
                    item.Selected = selected;
                    tabs.Add(item);
                }
                catch { }
            }

            info.Tabs = tabs.ToArray();
            info.HasTabStrip = tabs.Count > 0;

            try
            {
                Condition editCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, editCondition);
                foreach (AutomationElement edit in edits)
                {
                    try
                    {
                        string name = edit.Current.Name ?? "";
                        if (name.IndexOf("address", StringComparison.OrdinalIgnoreCase) < 0 &&
                            name.IndexOf("search", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        ValuePattern value = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
                        if (value == null) continue;
                        string current = value.Current.Value ?? "";
                        if (!String.IsNullOrWhiteSpace(current))
                        {
                            info.CurrentUrl = current.Trim();
                            break;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            return info;
        }
    }

    public sealed class ChromiumHistoryEntry
    {
        public string Url;
        public string Title;
        public DateTime LastVisit;
    }

    public static class ChromiumHistory
    {
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        public static ChromiumHistoryEntry[] ReadRecent(string profileDirectory, DateTime notBefore, int max)
        {
            if (max < 1) max = 40;
            if (notBefore == DateTime.MinValue) notBefore = DateTime.UtcNow.AddHours(-24);

            string historyPath = System.IO.Path.Combine(profileDirectory, "History");
            if (!System.IO.File.Exists(historyPath)) return new ChromiumHistoryEntry[0];

            List<ChromiumHistoryEntry> entries = new List<ChromiumHistoryEntry>();
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SessionRecovery", "history-" + Guid.NewGuid().ToString("N"));
            try
            {
                System.IO.Directory.CreateDirectory(tempDir);
                string copyPath = System.IO.Path.Combine(tempDir, "History");
                CopyShared(historyPath, copyPath);
                foreach (string suffix in new string[] { "-wal", "-shm" })
                {
                    string sidecar = historyPath + suffix;
                    if (System.IO.File.Exists(sidecar)) CopyShared(sidecar, copyPath + suffix);
                }
                entries = Query(copyPath, notBefore, max);
            }
            catch { }
            finally
            {
                try { System.IO.Directory.Delete(tempDir, true); } catch { }
            }

            if (entries.Count == 0)
            {
                try { entries = RawScan(historyPath, max); } catch { }
            }
            return entries.ToArray();
        }

        private static void CopyShared(string source, string destination)
        {
            using (System.IO.FileStream input = new System.IO.FileStream(source, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
            using (System.IO.FileStream output = new System.IO.FileStream(destination, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
            {
                input.CopyTo(output);
            }
        }

        private static List<ChromiumHistoryEntry> Query(string path, DateTime notBefore, int max)
        {
            List<ChromiumHistoryEntry> result = new List<ChromiumHistoryEntry>();
            IntPtr db;
            IntPtr stmt;
            int rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 1, IntPtr.Zero);
            if (rc != 0) return result;
            try
            {
                string sql = "SELECT url, title, last_visit_time FROM urls ORDER BY last_visit_time DESC LIMIT 1200";
                rc = sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out stmt, IntPtr.Zero);
                if (rc != 0) return result;
                try
                {
                    HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while (sqlite3_step(stmt) == 100 && result.Count < max)
                    {
                        string url = ColumnText(stmt, 0).Trim();
                        string title = ColumnText(stmt, 1).Trim();
                        long raw = sqlite3_column_int64(stmt, 2);
                        if (raw <= 0) continue;

                        DateTime visited;
                        try { visited = DateTime.FromFileTimeUtc(raw * 10); }
                        catch { continue; }
                        if (visited < notBefore) continue;
                        if (!IsRestorableUrl(url)) continue;
                        if (!seen.Add(url)) continue;

                        ChromiumHistoryEntry entry = new ChromiumHistoryEntry();
                        entry.Url = url;
                        entry.Title = title;
                        entry.LastVisit = visited;
                        result.Add(entry);
                    }
                }
                finally { sqlite3_finalize(stmt); }
            }
            finally { sqlite3_close(db); }
            return result;
        }

        private static List<ChromiumHistoryEntry> RawScan(string path, int max)
        {
            List<ChromiumHistoryEntry> result = new List<ChromiumHistoryEntry>();
            byte[] bytes;
            using (System.IO.FileStream input = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
            using (System.IO.MemoryStream memory = new System.IO.MemoryStream())
            {
                input.CopyTo(memory);
                bytes = memory.ToArray();
            }

            string text = Encoding.UTF8.GetString(bytes);
            MatchCollection matches = Regex.Matches(text, @"(?i)(?:https?|file)://[^\x00-\x20\x7f""'<>]+");
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in matches)
            {
                string url = match.Value.TrimEnd(')', ']', '}', '.', ',', ';');
                if (!IsRestorableUrl(url)) continue;
                if (url.Length > 2048) continue;
                if (!seen.Add(url)) continue;
                ChromiumHistoryEntry entry = new ChromiumHistoryEntry();
                entry.Url = url;
                entry.Title = "";
                entry.LastVisit = DateTime.UtcNow;
                result.Add(entry);
                if (result.Count >= max) break;
            }
            return result;
        }

        private static string ColumnText(IntPtr stmt, int column)
        {
            IntPtr pointer = sqlite3_column_text(stmt, column);
            if (pointer == IntPtr.Zero) return "";
            int length = sqlite3_column_bytes(stmt, column);
            if (length <= 0) return "";
            byte[] bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        private static bool IsRestorableUrl(string url)
        {
            if (String.IsNullOrWhiteSpace(url)) return false;
            if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                  url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))) return false;
            if (url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) && url.Length < 24) return false;
            return true;
        }
    }
}
'@ -ReferencedAssemblies $uiaReferences -ErrorAction Stop
    } catch {
        # UI Automation or winsqlite3 is unavailable. Session files remain the
        # primary source and the rest of Session Recovery keeps working.
    }
}

# ---------------------------------------------------------------------------
# Paths, configuration and logging
# ---------------------------------------------------------------------------

$script:SRRoot = if ($env:SESSIONRECOVERY_HOME) {
    $env:SESSIONRECOVERY_HOME
} else {
    Join-Path $env:LOCALAPPDATA 'SessionRecovery'
}

$script:SRSnapshotDir = Join-Path $script:SRRoot 'snapshots'
$script:SRLogDir = Join-Path $script:SRRoot 'logs'
$script:SRConfigPath = Join-Path $script:SRRoot 'config.json'
$script:SRInstallIdPath = Join-Path $script:SRRoot 'installation.id'
$script:SRInstallationId = $null
$script:SRPausePath = Join-Path $script:SRRoot 'paused.json'
$script:SRShutdownAttemptPath = Join-Path $script:SRRoot 'shutdown-attempt.json'
$script:SRShutdownHistoryPath = Join-Path $script:SRRoot 'shutdown-history.json'

function Get-SRRoot { $script:SRRoot }
function Get-SRSnapshotDirectory { $script:SRSnapshotDir }
function Get-SRLogDirectory { $script:SRLogDir }
function Get-SRConfigPath { $script:SRConfigPath }
function Get-SRPausePath { $script:SRPausePath }

function Get-SRSnapshotPause {
    # Pause is persisted in the data folder, not only in the tray process.
    # The scheduled task runs in a separate process, so it can only honor the
    # Pause menu if both sides read the same marker.
    $result = [pscustomobject]@{ Paused = $false; ResumeAt = $null; PausedAt = $null }
    if (-not (Test-Path -LiteralPath $script:SRPausePath -PathType Leaf)) { return $result }
    $marker = $null
    try {
        $marker = Get-Content -LiteralPath $script:SRPausePath -Raw -ErrorAction Stop | ConvertFrom-Json
    } catch {
        # A torn marker must not silently disable protection forever.
        try { Write-SRLog -Level WARN -Message ('Ignoring unreadable pause marker: {0}' -f $_.Exception.Message) } catch { }
        return $result
    }
    if ($null -eq $marker) { return $result }
    $pausedProperty = $marker.PSObject.Properties['paused']
    if ($null -eq $pausedProperty -or -not [bool]$pausedProperty.Value) { return $result }
    $resumeProperty = $marker.PSObject.Properties['resumeAt']
    if ($null -ne $resumeProperty -and -not [string]::IsNullOrWhiteSpace([string]$resumeProperty.Value)) {
        $resumeAt = [datetime]::MinValue
        if ([datetime]::TryParse([string]$resumeProperty.Value, [System.Globalization.CultureInfo]::InvariantCulture,
                [System.Globalization.DateTimeStyles]::RoundtripKind, [ref]$resumeAt)) {
            # Compare in UTC, then hand the tray a local time so its timer
            # arithmetic works regardless of the machine's time zone.
            if ($resumeAt.Kind -eq [System.DateTimeKind]::Unspecified) {
                $resumeAt = [datetime]::SpecifyKind($resumeAt, [System.DateTimeKind]::Utc)
            }
            $resumeAtUtc = $resumeAt.ToUniversalTime()
            if ($resumeAtUtc -le [datetime]::UtcNow) {
                # Timed pauses expire even if the tray is not running.
                try { Remove-Item -LiteralPath $script:SRPausePath -Force -ErrorAction SilentlyContinue } catch { }
                return $result
            }
            $result.ResumeAt = $resumeAtUtc.ToLocalTime()
        }
    }
    # When the pause started, so every place that shows it can say "since X".
    # Older markers have no timestamp; PausedAt then stays null.
    $pausedAtProperty = $marker.PSObject.Properties['pausedAt']
    if ($null -ne $pausedAtProperty -and -not [string]::IsNullOrWhiteSpace([string]$pausedAtProperty.Value)) {
        $pausedAt = [datetime]::MinValue
        if ([datetime]::TryParse([string]$pausedAtProperty.Value, [System.Globalization.CultureInfo]::InvariantCulture,
                [System.Globalization.DateTimeStyles]::RoundtripKind, [ref]$pausedAt)) {
            if ($pausedAt.Kind -eq [System.DateTimeKind]::Unspecified) {
                $pausedAt = [datetime]::SpecifyKind($pausedAt, [System.DateTimeKind]::Utc)
            }
            $result.PausedAt = $pausedAt.ToUniversalTime().ToLocalTime()
        }
    }
    $result.Paused = $true
    return $result
}

function Write-SRMarkerFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][object]$Payload
    )
    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory) -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    $tempPath = $Path + '.tmp'
    try {
        $json = $Payload | ConvertTo-Json
        [System.IO.File]::WriteAllText($tempPath, $json, (New-Object System.Text.UTF8Encoding($false)))
        if (Test-Path -LiteralPath $Path -PathType Leaf) {
            # File.Replace needs a real backup path on .NET Framework; passing
            # null throws "The path is not of a legal form".
            $backupPath = $Path + '.bak'
            if (Test-Path -LiteralPath $backupPath) { Remove-Item -LiteralPath $backupPath -Force }
            [System.IO.File]::Replace($tempPath, $Path, $backupPath)
            try { Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue } catch { }
        } else {
            [System.IO.File]::Move($tempPath, $Path)
        }
    } catch {
        try { Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue } catch { }
        throw
    }
}

function Set-SRSnapshotPause {
    param([switch]$Paused, [Nullable[datetime]]$ResumeAt)
    if (-not $Paused) {
        try { Remove-Item -LiteralPath $script:SRPausePath -Force -ErrorAction SilentlyContinue } catch { }
        return
    }
    $payload = [ordered]@{ paused = $true; pausedAt = (Get-Date).ToUniversalTime().ToString('o'); resumeAt = $null }
    if ($null -ne $ResumeAt) {
        $payload.resumeAt = ([datetime]$ResumeAt).ToUniversalTime().ToString('o')
    }
    Write-SRMarkerFile -Path $script:SRPausePath -Payload $payload
}

function Get-SRShutdownAttemptPath { $script:SRShutdownAttemptPath }

function Start-SRShutdownAttempt {
    # Windows can terminate the process as soon as it acknowledges the end
    # session. Write a marker before capture starts, so the next start can tell
    # a completed shutdown snapshot from one that never reached disk.
    $startedAt = (Get-Date).ToUniversalTime().ToString('o')
    $payload = [ordered]@{
        startedAt = $startedAt
        completed = $false
        path      = $null
    }
    try { Write-SRMarkerFile -Path $script:SRShutdownAttemptPath -Payload $payload } catch { }
    try { Write-SRLog -Message ('Shutdown snapshot attempt started at {0}.' -f $startedAt) } catch { }
}

function Complete-SRShutdownAttempt {
    param([string]$Path)
    try {
        $payload = [ordered]@{
            startedAt = $null
            completed = $true
            path      = [string]$Path
            at        = (Get-Date).ToUniversalTime().ToString('o')
        }
        Write-SRMarkerFile -Path $script:SRShutdownAttemptPath -Payload $payload
    } catch { }
}

function Clear-SRShutdownAttempt { try { Remove-Item -LiteralPath $script:SRShutdownAttemptPath -Force -ErrorAction SilentlyContinue } catch { } }

function Get-SRShutdownHistoryLimit { 20 }

function Add-SRShutdownHistory {
    # One entry per shutdown attempt, newest last, trimmed to the last 20.
    # A small JSON array: it is read by Diagnostics, never by the capture path.
    param(
        [Parameter(Mandatory = $true)][bool]$Completed,
        [string]$At = ''
    )
    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($existing in @(Read-SRShutdownHistory)) { $entries.Add($existing) }
    if ([string]::IsNullOrWhiteSpace($At)) { $At = (Get-Date).ToUniversalTime().ToString('o') }
    $entries.Add([pscustomobject]@{ at = $At; completed = [bool]$Completed })
    $limit = Get-SRShutdownHistoryLimit
    if ($entries.Count -gt $limit) { $entries.RemoveRange(0, $entries.Count - $limit) }
    # ConvertTo-Json unrolls a one-item array; wrap explicitly so it stays an array.
    $payload = [ordered]@{ entries = @($entries.ToArray()) }
    Write-SRMarkerFile -Path $script:SRShutdownHistoryPath -Payload $payload
}

function Read-SRShutdownHistory {
    # Tolerant reader: a missing or damaged file is simply "no history".
    if (-not (Test-Path -LiteralPath $script:SRShutdownHistoryPath -PathType Leaf)) { return @() }
    try {
        $parsed = Get-Content -LiteralPath $script:SRShutdownHistoryPath -Raw -ErrorAction Stop | ConvertFrom-Json
        $entriesProperty = $parsed.PSObject.Properties['entries']
        if ($null -eq $entriesProperty) { return @() }
        $rows = New-Object System.Collections.Generic.List[object]
        foreach ($entry in @($entriesProperty.Value)) {
            if ($null -eq $entry) { continue }
            $completedProperty = $entry.PSObject.Properties['completed']
            if ($null -eq $completedProperty) { continue }
            $atProperty = $entry.PSObject.Properties['at']
            $rows.Add([pscustomobject]@{
                at        = if ($null -ne $atProperty) { [string]$atProperty.Value } else { '' }
                completed = [bool]$completedProperty.Value
            })
        }
        $limit = Get-SRShutdownHistoryLimit
        if ($rows.Count -gt $limit) { $rows.RemoveRange(0, $rows.Count - $limit) }
        return @($rows.ToArray())
    } catch {
        try { Write-SRLog -Level WARN -Message ('Ignoring unreadable shutdown history: {0}' -f $_.Exception.Message) } catch { }
        return @()
    }
}

function Get-SRShutdownHistorySummary {
    # Saved / not saved over the recorded shutdowns, for Diagnostics.
    $entries = @(Read-SRShutdownHistory)
    $saved = @($entries | Where-Object { $_.completed }).Count
    return [pscustomobject]@{
        Total    = $entries.Count
        Saved    = $saved
        NotSaved = ($entries.Count - $saved)
        Limit    = (Get-SRShutdownHistoryLimit)
        LastAt   = if ($entries.Count -gt 0) { [string]$entries[$entries.Count - 1].at } else { '' }
        LastSaved = if ($entries.Count -gt 0) { [bool]$entries[$entries.Count - 1].completed } else { $false }
    }
}

function Get-SRLastShutdownCapture {
    # Called once at tray start: reports whether the previous shutdown got its
    # final snapshot, so the success rate is observable instead of assumed.
    if (-not (Test-Path -LiteralPath $script:SRShutdownAttemptPath -PathType Leaf)) { return $null }
    $marker = $null
    try { $marker = Get-Content -LiteralPath $script:SRShutdownAttemptPath -Raw -ErrorAction Stop | ConvertFrom-Json } catch {
        try { Write-SRLog -Level WARN -Message 'The previous shutdown attempt marker was unreadable.' } catch { }
        return $null
    }
    if ($null -eq $marker) { return $null }
    $completedProperty = $marker.PSObject.Properties['completed']
    $completed = ($null -ne $completedProperty -and [bool]$completedProperty.Value)
    $pathProperty = $marker.PSObject.Properties['path']
    $path = if ($null -ne $pathProperty) { [string]$pathProperty.Value } else { '' }
    # Keep the outcome: the marker itself is cleared right after this call, so
    # without a history only a log line would remain.
    $stamp = ''
    foreach ($name in @('at', 'startedAt')) {
        $stampProperty = $marker.PSObject.Properties[$name]
        if ($null -ne $stampProperty -and -not [string]::IsNullOrWhiteSpace([string]$stampProperty.Value)) {
            $stamp = [string]$stampProperty.Value
            break
        }
    }
    try { Add-SRShutdownHistory -Completed $completed -At $stamp } catch {
        try { Write-SRLog -Level WARN -Message ('Could not record the shutdown outcome: {0}' -f $_.Exception.Message) } catch { }
    }
    try {
        if ($completed) {
            Write-SRLog -Message ('Previous shutdown snapshot completed: {0}' -f $path)
        } else {
            Write-SRLog -Level WARN -Message 'Previous shutdown snapshot was not written before Windows ended the process.'
        }
    } catch { }
    return [pscustomobject]@{ Completed = $completed; Path = $path }
}

function Get-SRInstallationId {
    # Snapshots carry this per-install ID as provenance. A file that was
    # copied into the snapshot folder by hand, imported from another PC or
    # created by a previous install has no matching ID and is treated as
    # untrusted at restore time. The ID is not a secret; it only separates
    # snapshots this installation created from everything else.
    if (-not [string]::IsNullOrWhiteSpace($script:SRInstallationId)) {
        return [string]$script:SRInstallationId
    }
    $candidate = ''
    try {
        if (Test-Path -LiteralPath $script:SRInstallIdPath -PathType Leaf) {
            $candidate = ([string](Get-Content -LiteralPath $script:SRInstallIdPath -Raw -ErrorAction Stop)).Trim()
        }
    } catch {
        Write-SRLog -Level WARN -Message ("Could not read the installation ID: {0}" -f $_.Exception.Message)
    }
    if ($candidate -match '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$') {
        $script:SRInstallationId = $candidate.ToLowerInvariant()
        return [string]$script:SRInstallationId
    }
    if (-not [string]::IsNullOrWhiteSpace($candidate)) {
        Write-SRLog -Level WARN -Message 'The installation ID file was invalid; a new ID will be created.'
    }
    $created = [guid]::NewGuid().ToString('D')
    $persisted = $false
    try {
        $parent = Split-Path -Parent $script:SRInstallIdPath
        if (-not [string]::IsNullOrWhiteSpace($parent) -and -not (Test-Path -LiteralPath $parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        [System.IO.File]::WriteAllText($script:SRInstallIdPath, $created, (New-Object System.Text.UTF8Encoding($false)))
        $persisted = $true
    } catch {
        Write-SRLog -Level WARN -Message ("Could not persist the installation ID: {0}" -f $_.Exception.Message)
    }
    $script:SRInstallationId = $created
    if ($persisted) {
        # First run after upgrading from a version that did not track
        # provenance: adopt the snapshots already on disk so a crash restore
        # right after the update is not greeted by the untrusted-snapshot
        # prompt for the user's own files. Anything dropped into the folder
        # later still has no provenance and stays untrusted.
        try { Update-SRLegacySnapshotProvenance -InstallationId $created } catch {
            Write-SRLog -Level WARN -Message ("Could not adopt existing snapshots: {0}" -f $_.Exception.Message)
        }
    }
    return $created
}

function Update-SRLegacySnapshotProvenance {
    # One-time adoption of snapshots written before provenance was tracked
    # (2.6.1 and earlier): they receive the freshly created installation ID
    # so an upgrade does not prompt on the user's own snapshots. Deliberately
    # imported files keep their untrusted marker, and each file is rewritten
    # in its original plain / gzip / DPAPI format.
    param([Parameter(Mandatory = $true)][string]$InstallationId)
    if (-not (Test-Path -LiteralPath $script:SRSnapshotDir -PathType Container)) { return }
    $adopted = 0
    foreach ($file in @(Get-SRSnapshotFiles)) {
        try {
            $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
            $encrypted = ($bytes.Length -ge 5 -and $bytes[0] -eq 0x53 -and $bytes[1] -eq 0x52 -and $bytes[2] -eq 0x44 -and $bytes[3] -eq 0x50 -and $bytes[4] -eq 0x31)
            $inner = if ($encrypted) { Unprotect-SRSnapshotBytes -Bytes $bytes } else { $bytes }
            $gzipped = ($inner.Length -ge 2 -and $inner[0] -eq 0x1F -and $inner[1] -eq 0x8B)
            $snapshot = Read-SRSnapshotFile -Path $file.FullName
            $importedProperty = $snapshot.PSObject.Properties['imported']
            if ($null -ne $importedProperty -and $null -ne $importedProperty.Value) {
                try { if ([bool]$importedProperty.Value) { continue } } catch { continue }
            }
            $provenanceProperty = $snapshot.PSObject.Properties['provenance']
            if ($null -ne $provenanceProperty -and $null -ne $provenanceProperty.Value) {
                $existingId = $provenanceProperty.Value.PSObject.Properties['installationId']
                if ($null -ne $existingId -and -not [string]::IsNullOrWhiteSpace([string]$existingId.Value)) { continue }
            }
            $snapshot | Add-Member -NotePropertyName provenance -NotePropertyValue ([pscustomobject]@{ format = 1; installationId = $InstallationId }) -Force
            # Same payload pipeline as Save-SRSnapshot: JSON -> gzip -> DPAPI.
            $json = $snapshot | ConvertTo-Json -Depth 12
            $payload = [System.Text.Encoding]::UTF8.GetBytes($json)
            if ($gzipped) {
                $plainStream = New-Object System.IO.MemoryStream (,$payload)
                $packed = New-Object System.IO.MemoryStream
                $gzipWriter = $null
                try {
                    $gzipWriter = New-Object System.IO.Compression.GZipStream($packed, [System.IO.Compression.CompressionLevel]::Optimal, $true)
                    $plainStream.CopyTo($gzipWriter)
                } finally {
                    if ($null -ne $gzipWriter) { $gzipWriter.Dispose() }
                    $plainStream.Dispose()
                }
                $payload = $packed.ToArray()
                $packed.Dispose()
            }
            if ($encrypted) { $payload = Protect-SRSnapshotBytes -Bytes $payload }
            # One-time adoption rewrites every existing snapshot. Do it
            # atomically so a crash during the upgrade cannot truncate the
            # only copy of a user's last session.
            Write-SRBytesAtomic -Path $file.FullName -Bytes $payload
            $adopted++
        } catch {
            Write-SRLog -Level DEBUG -Message ("Could not adopt snapshot {0}: {1}" -f $file.Name, $_.Exception.Message)
        }
    }
    if ($adopted -gt 0) {
        Write-SRLog -Message ("Adopted {0} existing snapshot(s) written before provenance was tracked." -f $adopted)
    }
}

function Get-SRDefaultConfig {
    [pscustomobject][ordered]@{
        snapshotIntervalMinutes = 3
        keepSnapshots           = 48
        keepSnapshotDays        = 0
        tieredRetention         = $true
        keepHourlyDays          = 7
        keepDailyDays           = 30
        promptOnLogon           = 'CrashOnly'
        maxRestoreAgeHours      = 72
        restoreBrowsers         = $true
        restoreWindowPositions  = $true
        defaultTabMode          = 'Smart'
        deduplicateTabs         = $true
        captureBrowserTabs      = $true
        captureApproximateTabs  = $true
        captureMediaPlayers     = $true
        tabHistoryLookbackHours = 24
        showNotifications       = $true
        startWithWindows        = $true
        desktopShortcut         = $true
        theme                   = 'Aurora'
        language                = 'en'
        pauseWhenIdleMinutes    = 15
        pauseOnFullscreen       = $true
        pauseOnLowBattery       = $true
        lowBatteryPercent       = 20
        minFreeDiskSpaceMB      = 200
        captureHotkey           = $true
        autoExportFolder        = ''
        captureThumbnails       = $false
        redactUrls              = $true
        redactUrlMode           = 'Full'
        compressSnapshots       = $false
        encryptSnapshots        = $false
        eventSnapshots          = $true
        hibernateGuard          = $true
        keepHibernateCheckpoints = 3
        savePreRestoreSnapshot  = $true
        captureDevWorkspaces    = $true
        restoreVirtualDesktops  = $true
        launchOrder             = @()
        appLaunchDelays         = @{}
        launchWaits             = @{}
        workspaces              = @()
        excludeApps             = @()
        excludeFolders          = @()
        excludeUrls             = @()
        pinnedSnapshots         = @()
        snapshotNotes           = @{}
    }
}

function ConvertTo-SRNoteTable {
    # Notes live in config.json keyed by snapshot file name. JSON turns the
    # hashtable into an object, so normalize both shapes before callers use it.
    param($Value)
    $table = @{}
    if ($null -eq $Value) { return $table }
    if ($Value -is [System.Collections.IDictionary]) {
        foreach ($key in @($Value.Keys)) {
            $name = [string]$key
            if ([string]::IsNullOrWhiteSpace($name)) { continue }
            if ($name.Length -gt 260 -or $name -ne [System.IO.Path]::GetFileName($name)) { continue }
            $text = [string]$Value[$key]
            if ($null -eq $text) { $text = '' }
            $text = [regex]::Replace($text, '[\x00-\x08\x0B\x0C\x0E-\x1F]', '').Trim()
            if ($text.Length -gt 500) { $text = $text.Substring(0, 500) }
            if (-not [string]::IsNullOrWhiteSpace($text)) { $table[$name] = $text }
        }
        return $table
    }
    try {
        foreach ($property in @($Value.PSObject.Properties)) {
            $name = [string]$property.Name
            if ([string]::IsNullOrWhiteSpace($name)) { continue }
            if ($name.Length -gt 260 -or $name -ne [System.IO.Path]::GetFileName($name)) { continue }
            $text = [string]$property.Value
            $text = [regex]::Replace($text, '[\x00-\x08\x0B\x0C\x0E-\x1F]', '').Trim()
            if ($text.Length -gt 500) { $text = $text.Substring(0, 500) }
            if (-not [string]::IsNullOrWhiteSpace($text)) { $table[$name] = $text }
        }
    } catch { }
    return $table
}

function Get-SRConfig {
    $defaults = Get-SRDefaultConfig
    if (-not (Test-Path -LiteralPath $script:SRConfigPath)) { return $defaults }
    try {
        $saved = Get-Content -LiteralPath $script:SRConfigPath -Raw -ErrorAction Stop | ConvertFrom-Json
        foreach ($property in $defaults.PSObject.Properties) {
            $value = $null
            $savedProperty = $saved.PSObject.Properties[$property.Name]
            if ($null -ne $savedProperty) { $value = $savedProperty.Value }
            if ($null -eq $value) { $value = $property.Value }
            $defaults.($property.Name) = $value
        }
        $savedNotes = $saved.PSObject.Properties['snapshotNotes']
        if ($null -ne $savedNotes) {
            $defaults.snapshotNotes = ConvertTo-SRNoteTable -Value $savedNotes.Value
        } else {
            $defaults.snapshotNotes = @{}
        }
    } catch {
        Write-SRLog -Level WARN -Message "Could not read config: $($_.Exception.Message)"
    }
    return $defaults
}

function Save-SRConfig {
    param([Parameter(Mandatory = $true)]$Config)
    $parent = Split-Path -Parent $script:SRConfigPath
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    # Atomic replace: a capture running while the Studio saves must never
    # read a half-written config and silently run on defaults.
    $tempPath = $script:SRConfigPath + '.tmp'
    $json = $Config | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText($tempPath, $json, (New-Object System.Text.UTF8Encoding($false)))
    if (Test-Path -LiteralPath $script:SRConfigPath -PathType Leaf) {
        $backupPath = $script:SRConfigPath + '.bak'
        if (Test-Path -LiteralPath $backupPath) { Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue }
        [System.IO.File]::Replace($tempPath, $script:SRConfigPath, $backupPath)
        Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue
    } else {
        [System.IO.File]::Move($tempPath, $script:SRConfigPath)
    }
}

function Write-SRLog {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet('INFO', 'WARN', 'ERROR', 'DEBUG')][string]$Level = 'INFO'
    )
    try {
        if (-not (Test-Path -LiteralPath $script:SRLogDir)) {
            New-Item -ItemType Directory -Path $script:SRLogDir -Force | Out-Null
        }
        $logPath = Join-Path $script:SRLogDir 'session-recovery.log'
        if ((Test-Path -LiteralPath $logPath) -and (Get-Item -LiteralPath $logPath).Length -gt 1MB) {
            $oldPath = Join-Path $script:SRLogDir 'session-recovery.old.log'
            Remove-Item -LiteralPath $oldPath -Force -ErrorAction SilentlyContinue
            Move-Item -LiteralPath $logPath -Destination $oldPath -Force -ErrorAction SilentlyContinue
        }
        # Invariant calendar and digits: a Hijri locale must not produce log
        # lines the rest of the tooling cannot parse.
        $line = '{0} [{1}] {2}' -f ([datetime]::Now.ToString('yyyy-MM-dd HH:mm:ss.fff', [System.Globalization.CultureInfo]::InvariantCulture)), $Level, $Message
        [System.IO.File]::AppendAllText($logPath, $line + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
    } catch {
        # Logging must never take down the snapshot or restore path.
    }
}

# ---------------------------------------------------------------------------
# Generic helpers
# ---------------------------------------------------------------------------

function Get-SRProcessMap {
    $map = @{}
    try {
        foreach ($process in Get-CimInstance Win32_Process -ErrorAction Stop) {
            $map[[int]$process.ProcessId] = $process
        }
    } catch {
        Write-SRLog -Level WARN -Message "Could not enumerate processes: $($_.Exception.Message)"
    }
    return $map
}

function Get-SRAppPath {
    # Reading App Paths through the registry provider is slow because it loads
    # the provider for every lookup. Direct registry access keeps diagnostics
    # and browser capture quick even when several browsers are installed.
    param([Parameter(Mandatory = $true)][string]$ExeName)
    if ([string]::IsNullOrWhiteSpace($ExeName)) { return $null }
    $subKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + $ExeName
    $locations = @(
        @{ Hive = [Microsoft.Win32.RegistryHive]::CurrentUser; View = [Microsoft.Win32.RegistryView]::Default },
        @{ Hive = [Microsoft.Win32.RegistryHive]::LocalMachine; View = [Microsoft.Win32.RegistryView]::Default },
        @{ Hive = [Microsoft.Win32.RegistryHive]::LocalMachine; View = [Microsoft.Win32.RegistryView]::Registry32 }
    )
    foreach ($location in $locations) {
        $base = $null
        $key = $null
        try {
            $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($location.Hive, $location.View)
            $key = $base.OpenSubKey($subKey)
            if ($null -eq $key) { continue }
            $value = [string]$key.GetValue('')
            if (-not [string]::IsNullOrWhiteSpace($value) -and (Test-Path -LiteralPath $value)) {
                return $value
            }
        } catch {
        } finally {
            if ($null -ne $key) { try { $key.Dispose() } catch { } }
            if ($null -ne $base) { try { $base.Dispose() } catch { } }
        }
    }
    return $null
}

function Get-SRLogonTime {
    try {
        $sessionId = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
        $explorers = @(Get-Process -Name explorer -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $sessionId })
        if ($explorers.Count -gt 0) {
            $earliest = $explorers | Sort-Object -Property StartTime | Select-Object -First 1
            return $earliest.StartTime
        }
    } catch { }
    try {
        return (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
    } catch { }
    return (Get-Date).AddHours(-1)
}

function Get-SRFileBytes {
    param([Parameter(Mandatory = $true)][string]$Path)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
    try {
        $memory = New-Object System.IO.MemoryStream
        $stream.CopyTo($memory)
        return $memory.ToArray()
    } finally {
        $stream.Dispose()
    }
}

function Test-SRRestorableUrl {
    param([string]$Url)
    if ([string]::IsNullOrWhiteSpace($Url)) { return $false }
    return ($Url -match '^(?i)(https?|file)://')
}

function Test-SRPatternMatch {
    param(
        [string[]]$Patterns,
        [string[]]$Values
    )
    foreach ($pattern in @($Patterns)) {
        if ([string]::IsNullOrWhiteSpace([string]$pattern)) { continue }
        foreach ($value in @($Values)) {
            if ([string]::IsNullOrWhiteSpace([string]$value)) { continue }
            # An exact match wins before wildcard interpretation: -like reads
            # [ and ] as a character class, so a user excluding a real folder
            # or URL that contains square brackets could never match it.
            if ([string]::Equals([string]$value, [string]$pattern, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
            if ([string]$value -like [string]$pattern) { return $true }
        }
    }
    return $false
}

function Test-SRLocalFixedPath {
    # Restore must never launch an executable from a network share or a
    # removable/remote device. Parse the path before touching the file system
    # so a UNC path cannot trigger a network connection during validation.
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return [pscustomobject]@{ Ok = $false; Reason = 'The program path is empty.' }
    }
    $value = $Path.Trim()
    if ($value -match '^[\\/]{2}') {
        return [pscustomobject]@{ Ok = $false; Reason = 'Network and device paths cannot be restored.' }
    }
    try {
        $full = [System.IO.Path]::GetFullPath($value)
        $root = [System.IO.Path]::GetPathRoot($full)
    } catch {
        return [pscustomobject]@{ Ok = $false; Reason = 'The program path is not valid.' }
    }
    if ([string]::IsNullOrWhiteSpace($root) -or $root -notmatch '^[A-Za-z]:\\$') {
        return [pscustomobject]@{ Ok = $false; Reason = 'Only local fixed drives can be restored.' }
    }
    try {
        $drive = New-Object System.IO.DriveInfo($root)
        if ($drive.DriveType -ne [System.IO.DriveType]::Fixed) {
            return [pscustomobject]@{ Ok = $false; Reason = ('Only local fixed drives can be restored; {0} is {1}.' -f $root, $drive.DriveType) }
        }
    } catch {
        return [pscustomobject]@{ Ok = $false; Reason = 'The drive could not be verified as a local fixed drive.' }
    }
    return [pscustomobject]@{ Ok = $true; Reason = '' }
}

function Test-SRRestoreExecutable {
    param([string]$Path)
    # Snapshots are user data and imported snapshots can come from another PC,
    # so restore must not trust the saved executable or its arguments. Only
    # ordinary .exe programs on local fixed drives are launched, and script
    # hosts / interpreters / living-off-the-land binaries that turn a path or
    # URL argument into code or a download are rejected.
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return [pscustomobject]@{ Ok = $false; Reason = 'The program path is empty.' }
    }
    try {
        $extension = [System.IO.Path]::GetExtension($Path)
        $leaf = [System.IO.Path]::GetFileNameWithoutExtension($Path).ToLowerInvariant()
    } catch {
        return [pscustomobject]@{ Ok = $false; Reason = 'The program path is not valid.' }
    }
    if ($extension -ne '.exe') {
        return [pscustomobject]@{ Ok = $false; Reason = 'Only .exe programs can be restored.' }
    }
    $localPath = Test-SRLocalFixedPath -Path $Path
    if (-not $localPath.Ok) {
        return [pscustomobject]@{ Ok = $false; Reason = $localPath.Reason }
    }
    # Explorer is on the list as well: it opens any path argument with the
    # registered default handler, which turns one argument into arbitrary
    # execution. Folder restore does not go through this filter; it opens
    # folders with Explorer directly from its own checked folder list.
    $blocked = @(
        'mshta', 'wscript', 'cscript', 'powershell', 'powershell_ise', 'pwsh', 'cmd',
        'conhost', 'explorer', 'rundll32', 'regsvr32', 'msiexec', 'wmic', 'forfiles',
        'installutil', 'regasm', 'regsvcs', 'csc', 'msbuild', 'hh',
        'pcalua', 'msdt', 'wsl', 'bash', 'mintty', 'wt', 'windowsterminal',
        'openconsole', 'scriptrunner', 'python', 'pythonw', 'node', 'java', 'javaw',
        'certutil', 'certreq', 'bitsadmin', 'makecab', 'expand', 'extrac32',
        'curl', 'wget', 'ftp', 'tftp', 'telnet', 'ssh', 'scp', 'sftp', 'nc', 'ncat', 'netcat',
        'reg', 'regedit', 'sc', 'schtasks', 'taskkill', 'tasklist', 'net', 'net1', 'netsh',
        'attrib', 'icacls', 'takeown', 'cacls', 'bcdedit', 'diskpart', 'format',
        'mountvol', 'vssadmin', 'wbadmin', 'wevtutil', 'wusa', 'dism', 'psexec', 'procdump'
    )
    if ($blocked -contains $leaf) {
        return [pscustomobject]@{ Ok = $false; Reason = ("Script host, interpreter or system tool blocked: {0}.exe" -f $leaf) }
    }
    return [pscustomobject]@{ Ok = $true; Reason = '' }
}

function Test-SRRestoreArgumentList {
    param([string[]]$Arguments)
    # Applies the same rules as capture-time Get-SRSafeArguments, but to the
    # argument array stored in a snapshot. It runs on every restore, so a
    # tampered or imported file cannot smuggle command-line switches through.
    $safe = New-Object System.Collections.Generic.List[string]
    foreach ($argument in @($Arguments)) {
        if ($null -eq $argument) { return [pscustomobject]@{ Ok = $false; Reason = 'The program has an empty argument.'; Arguments = @() } }
        $value = [string]$argument
        if ([string]::IsNullOrWhiteSpace($value)) {
            return [pscustomobject]@{ Ok = $false; Reason = 'The program has an empty argument.'; Arguments = @() }
        }
        if ($value.Length -gt 2048) {
            return [pscustomobject]@{ Ok = $false; Reason = 'The program has an argument that is too long.'; Arguments = @() }
        }
        if ($value -match '[\x00-\x1F\x7F]') {
            return [pscustomobject]@{ Ok = $false; Reason = 'The program has an argument with control characters.'; Arguments = @() }
        }
        if ($value -match '^-' -or $value -match '^/') {
            return [pscustomobject]@{ Ok = $false; Reason = ('Unsafe command-line switch: {0}' -f $value); Arguments = @() }
        }
        if ($value -match '^(?i)https?://') {
            $safe.Add($value)
            continue
        }
        # Path arguments must stay on local fixed drives, and the drive check
        # runs before Test-Path so a network path never triggers a connection
        # just to be rejected.
        $argumentDrive = Test-SRLocalFixedPath -Path $value
        if (-not $argumentDrive.Ok) {
            return [pscustomobject]@{ Ok = $false; Reason = ('Unsafe argument: {0} ({1})' -f $value, $argumentDrive.Reason); Arguments = @() }
        }
        if (Test-Path -LiteralPath $value) {
            $safe.Add($value)
            continue
        }
        return [pscustomobject]@{ Ok = $false; Reason = ('Unsafe argument: {0}' -f $value); Arguments = @() }
    }
    if ($safe.Count -gt 8) {
        return [pscustomobject]@{ Ok = $false; Reason = 'The program has too many arguments.'; Arguments = @() }
    }
    return [pscustomobject]@{ Ok = $true; Reason = ''; Arguments = $safe.ToArray() }
}

function Get-SRSafeArguments {
    param(
        [string]$CommandLine,
        [string]$ExePath
    )
    Initialize-SRNativeSessionHelpers
    if ([string]::IsNullOrWhiteSpace($CommandLine)) { return @() }
    try {
        $parts = @([SessionRecovery.CommandLineSplitter]::Split($CommandLine))
    } catch {
        return @()
    }
    if ($parts.Count -le 1) { return @() }

    $result = Test-SRRestoreArgumentList -Arguments @($parts[1..($parts.Count - 1)])
    if (-not $result.Ok) { return @() }
    return $result.Arguments
}

function Start-SRDetached {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @(),
        [ValidateSet('Normal', 'Minimized', 'Maximized')][string]$WindowStyle = 'Normal'
    )
    if (-not (Test-Path -LiteralPath $FilePath)) {
        throw "Executable not found: $FilePath"
    }

    $quoted = foreach ($argument in $Arguments) {
        if ($null -eq $argument) { continue }
        $clean = [string]$argument
        $clean = $clean.Replace('"', '\"')
        # CommandLineToArgvW reads a backslash before the closing quote as an
        # escape for the quote itself, so "C:\" arrives as C:". Double any
        # trailing backslashes first.
        $clean = [regex]::Replace($clean, '\\+$', '$0$0')
        '"' + $clean + '"'
    }

    $styleValue = [System.Diagnostics.ProcessWindowStyle]::Normal
    switch ($WindowStyle) {
        'Minimized' { $styleValue = [System.Diagnostics.ProcessWindowStyle]::Minimized }
        'Maximized' { $styleValue = [System.Diagnostics.ProcessWindowStyle]::Maximized }
    }

    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $FilePath
    $info.Arguments = ($quoted -join ' ')
    $info.UseShellExecute = $true
    $info.WindowStyle = $styleValue
    # Launch from the app's own folder, the way a Start Menu shortcut does.
    # Without this every restored app inherits the restorer's working
    # directory - the Session Recovery install folder - and apps hold that
    # open for their lifetime, which blocks uninstall cleanup and breaks
    # anything that writes next to its working directory.
    $info.WorkingDirectory = Split-Path -Parent $FilePath
    return [System.Diagnostics.Process]::Start($info)
}

function Get-SRWindowPlacement {
    param([Parameter(Mandatory = $true)]$App)
    # Snapshots from releases before 2.2 have no restore block; treat those
    # as "no known position" rather than failing under StrictMode.
    $property = $App.PSObject.Properties['restore']
    if ($null -eq $property -or $null -eq $property.Value) { return $null }
    $value = $property.Value
    $x = 0; $y = 0; $width = 0; $height = 0
    try { $x = [int]$value.x } catch { return $null }
    try { $y = [int]$value.y } catch { return $null }
    try { $width = [int]$value.width } catch { return $null }
    try { $height = [int]$value.height } catch { return $null }
    $maximized = $false
    try { $maximized = [bool]$value.maximized } catch { }
    if ($width -lt 80 -or $height -lt 40) { return $null }
    return [pscustomobject]@{ X = $x; Y = $y; Width = $width; Height = $height; Maximized = $maximized }
}

function Start-SRApplication {
    param(
        [Parameter(Mandatory = $true)]$App,
        [switch]$Force,
        $SnapshotMonitors = $null
    )
    Initialize-SRNativeSessionHelpers
    $exePath = [string]$App.exe
    $appName = [string]$App.name
    if ([string]::IsNullOrWhiteSpace($appName)) { $appName = [System.IO.Path]::GetFileName($exePath) }

    # Validate the path before Test-Path: a UNC program path must never reach
    # the network just to discover that it is blocked.
    $executableCheck = Test-SRRestoreExecutable -Path $exePath
    if (-not $executableCheck.Ok) {
        return [pscustomobject]@{ Started = $false; Message = ("Blocked unsafe program {0}: {1}" -f $appName, $executableCheck.Reason); App = $App; Disposition = 'skipped' }
    }
    if (-not $exePath -or -not (Test-Path -LiteralPath $exePath)) {
        return [pscustomobject]@{ Started = $false; Message = "Missing executable: $exePath"; App = $App; Disposition = 'skipped' }
    }

    # Never replay terminal/shell windows. A saved cmd.exe or PowerShell
    # window can flash a console during a restore and looks suspicious.
    $consoleHosts = @('cmd', 'powershell', 'pwsh', 'conhost', 'wsl', 'wt', 'windowsterminal', 'openconsole', 'bash', 'mintty')
    $leaf = [System.IO.Path]::GetFileNameWithoutExtension($exePath).ToLowerInvariant()
    $appNameLower = $appName.ToLowerInvariant()
    if ($consoleHosts -contains $leaf -or $consoleHosts -contains $appNameLower) {
        return [pscustomobject]@{ Started = $false; Message = "Skipped console window: $appName"; App = $App; Disposition = 'skipped' }
    }

    $argumentsProperty = $App.PSObject.Properties['args']
    $savedArguments = if ($null -ne $argumentsProperty -and $null -ne $argumentsProperty.Value) { @($argumentsProperty.Value) } else { @() }
    $documentLaunch = Get-SRDocumentLaunchArguments -App $App -BaseArguments $savedArguments
    $hasDocuments = [bool]$documentLaunch.HasDocuments
    $argumentCheck = $null
    if (-not $hasDocuments) {
        $argumentCheck = Test-SRRestoreArgumentList -Arguments $savedArguments
        if (-not $argumentCheck.Ok) {
            if ([bool]$documentLaunch.Supported -and [int]$documentLaunch.MissingCount -gt 0) {
                # Documents were captured but none still exist. The editor can
                # still return bare rather than being dropped entirely.
                $argumentCheck = [pscustomobject]@{ Ok = $true; Arguments = @(); Reason = '' }
            } else {
                return [pscustomobject]@{ Started = $false; Message = ("Skipped unsafe arguments for {0}: {1}" -f $appName, $argumentCheck.Reason); App = $App; Disposition = 'skipped' }
            }
        }
    }

    if (-not $Force -and -not $hasDocuments -and (Test-SRExeRunning -ExePath $exePath)) {
        return [pscustomobject]@{ Started = $false; Message = "Already running: $appName"; App = $App; Disposition = 'already-running' }
    }

    # Snapshots can predate startMinimized; a bare read throws under
    # StrictMode and aborts the whole restore loop mid-way.
    $startMinimized = $false
    $minimizedProperty = $App.PSObject.Properties['startMinimized']
    if ($null -ne $minimizedProperty) { try { $startMinimized = [bool]$minimizedProperty.Value } catch { } }
    $windowStyle = if ($startMinimized) { 'Minimized' } else { 'Normal' }
    try {
        # A captured media entry (playing video) replaces the plain command
        # line so the player reopens the same file at the saved position.
        # Captured documents are the stronger signal for the two editors.
        $launchArguments = if ($hasDocuments) { @($documentLaunch.Arguments) } else { @($argumentCheck.Arguments) }
        $mediaProperty = $App.PSObject.Properties['media']
        if (-not $hasDocuments -and $null -ne $mediaProperty -and $null -ne $mediaProperty.Value) {
            $mediaArguments = Get-SRMediaLaunchArguments -ExePath $exePath -Media $mediaProperty.Value
            if ($null -ne $mediaArguments) { $launchArguments = $mediaArguments }
        }
        $process = Start-SRDetached -FilePath $exePath -Arguments $launchArguments -WindowStyle $windowStyle
        $placeWindows = $true
        try {
            $config = Get-SRConfig
            $placeProperty = $config.PSObject.Properties['restoreWindowPositions']
            if ($null -ne $placeProperty) { $placeWindows = [bool]$placeProperty.Value }
        } catch { }
        if ($placeWindows -and -not $startMinimized -and $null -ne $process -and ('SessionRecovery.WindowPlacer' -as [type])) {
            $placement = Get-SRWindowPlacement -App $App
            if ($null -ne $placement) {
                # Translate the captured position into the current monitor
                # layout (an undocked laptop keeps its windows proportionally).
                $placement = ConvertTo-SRScreenPlacement -Placement $placement -SnapshotMonitors $SnapshotMonitors
                [void][SessionRecovery.WindowPlacer]::QueueProcessWindow(
                    $process.Id, 6000, $placement.X, $placement.Y, $placement.Width, $placement.Height, $placement.Maximized)
            }
        }
        # Virtual desktop: put the window back on the desktop it was captured
        # on, when that desktop still exists. Best-effort and quiet on failure.
        if ($null -ne $process) {
            $desktopProperty = $App.PSObject.Properties['desktopId']
            if ($null -ne $desktopProperty -and -not [string]::IsNullOrWhiteSpace([string]$desktopProperty.Value)) {
                $restoreDesktops = $true
                try {
                    $configDesktops = Get-SRConfig
                    $restoreDesktopsProperty = $configDesktops.PSObject.Properties['restoreVirtualDesktops']
                    if ($null -ne $restoreDesktopsProperty) { $restoreDesktops = [bool]$restoreDesktopsProperty.Value }
                } catch { }
                if ($restoreDesktops -and (Get-SRVirtualDesktopHelper)) {
                    try {
                        [SessionRecovery.VirtualDesktop]::QueueMove([int]$process.Id, [string]$desktopProperty.Value, 8000)
                    } catch { }
                }
            }
        }
        $message = "Started: $appName"
        if ($hasDocuments) { $message = ('{0} ({1} document(s))' -f $message, [int]$documentLaunch.DocumentCount) }
        if ([int]$documentLaunch.MissingCount -gt 0) { $message = ('{0} ({1} document(s) missing)' -f $message, [int]$documentLaunch.MissingCount) }
        return [pscustomobject]@{ Started = $true; Message = $message; App = $App; Disposition = 'started' }
    } catch {
        return [pscustomobject]@{ Started = $false; Message = "Failed to start ${appName}: $($_.Exception.Message)"; App = $App; Disposition = 'failed' }
    }
}

function Open-SRFolder {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        return [pscustomobject]@{ Started = $false; Message = "Missing folder: $Path"; Disposition = 'no-process' }
    }
    try {
        # The returned Process is only needed by Start-SRApplication; every
        # other caller must discard it or it leaks into the pipeline output.
        [void](Start-SRDetached -FilePath (Join-Path $env:SystemRoot 'explorer.exe') -Arguments @($Path))
        return [pscustomobject]@{ Started = $true; Message = "Opened: $Path"; Disposition = 'no-process' }
    } catch {
        return [pscustomobject]@{ Started = $false; Message = "Failed to open ${Path}: $($_.Exception.Message)"; Disposition = 'no-process' }
    }
}

# ---------------------------------------------------------------------------
# Application and Explorer capture
# ---------------------------------------------------------------------------

function Test-SRTitleUnsavedWork {
    # True when a window title carries a dirty-document marker. Editors and
    # IDEs signal "this document has unsaved changes" in the title, and that
    # signal is the only honest trace a crash leaves behind: the app cannot
    # have its buffers recovered by anyone else, but the user deserves to know
    # exactly which apps to check first.
    #
    # Markers seen in the wild:
    #   VS Code   "● main.ts - repo - Visual Studio Code"
    #   Sublime   "• main.py - Sublime Text"
    #   Notepad++ "*draft.txt - Notepad++" / "draft.txt [*]"
    #   Emacs     "*scratch*"
    #   vim       "[+] main.c - VIM"
    #
    # Deliberately conservative: the marker must sit at an edge of the title
    # next to real text. "5 * 3 - Calculator" stays clean, and a title made
    # only of markers does not count.
    param([string]$Title)
    if ([string]::IsNullOrWhiteSpace($Title)) { return $false }
    $t = $Title.Trim()
    if ($t.Length -lt 2) { return $false }
    # The bullet characters come from code points instead of being typed
    # literally. This file has no BOM, and Windows PowerShell 5.1 decodes
    # such a file as ANSI, so a literal bullet inside a regex became the
    # wrong character on CI while passing on a machine that read UTF-8.
    $markers = [string]@([char]0x002A, [char]0x25CF, [char]0x2022) -join ''
    # Leading marker followed by text that is not another marker.
    if ($t -match ('^[' + $markers + '][^\s' + $markers + ']')) { return $true }
    # Leading marker, a space, then text ("● main.ts - ...").
    if ($t -match ('^[' + $markers + ']\s+[^\s' + $markers + ']')) { return $true }
    # Trailing marker right after text ("draft.txt*" / "draft.txt [*]").
    if ($t -match ('[^\s' + $markers + ']\s*\[\+\]$')) { return $true }
    # vim puts its dirty marker right after the buffer name, mid-title
    # ("main.c [+] - VIM"), standing alone as a token.
    if ($t -match '(?:^|\s)\[\+\](?:\s|$)') { return $true }
    if ($t -match ('[^\s' + $markers + '][*' + $markers + ']$')) { return $true }
    return $false
}

function ConvertTo-SRTerminalArgument {
    # Quotes a value for a wt command line.
    #
    # wt splits sub-commands on ';' and documents exactly one escape, \';'
    # (AppCommandlineArgs.cpp: the delimiter regex is '(^;|[^\\];)').
    # Preserve interior backslashes in Windows paths. Only the trailing run
    # is doubled for Windows command-line quoting, so it cannot escape the
    # closing quote and swallow the following title or tab arguments.
    #
    # Embedded double quotes are stripped rather than escaped: wt has no
    # documented quote escape, and an unbalanced quote would swallow the
    # rest of the command line. A quote in a window title or path is rare,
    # and losing it is far better than breaking the restore.
    param([string]$Value)
    if ([string]::IsNullOrEmpty($Value)) { return '""' }
    $clean = $Value.Replace('"', '')
    $clean = $clean.Replace(';', '\;')
    $clean = [regex]::Replace($clean, '\\+$', '$0$0')
    return ('"{0}"' -f $clean)
}

function Get-SRTerminalCommandLines {
    # Pure: turns captured terminal tabs into the wt.exe command lines that
    # reopen them. Kept separate from the launching code so the exact
    # strings can be asserted in tests - a source-text grep proves nothing
    # about what would actually run.
    #
    # All tabs are joined with ';' into ONE command. Windows Terminal's
    # windowingBehavior defaults to useNew, so a separate launch per tab
    # produced one window per tab.
    param(
        [object[]]$Tabs = @(),
        [int]$ChunkSize = 20
    )
    $lines = New-Object System.Collections.Generic.List[string]
    if ($null -eq $Tabs -or @($Tabs).Count -eq 0) { return $lines.ToArray() }
    if ($ChunkSize -lt 1) { $ChunkSize = 20 }

    $segments = New-Object System.Collections.Generic.List[string]
    foreach ($tab in @($Tabs)) {
        if ($null -eq $tab) { continue }
        $parts = New-Object System.Collections.Generic.List[string]
        $parts.Add('new-tab')
        $profileName = [string]$tab.profile
        if (-not [string]::IsNullOrWhiteSpace($profileName)) {
            $parts.Add('-p')
            $parts.Add((ConvertTo-SRTerminalArgument -Value $profileName))
        }
        $cwd = [string]$tab.cwd
        if (-not [string]::IsNullOrWhiteSpace($cwd)) {
            $parts.Add('-d')
            $parts.Add((ConvertTo-SRTerminalArgument -Value $cwd))
        }
        $title = [string]$tab.title
        if (-not [string]::IsNullOrWhiteSpace($title)) {
            $parts.Add('--title')
            $parts.Add((ConvertTo-SRTerminalArgument -Value $title))
        }
        $segments.Add(($parts -join ' '))
    }
    if ($segments.Count -eq 0) { return $lines.ToArray() }

    for ($offset = 0; $offset -lt $segments.Count; $offset += $ChunkSize) {
        $last = [Math]::Min($offset + $ChunkSize - 1, $segments.Count - 1)
        $lines.Add(($segments[$offset..$last] -join ' ; '))
    }
    return $lines.ToArray()
}
function Get-SRLaunchOrder {
    # Pure launch sequencing for a restore: apps named in launchOrder first
    # (a VPN or database the rest depends on), then apps whose snapshot shows
    # they had unsaved work, then everything else. Within each group the
    # capture order is kept. Used by Invoke-SRRestore so the order is
    # testable without launching anything.
    param(
        [object[]]$Apps = @(),
        [string[]]$LaunchOrder = @()
    )
    $all = @(@($Apps) | Where-Object { $null -ne $_ })
    if (@($all).Count -eq 0) { return @() }

    $isListed = {
        param($app)
        $leaf = ([string]$app.name).ToLowerInvariant()
        foreach ($name in @($LaunchOrder)) {
            $listed = ([string]$name).ToLowerInvariant()
            if ($leaf -eq $listed) { return $true }
            if ([string]$app.exe -like ('*\' + $name)) { return $true }
        }
        return $false
    }
    $hasUnsaved = {
        param($app)
        try {
            $property = $app.PSObject.Properties['unsavedWindows']
            return ($null -ne $property -and [int]$property.Value -gt 0)
        } catch { return $false }
    }

    return @(
        if (@($LaunchOrder).Count -gt 0) {
            foreach ($name in @($LaunchOrder)) {
                $target = ([string]$name).ToLowerInvariant()
                $all | Where-Object {
                    (([string]$_.name).ToLowerInvariant() -eq $target) -or ([string]$_.exe -like ('*\' + $name))
                }
            }
        }
        $all | Where-Object { -not (& $isListed $_) -and (& $hasUnsaved $_) }
        $all | Where-Object { -not (& $isListed $_) -and -not (& $hasUnsaved $_) }
    )
}

function Get-SRNotepadPlusDocuments {
    # Reads the open-file list from Notepad++'s own session.xml. Only called
    # while Notepad++ is running, because a stale session file would otherwise
    # reopen documents the user already closed.
    param(
        [string]$Path = '',
        [scriptblock]$ProcessCheck = $null
    )
    if ([string]::IsNullOrWhiteSpace($Path)) { $Path = Join-Path $env:APPDATA 'Notepad++\session.xml' }
    if ($null -ne $ProcessCheck) {
        try { if (-not (& $ProcessCheck)) { return @() } } catch { return @() }
    } else {
        if (-not (Get-Process -Name 'notepad++' -ErrorAction SilentlyContinue)) { return @() }
    }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return @() }

    $documents = New-Object System.Collections.Generic.List[string]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    try {
        [xml]$session = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop
        foreach ($node in @($session.SelectNodes('//File[@filename]'))) {
            $file = [string]$node.filename
            if ([string]::IsNullOrWhiteSpace($file)) { continue }
            try { $file = [System.IO.Path]::GetFullPath($file) } catch { continue }
            $local = Test-SRLocalFixedPath -Path $file
            if (-not $local.Ok) { continue }
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
            if ($seen.Add($file)) {
                $documents.Add($file)
                if ($documents.Count -ge 50) { break }
            }
        }
    } catch {
        Write-SRLog -Level DEBUG -Message ("Could not read the Notepad++ session: {0}" -f $_.Exception.Message)
    }
    return $documents.ToArray()
}

function Get-SRSublimeDocuments {
    # Reads the open-file list from Sublime Text's session JSON. The file is
    # parsed with a narrow regex because Sublime sessions are JSON-like and
    # can be large; only file paths are needed.
    param(
        [string[]]$Paths = @(),
        [scriptblock]$ProcessCheck = $null
    )
    if ($null -ne $ProcessCheck) {
        try { if (-not (& $ProcessCheck)) { return @() } } catch { return @() }
    } else {
        if (-not (Get-Process -Name 'sublime_text' -ErrorAction SilentlyContinue)) { return @() }
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    if ($null -ne $Paths -and @($Paths).Count -gt 0) {
        foreach ($path in @($Paths)) { if (-not [string]::IsNullOrWhiteSpace([string]$path)) { $candidates.Add([string]$path) } }
    } else {
        $roots = @(Get-ChildItem -LiteralPath $env:APPDATA -Directory -Filter 'Sublime Text*' -ErrorAction SilentlyContinue)
        foreach ($root in $roots) {
            foreach ($name in @('Auto Save Session.sublime_session', 'Session.sublime_session')) {
                $candidate = Join-Path $root.FullName ('Local\' + $name)
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { $candidates.Add($candidate) }
            }
        }
    }

    $documents = New-Object System.Collections.Generic.List[string]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($path in $candidates) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        try {
            $text = Get-Content -LiteralPath $path -Raw -ErrorAction Stop
            foreach ($match in [regex]::Matches($text, '"file"\s*:\s*"((?:[^"\\]|\\.)*)"')) {
                $file = [regex]::Unescape($match.Groups[1].Value)
                if ([string]::IsNullOrWhiteSpace($file)) { continue }
                try { $file = [System.IO.Path]::GetFullPath($file) } catch { continue }
                $local = Test-SRLocalFixedPath -Path $file
                if (-not $local.Ok) { continue }
                if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
                if ($seen.Add($file)) {
                    $documents.Add($file)
                    if ($documents.Count -ge 50) { break }
                }
            }
        } catch {
            Write-SRLog -Level DEBUG -Message ("Could not read a Sublime session: {0}" -f $_.Exception.Message)
        }
        if ($documents.Count -ge 50) { break }
    }
    return $documents.ToArray()
}

function Get-SRDocumentLaunchArguments {
    # The document set is the restore payload for the two supported editors.
    # Every path is validated as a local file before it can become an argument;
    # the total command line stays below the Windows budget.
    param(
        [Parameter(Mandatory = $true)]$App,
        [string[]]$BaseArguments = @(),
        [scriptblock]$PathTest = $null
    )
    $base = @($BaseArguments)
    $exe = ''
    try { $exe = [string]$App.exe } catch { }
    $leaf = ''
    if (-not [string]::IsNullOrWhiteSpace($exe)) {
        try { $leaf = [System.IO.Path]::GetFileNameWithoutExtension($exe).ToLowerInvariant() } catch { }
    }
    $supported = ($leaf -eq 'notepad++' -or $leaf -eq 'sublime_text')
    if (-not $supported) {
        return [pscustomobject]@{ Supported = $false; HasDocuments = $false; Arguments = $base; DocumentCount = 0; MissingCount = 0 }
    }

    $documentsProperty = $App.PSObject.Properties['documents']
    if ($null -eq $documentsProperty -or $null -eq $documentsProperty.Value) {
        return [pscustomobject]@{ Supported = $true; HasDocuments = $false; Arguments = $base; DocumentCount = 0; MissingCount = 0 }
    }

    $check = Test-SRDocumentPaths -Documents @($documentsProperty.Value) -PathTest $PathTest
    $arguments = New-Object System.Collections.Generic.List[string]
    $totalChars = 0
    $dropped = 0
    foreach ($document in @($check.Valid)) {
        $length = ([string]$document).Length + 3
        if (($totalChars + $length) -gt 7000) { $dropped++; continue }
        $arguments.Add([string]$document)
        $totalChars += $length
        if ($arguments.Count -ge 50) { break }
    }

    $missing = @($check.Missing).Count + @($check.Blocked).Count + $dropped
    if ($arguments.Count -eq 0) {
        return [pscustomobject]@{ Supported = $true; HasDocuments = $false; Arguments = $base; DocumentCount = 0; MissingCount = [int]$missing }
    }
    return [pscustomobject]@{
        Supported = $true
        HasDocuments = $true
        Arguments = $arguments.ToArray()
        DocumentCount = [int]$arguments.Count
        MissingCount = [int]$missing
    }
}

function Remove-SRExcludedDocuments {
    # Prunes document paths that match the user's excludeFolders rules before a
    # snapshot is written. This is the privacy boundary for the new field.
    param(
        [object[]]$Apps = @(),
        [string[]]$ExcludeFolders = @()
    )
    $patterns = @($ExcludeFolders | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    if ($patterns.Count -eq 0) { return @($Apps) }
    foreach ($app in @($Apps)) {
        if ($null -eq $app) { continue }
        $property = $app.PSObject.Properties['documents']
        if ($null -eq $property -or $null -eq $property.Value) { continue }
        $kept = @($property.Value | Where-Object {
            $document = [string]$_
            if (Test-SRPatternMatch -Patterns $patterns -Values @($document)) { return $false }
            foreach ($pattern in $patterns) {
                $folder = ([string]$pattern).Trim()
                if ($folder -match '[\*\?]') { continue }
                $folder = $folder.TrimEnd('\')
                if ([string]::IsNullOrWhiteSpace($folder)) { continue }
                if ($document.StartsWith(($folder + '\'), [System.StringComparison]::OrdinalIgnoreCase) -or
                    $document.Equals($folder, [System.StringComparison]::OrdinalIgnoreCase)) {
                    return $false
                }
            }
            return $true
        })
        $app | Add-Member -NotePropertyName documents -NotePropertyValue $kept -Force
    }
    return @($Apps)
}

function Get-SRApplications {
    param(
        [Parameter(Mandatory = $true)]$Windows,
        [Parameter(Mandatory = $true)]$ProcessMap
    )

    $blockedNames = @(
        'ApplicationFrameHost', 'RuntimeBroker', 'ShellExperienceHost',
        'StartMenuExperienceHost', 'SearchHost', 'SearchApp', 'TextInputHost',
        'LockApp', 'SecurityHealthSystray', 'SystemSettings', 'WidgetService',
        'Widgets', 'msedgewebview2', 'WebViewHost', 'MoUsoCoreWorker',
        'backgroundTaskHost', 'dwm', 'Explorer', 'cmd', 'powershell', 'pwsh',
        'conhost', 'WindowsTerminal', 'wt', 'OpenConsole', 'wsl', 'bash', 'mintty'
    )
    $blockedExeParts = @(
        '\Windows\System32\ApplicationFrameHost.exe',
        '\Windows\System32\RuntimeBroker.exe',
        '\Windows\System32\ShellExperienceHost.exe',
        '\Windows\System32\StartMenuExperienceHost.exe',
        '\Windows\System32\SearchHost.exe',
        '\Windows\System32\TextInputHost.exe',
        '\Windows\System32\LockApp.exe'
    )
    $browserNames = @('chrome', 'msedge', 'brave', 'vivaldi', 'opera', 'chromium', 'firefox', 'waterfox', 'librewolf')

    $groups = @{}

    foreach ($window in $Windows) {
        $processId = [int]$window.ProcessId
        $process = $ProcessMap[$processId]
        if ($null -eq $process) { continue }

        $processName = ([string]$process.Name) -replace '\.exe$', ''
        $exe = [string]$process.ExecutablePath
        if ([string]::IsNullOrWhiteSpace($exe)) { continue }
        if ($blockedNames -contains $processName) { continue }
        if ($browserNames -contains $processName.ToLowerInvariant()) { continue }

        $skip = $false
        foreach ($part in $blockedExeParts) {
            if ($exe -like ('*' + $part)) { $skip = $true; break }
        }
        if ($skip) { continue }

        $commandLine = [string]$process.CommandLine
        if ($commandLine -match '(?i)SessionRecovery|Save-Session\.ps1|Restore-Session\.ps1|Watch-Session\.ps1|Tray-SessionRecovery\.ps1|Install-SessionRecovery\.ps1|Uninstall-SessionRecovery\.ps1') { continue }

        # Our own hidden helper and shell host never need to be restored.
        if ($processName -in @('wscript', 'conhost')) { continue }

        $arguments = @(Get-SRSafeArguments -CommandLine $commandLine -ExePath $exe)
        $argumentKey = ($arguments -join [char]31)
        $key = ($exe.ToLowerInvariant() + [char]30 + $argumentKey)

        if (-not $groups.ContainsKey($key)) {
            $groups[$key] = [pscustomobject]@{
                exe            = $exe
                name           = $processName
                args           = $arguments
                windows        = New-Object System.Collections.Generic.List[object]
                startMinimized = $true
            }
        }

        $entry = $groups[$key]
        $entry.windows.Add([pscustomobject]@{
            title     = [string]$window.Title
            minimized = [bool]$window.Minimized
            maximized = [bool]$window.Maximized
            x         = [int]$window.X
            y         = [int]$window.Y
            width     = [int]$window.Width
            height    = [int]$window.Height
        })
        if (-not $window.Minimized) { $entry.startMinimized = $false }
    }

    foreach ($entry in $groups.Values) {
        if ($entry.windows.Count -gt 0) { $entry.startMinimized = [bool]$entry.startMinimized }
        # Store a plain array. PowerShell 5.1's @() can throw an
        # "Argument types do not match" error for generic List<object> values.
        $entry.windows = $entry.windows.ToArray()

        # Unsaved-work radar: count windows whose title carries a dirty
        # marker. Restore opens these apps first and the Studio flags them,
        # because this is the closest an outside tool can honestly get to
        # "you had unsaved documents here".
        $dirtyCount = 0
        foreach ($window in @($entry.windows)) {
            if (Test-SRTitleUnsavedWork -Title ([string]$window.title)) { $dirtyCount++ }
        }
        $entry | Add-Member -NotePropertyName unsavedWindows -NotePropertyValue ([int]$dirtyCount) -Force

        # Remember where this application's main window lived. Prefer a
        # restored (non-minimized) window: minimized windows report the
        # -32000 placeholder position.
        $restoreSource = @($entry.windows | Where-Object {
            -not $_.minimized -and $_.width -gt 0 -and $_.height -gt 0
        } | Select-Object -First 1)
        if ($restoreSource.Count -eq 0) {
            $restoreSource = @($entry.windows | Where-Object { $_.width -gt 0 -and $_.height -gt 0 } | Select-Object -First 1)
        }
        if ($restoreSource.Count -gt 0) {
            $source = $restoreSource[0]
            $entry | Add-Member -NotePropertyName restore -NotePropertyValue ([pscustomobject]@{
                x         = [int]$source.x
                y         = [int]$source.y
                width     = [int]$source.width
                height    = [int]$source.height
                maximized = [bool]$source.maximized
            })
        }
    }

    $notepadLoaded = $false
    $notepadDocuments = @()
    $sublimeLoaded = $false
    $sublimeDocuments = @()
    foreach ($entry in $groups.Values) {
        $entryLeaf = ''
        try { $entryLeaf = [System.IO.Path]::GetFileNameWithoutExtension([string]$entry.exe).ToLowerInvariant() } catch { }
        if ($entryLeaf -eq 'notepad++') {
            if (-not $notepadLoaded) {
                $notepadDocuments = @(Get-SRNotepadPlusDocuments)
                $notepadLoaded = $true
            }
            if (@($notepadDocuments).Count -gt 0) {
                $entry | Add-Member -NotePropertyName documents -NotePropertyValue @($notepadDocuments) -Force
            }
        } elseif ($entryLeaf -eq 'sublime_text') {
            if (-not $sublimeLoaded) {
                $sublimeDocuments = @(Get-SRSublimeDocuments)
                $sublimeLoaded = $true
            }
            if (@($sublimeDocuments).Count -gt 0) {
                $entry | Add-Member -NotePropertyName documents -NotePropertyValue @($sublimeDocuments) -Force
            }
        }
    }

    return @($groups.Values | Sort-Object -Property name, exe)
}

function Get-SRExplorerFolders {
    param([Parameter(Mandatory = $true)]$Windows)

    $handles = @()
    foreach ($window in $Windows) {
        if (([string]$window.ProcessName).ToLowerInvariant() -eq 'explorer') {
            $handles += [int64]$window.Handle
        }
    }
    if ($handles.Count -eq 0) { return @() }

    $folders = New-Object System.Collections.Generic.List[string]
    $shell = $null
    try {
        $shell = New-Object -ComObject Shell.Application
        foreach ($explorerWindow in @($shell.Windows())) {
            try {
                $hwnd = [int64]$explorerWindow.HWND
                if ($handles -notcontains $hwnd) { continue }

                $path = $null
                try {
                    $path = [string]$explorerWindow.Document.Folder.Self.Path
                } catch { }

                if ([string]::IsNullOrWhiteSpace($path)) {
                    try {
                        $location = [string]$explorerWindow.LocationURL
                        if ($location -like 'file:///*') {
                            $path = ([System.Uri]$location).LocalPath
                        }
                    } catch { }
                }

                if (-not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path -PathType Container)) {
                    if (-not $folders.Contains($path)) { $folders.Add($path) }
                }
            } catch { }
        }
    } catch {
        Write-SRLog -Level WARN -Message "Could not read Explorer windows: $($_.Exception.Message)"
    } finally {
        if ($null -ne $shell) {
            try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) } catch { }
        }
    }
    return $folders.ToArray()
}

# ---------------------------------------------------------------------------
# Browser discovery and tab capture
# ---------------------------------------------------------------------------

function Get-SRBrowserDefinitions {
    $programFiles = $env:ProgramFiles
    $programFilesX86 = ${env:ProgramFiles(x86)}
    # 32-bit Windows has no ProgramFiles(x86); a null here made every
    # Join-Path below throw and with it the entire snapshot capture.
    if ([string]::IsNullOrWhiteSpace($programFilesX86)) { $programFilesX86 = $programFiles }
    $localAppData = $env:LOCALAPPDATA
    $roaming = $env:APPDATA

    return @(
        [pscustomobject]@{
            key          = 'chrome'
            name         = 'Google Chrome'
            processNames = @('chrome')
            kind         = 'chromium'
            userDataDir  = (Join-Path $localAppData 'Google\Chrome\User Data')
            candidates   = @(
                (Join-Path $programFiles 'Google\Chrome\Application\chrome.exe'),
                (Join-Path $programFilesX86 'Google\Chrome\Application\chrome.exe'),
                (Join-Path $localAppData 'Google\Chrome\Application\chrome.exe')
            )
        },
        [pscustomobject]@{
            key          = 'edge'
            name         = 'Microsoft Edge'
            processNames = @('msedge')
            kind         = 'chromium'
            userDataDir  = (Join-Path $localAppData 'Microsoft\Edge\User Data')
            candidates   = @(
                (Join-Path $programFilesX86 'Microsoft\Edge\Application\msedge.exe'),
                (Join-Path $programFiles 'Microsoft\Edge\Application\msedge.exe'),
                (Join-Path $localAppData 'Microsoft\Edge\Application\msedge.exe')
            )
        },
        [pscustomobject]@{
            key          = 'brave'
            name         = 'Brave'
            processNames = @('brave')
            kind         = 'chromium'
            userDataDir  = (Join-Path $localAppData 'BraveSoftware\Brave-Browser\User Data')
            candidates   = @(
                (Join-Path $programFiles 'BraveSoftware\Brave-Browser\Application\brave.exe'),
                (Join-Path $programFilesX86 'BraveSoftware\Brave-Browser\Application\brave.exe'),
                (Join-Path $localAppData 'BraveSoftware\Brave-Browser\Application\brave.exe')
            )
        },
        [pscustomobject]@{
            key          = 'vivaldi'
            name         = 'Vivaldi'
            processNames = @('vivaldi')
            kind         = 'chromium'
            userDataDir  = (Join-Path $localAppData 'Vivaldi\User Data')
            candidates   = @(
                (Join-Path $localAppData 'Vivaldi\Application\vivaldi.exe'),
                (Join-Path $programFiles 'Vivaldi\Application\vivaldi.exe'),
                (Join-Path $programFilesX86 'Vivaldi\Application\vivaldi.exe')
            )
        },
        [pscustomobject]@{
            key                 = 'opera'
            name                = 'Opera'
            processNames        = @('opera')
            processPathPatterns = @('*\Opera\opera.exe')
            kind                = 'chromium'
            userDataDir         = (Join-Path $roaming 'Opera Software\Opera Stable')
            candidates   = @(
                (Join-Path $localAppData 'Programs\Opera\opera.exe'),
                (Join-Path $programFiles 'Opera\opera.exe'),
                (Join-Path $programFilesX86 'Opera\opera.exe')
            )
        },
        [pscustomobject]@{
            key                 = 'opera-gx'
            name                = 'Opera GX'
            processNames        = @('opera')
            processPathPatterns = @('*\Opera GX\opera.exe')
            kind                = 'chromium'
            userDataDir         = (Join-Path $roaming 'Opera Software\Opera GX Stable')
            candidates   = @(
                (Join-Path $localAppData 'Programs\Opera GX\opera.exe'),
                (Join-Path $programFiles 'Opera GX\opera.exe'),
                (Join-Path $programFilesX86 'Opera GX\opera.exe')
            )
        },
        [pscustomobject]@{
            key          = 'chromium'
            name         = 'Chromium'
            processNames = @('chromium')
            kind         = 'chromium'
            userDataDir  = (Join-Path $localAppData 'Chromium\User Data')
            candidates   = @(
                (Join-Path $localAppData 'Chromium\Application\chromium.exe'),
                (Join-Path $programFiles 'Chromium\Application\chromium.exe'),
                (Join-Path $programFilesX86 'Chromium\Application\chromium.exe')
            )
        },
        [pscustomobject]@{
            key          = 'firefox'
            name         = 'Mozilla Firefox'
            processNames = @('firefox')
            kind         = 'firefox'
            userDataDir  = (Join-Path $roaming 'Mozilla\Firefox')
            candidates   = @(
                (Join-Path $programFiles 'Mozilla Firefox\firefox.exe'),
                (Join-Path $programFilesX86 'Mozilla Firefox\firefox.exe'),
                (Join-Path $localAppData 'Mozilla Firefox\firefox.exe')
            )
        },
        [pscustomobject]@{
            key          = 'waterfox'
            name         = 'Waterfox'
            processNames = @('waterfox')
            kind         = 'firefox'
            userDataDir  = (Join-Path $roaming 'Waterfox')
            candidates   = @(
                (Join-Path $programFiles 'Waterfox\waterfox.exe'),
                (Join-Path $programFilesX86 'Waterfox\waterfox.exe'),
                (Join-Path $localAppData 'Waterfox\waterfox.exe')
            )
        },
        [pscustomobject]@{
            key          = 'librewolf'
            name         = 'LibreWolf'
            processNames = @('librewolf')
            kind         = 'firefox'
            userDataDir  = (Join-Path $roaming 'LibreWolf')
            candidates   = @(
                (Join-Path $programFiles 'LibreWolf\librewolf.exe'),
                (Join-Path $programFilesX86 'LibreWolf\librewolf.exe'),
                (Join-Path $localAppData 'LibreWolf\librewolf.exe')
            )
        }
    )
}

function Test-SRBrowserProcess {
    param(
        [Parameter(Mandatory = $true)]$Definition,
        $Process
    )
    if ($null -eq $Process) { return $false }

    $processName = (([string]$Process.Name) -replace '\.exe$', '').ToLowerInvariant()
    if (@($Definition.processNames) -notcontains $processName) { return $false }

    # Opera and Opera GX both run as opera.exe. Their installation paths are
    # the only reliable way to tell two simultaneously running browsers apart.
    $patterns = @()
    $patternProperty = $Definition.PSObject.Properties['processPathPatterns']
    if ($null -ne $patternProperty) { $patterns = @($patternProperty.Value) }
    if ($patterns.Count -eq 0) { return $true }

    $path = [string]$Process.ExecutablePath
    if ([string]::IsNullOrWhiteSpace($path)) { return $true }
    foreach ($pattern in $patterns) {
        if ($path -like [string]$pattern) { return $true }
    }
    return $false
}

function Get-SRShortcutTarget {
    param([Parameter(Mandatory = $true)][string]$ShortcutPath)
    $shell = $null
    try {
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($ShortcutPath)
        $target = [string]$shortcut.TargetPath
        if (-not [string]::IsNullOrWhiteSpace($target) -and (Test-Path -LiteralPath $target)) { return $target }
    } catch {
    } finally {
        if ($null -ne $shell) { try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) } catch { } }
    }
    return $null
}

function Resolve-SRBrowserFromShortcuts {
    # Some browsers install to unusual folders with no registry entry. Their
    # Start Menu shortcut is then the only reliable pointer to the exe.
    param([Parameter(Mandatory = $true)]$Definition)

    $nameHints = @()
    foreach ($processName in @($Definition.processNames)) {
        $hint = [System.IO.Path]::GetFileNameWithoutExtension($processName)
        if ($nameHints -notcontains $hint) { $nameHints += $hint }
    }
    $patterns = @()
    $patternProperty = $Definition.PSObject.Properties['processPathPatterns']
    if ($null -ne $patternProperty) { $patterns = @($patternProperty.Value) }

    $menuRoots = @(
        (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'),
        (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs')
    )
    foreach ($root in $menuRoots) {
        if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path -LiteralPath $root)) { continue }
        $links = @()
        try {
            $links = @(Get-ChildItem -LiteralPath $root -Recurse -Filter '*.lnk' -File -ErrorAction SilentlyContinue)
        } catch { continue }
        foreach ($link in $links) {
            $base = [System.IO.Path]::GetFileNameWithoutExtension($link.Name)
            $nameMatch = $false
            foreach ($hint in $nameHints) {
                if ($base -like ('*' + $hint + '*')) { $nameMatch = $true; break }
            }
            if (-not $nameMatch) { continue }
            $target = Get-SRShortcutTarget -ShortcutPath $link.FullName
            if ([string]::IsNullOrWhiteSpace($target)) { continue }
            # Opera and Opera GX both run opera.exe; keep the shortcut that
            # matches this definition's install folder.
            if ($patterns.Count -gt 0) {
                $pathMatch = $false
                foreach ($pattern in $patterns) {
                    if ($target -like [string]$pattern) { $pathMatch = $true; break }
                }
                if (-not $pathMatch) { continue }
            }
            return $target
        }
    }
    return $null
}

function Resolve-SRBrowserExe {
    param(
        [Parameter(Mandatory = $true)]$Definition,
        $ProcessMap
    )

    if ($null -ne $ProcessMap) {
        foreach ($process in $ProcessMap.Values) {
            if (Test-SRBrowserProcess -Definition $Definition -Process $process) {
                $path = [string]$process.ExecutablePath
                if (-not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path)) {
                    return $path
                }
            }
        }
    }

    foreach ($candidate in $Definition.candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }

    $exeName = $Definition.processNames[0] + '.exe'
    $value = Get-SRAppPath -ExeName $exeName
    if (-not [string]::IsNullOrWhiteSpace($value)) { return $value }

    $fromShortcut = Resolve-SRBrowserFromShortcuts -Definition $Definition
    if (-not [string]::IsNullOrWhiteSpace($fromShortcut)) { return $fromShortcut }
    return $null
}

function Get-SRChromiumProfileNamesInUse {
    param(
        [Parameter(Mandatory = $true)]$Definition,
        [Parameter(Mandatory = $true)]$ProcessMap
    )

    $names = New-Object System.Collections.Generic.List[string]
    foreach ($process in $ProcessMap.Values) {
        if (-not (Test-SRBrowserProcess -Definition $Definition -Process $process)) { continue }
        $commandLine = [string]$process.CommandLine
        if ($commandLine -match '--profile-directory=(?:"([^"]+)"|([^\s]+))') {
            $value = if ($Matches[1]) { $Matches[1] } else { $Matches[2] }
            if (-not [string]::IsNullOrWhiteSpace($value) -and -not $names.Contains($value)) { $names.Add($value) }
        }
    }
    return $names.ToArray()
}

function Get-SRChromiumUserDataDir {
    param(
        [Parameter(Mandatory = $true)]$Definition,
        [Parameter(Mandatory = $true)]$ProcessMap
    )

    foreach ($process in $ProcessMap.Values) {
        if (-not (Test-SRBrowserProcess -Definition $Definition -Process $process)) { continue }
        $commandLine = [string]$process.CommandLine
        if ($commandLine -match '--user-data-dir=(?:"([^"]+)"|([^\s]+))') {
            $value = if ($Matches[1]) { $Matches[1] } else { $Matches[2] }
            if (-not [string]::IsNullOrWhiteSpace($value) -and (Test-Path -LiteralPath $value)) { return $value }
        }
    }
    return $Definition.userDataDir
}

function Get-SRChromiumRestoreOnStartup {
    param([Parameter(Mandatory = $true)][string]$ProfileDirectory)
    $paths = @(
        (Join-Path $ProfileDirectory 'Preferences'),
        (Join-Path $ProfileDirectory 'Secure Preferences')
    )
    foreach ($path in $paths) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        try {
            $json = Get-Content -LiteralPath $path -Raw -ErrorAction Stop | ConvertFrom-Json
            if ($null -ne $json.session -and $null -ne $json.session.restore_on_startup) {
                return [int]$json.session.restore_on_startup
            }
        } catch { }
    }
    return $null
}

function Get-SRTitleKey {
    param([string]$Title)
    if ([string]::IsNullOrWhiteSpace($Title)) { return '' }
    $value = $Title.Trim()
    $value = $value -replace '\s+-\s+(Google Chrome|Microsoft Edge|Brave|Opera GX|Opera|Vivaldi|Mozilla Firefox|Chromium)$', ''
    $value = $value -replace '\s+-\s+(Memory usage|Audio playing|Muted).*$', ''
    return $value.Trim().ToLowerInvariant()
}

function Select-SRRecentlyClosedUrls {
    # Pairs closed-tab records with the URL that was closed.
    #
    # Chromium's session file stores a timestamp per closed tab but not which
    # URL was in it. The only honest reconstruction is: for each close, find
    # the URL whose *last* visit is closest before it, within a short window.
    # One record yields at most one URL, so closing three tabs can mark at most
    # three URLs, and a day of browsing can never be swept in.
    #
    # Visits before $FloorMs and closes before it are ignored, so old history
    # is never treated as recently closed.
    param(
        [object[]]$Visits = @(),
        [long[]]$ClosedAtMs = @(),
        [long]$NowMs = 0,
        [int]$WindowMinutes = 30
    )
    $result = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    if ($null -eq $ClosedAtMs -or @($ClosedAtMs).Count -eq 0 -or $WindowMinutes -le 0) { return $result }
    $windowMs = [int64]($WindowMinutes * 60000)
    if ($NowMs -le 0) { $NowMs = ([DateTimeOffset]::UtcNow).ToUnixTimeMilliseconds() }
    $floorMs = [int64]$NowMs - $windowMs

    # Last visit per URL. Older visits tell us nothing about what is open now.
    $lastVisit = @{}
    foreach ($visit in @($Visits)) {
        if ($null -eq $visit) { continue }
        $url = [string]$visit.url
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        $ms = [int64]0
        try { $ms = [int64]$visit.lastMs } catch { continue }
        if ($ms -le 0) { continue }
        $key = $url.ToLowerInvariant()
        if (-not $lastVisit.ContainsKey($key) -or $ms -gt [int64]$lastVisit[$key]) { $lastVisit[$key] = $ms }
    }

    foreach ($recordMs in @($ClosedAtMs | Sort-Object)) {
        $recordMs = [int64]$recordMs
        if ($recordMs -lt $floorMs) { continue }
        $bestKey = $null
        $bestMs = [long]0
        foreach ($key in @($lastVisit.Keys)) {
            $visitMs = [int64]$lastVisit[$key]
            if ($visitMs -gt $recordMs) { continue }
            if (($recordMs - $visitMs) -gt $windowMs) { continue }
            if ($visitMs -gt $bestMs) { $bestMs = $visitMs; $bestKey = $key }
        }
        if ($null -ne $bestKey) { [void]$result.Add($bestKey) }
    }
    return $result
}

function Get-SRChromiumHistoryTabs {
    # Chromium keeps its live tab list in the session files, but the moment a
    # tab is closed the file only records a "tab closed" event. Reading the
    # session tree alone therefore loses the tabs a user closed shortly before
    # a restore. History still has every visited URL, and each closed record
    # carries a timestamp, so the tabs that were open at the capture moment can
    # be rebuilt and the closed ones can be added back.
    param(
        [Parameter(Mandatory = $true)][string]$ProfileDirectory,
        [IntPtr]$WindowHandle = [IntPtr]::Zero,
        [datetime]$BrowserStartTime = [datetime]::MinValue,
        [int]$LookbackHours = 24,
        [bool]$AllowApproximate = $true,
        # A tab only counts as "closed shortly before the capture" when its
        # close record is this recent. Wider than a snapshot interval, so a
        # tab closed between two snapshots is still caught, but narrow enough
        # that yesterday's browsing never comes back.
        [int]$ReopenWindowMinutes = 30
    )

    $empty = [pscustomobject]@{ tabs = @(); source = 'none'; file = $null; fileAt = $null; approximate = $false; windowOrder = @() }
    if (-not $AllowApproximate) { return $empty }
    if (-not ('SessionRecovery.ChromiumHistory' -as [type])) { return $empty }
    $now = Get-Date

    $session = Get-SRChromiumSessionTabs -ProfileDirectory $ProfileDirectory
    $liveTabs = @($session.tabs)
    $windowOrder = @($session.windowOrder)

    $lookback = [Math]::Max(1, $LookbackHours)
    $since = (Get-Date).AddHours(-$lookback)
    if ($BrowserStartTime -and $BrowserStartTime -ne [datetime]::MinValue) {
        $started = $BrowserStartTime.AddMinutes(-10)
        if ($started -gt $since) { $since = $started }
    }

    $history = @([SessionRecovery.ChromiumHistory]::ReadRecent($ProfileDirectory, $since, 200))

    # Closed-tab records, oldest first, as Unix milliseconds so they can be
    # compared with History visit times.
    $closedAt = New-Object System.Collections.Generic.List[long]
    foreach ($value in @($session.closedAt)) {
        $number = [int64]0
        if ([int64]::TryParse([string]$value, [ref]$number) -and $number -gt 0) { $closedAt.Add($number) }
    }
    $closedSorted = @($closedAt.ToArray() | Sort-Object)

    $liveUrls = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($tab in $liveTabs) { [void]$liveUrls.Add(([string]$tab.url).ToLowerInvariant()) }

    # Only closes inside this window count as "closed shortly before the
    # capture". A tab closed hours ago is history, not something to reopen.
    $recentFloorMs = ([DateTimeOffset]$now.ToUniversalTime()).ToUnixTimeMilliseconds() - [int64]($ReopenWindowMinutes * 60000)
    $usableClosed = @($closedSorted | Where-Object { [int64]$_ -ge $recentFloorMs })

    # One row per URL, keyed by its *last* visit. Pairing per URL (not per
    # visit) is what bounds the result: closing three tabs can mark at most
    # three URLs as recently closed, so the merge cannot sweep in a day of
    # browsing.
    $lastVisitByUrl = [ordered]@{}
    foreach ($entry in @($history)) {
        if ($null -eq $entry) { continue }
        $url = [string]$entry.Url
        if (-not (Test-SRRestorableUrl -Url $url)) { continue }
        $key = $url.ToLowerInvariant()
        $visited = [DateTime]::MinValue
        try { $visited = [datetime]$entry.LastVisit } catch { }
        if ($visited -eq [DateTime]::MinValue) { continue }
        $rowMs = ([datetimeoffset]$visited.ToUniversalTime()).ToUnixTimeMilliseconds()
        if (-not $lastVisitByUrl.Contains($key)) {
            $lastVisitByUrl[$key] = [pscustomobject]@{
                url    = $url
                title  = [string]$entry.Title
                lastMs = $rowMs
            }
        } elseif ($rowMs -gt [int64]$lastVisitByUrl[$key].lastMs) {
            $lastVisitByUrl[$key].lastMs = $rowMs
            if (-not [string]::IsNullOrWhiteSpace([string]$entry.Title)) { $lastVisitByUrl[$key].title = [string]$entry.Title }
        }
    }

    # A URL was closed recently when a closed-tab record lands shortly after
    # its last visit: the user visited it, then closed that tab.
    $visitRows = New-Object System.Collections.Generic.List[object]
    foreach ($key in @($lastVisitByUrl.Keys)) {
        $visitRows.Add([pscustomobject]@{ url = [string]$lastVisitByUrl[$key].url; lastMs = [int64]$lastVisitByUrl[$key].lastMs })
    }
    $recentlyClosed = Select-SRRecentlyClosedUrls -Visits $visitRows.ToArray() -ClosedAtMs @($usableClosed) `
        -NowMs ([DateTimeOffset]$now.ToUniversalTime()).ToUnixTimeMilliseconds() -WindowMinutes $ReopenWindowMinutes

    $byUrl = [ordered]@{}
    foreach ($key in @($lastVisitByUrl.Keys)) {
        $row = $lastVisitByUrl[$key]
        $isLive = $liveUrls.Contains($key)
        $byUrl[$key] = [pscustomobject]@{
            matchUrl       = $key
            url            = [string]$row.url
            title          = [string]$row.title
            open           = [bool]$isLive
            recentlyClosed = [bool](-not $isLive -and $recentlyClosed.Contains($key))
            occurrences    = 1
            firstSeen      = ([DateTimeOffset]::FromUnixTimeMilliseconds([int64]$row.lastMs)).UtcDateTime
        }
    }
    foreach ($liveTab in $liveTabs) {
        $key = ([string]$liveTab.url).ToLowerInvariant()
        if (-not $byUrl.Contains($key)) {
            $byUrl[$key] = [pscustomobject]@{
                matchUrl       = $key
                url            = [string]$liveTab.url
                title          = [string]$liveTab.title
                open           = $true
                recentlyClosed = $false
                occurrences    = 1
                firstSeen      = [DateTime]::UtcNow
            }
        } else {
            $byUrl[$key].open = $true
            $byUrl[$key].recentlyClosed = $false
            if ([string]::IsNullOrWhiteSpace([string]$byUrl[$key].title)) { $byUrl[$key].title = [string]$liveTab.title }
        }
    }

    $result = New-Object System.Collections.Generic.List[object]
    foreach ($row in @($byUrl.Values)) {
        $result.Add([pscustomobject]@{
            url            = [string]$row.url
            title          = [string]$row.title
            pinned         = $false
            windowId       = 0
            matchUrl       = [string]$row.matchUrl
            occurrences    = [int]$row.occurrences
            firstSeen      = $row.firstSeen
            open           = [bool]$row.open
            recentlyClosed = [bool]$row.recentlyClosed
        })
    }

    $historyPath = Join-Path $ProfileDirectory 'History'
    $historyAt = $null
    if (Test-Path -LiteralPath $historyPath) { $historyAt = (Get-Item -LiteralPath $historyPath).LastWriteTime }
    $source = if ($result.Count -gt 0) { 'history-rebuild' } else { 'none' }
    Write-SRLog -Level DEBUG -Message ("Chromium tab rebuild for {0}: {1} url(s), {2} closed record(s)" -f $ProfileDirectory, $result.Count, $closedSorted.Count)
    return [pscustomobject]@{
        tabs        = $result.ToArray()
        source      = $source
        file        = $historyPath
        fileAt      = $historyAt
        approximate = $true
        windowOrder = $windowOrder
    }
}

function Merge-SRClosedTabExtras {
    # Adds History rows that are not in the captured snapshot (tabs that were
    # closed shortly before the capture) to the snapshot tab list. Each closed
    # record is spent on one occurrence, so reopening the same URL later never
    # hides it, and a URL the snapshot still holds is never duplicated.
    # Windows PowerShell 5.1 needs a plain loop and `Write-Output -InputObject`
    # here: @() on a typed Generic.List throws, and an object assigned into a
    # [Parameter()] variable fails.
    param(
        [object[]]$Tabs = @(),
        [object[]]$Extra = @()
    )
    $capturedTabs = New-Object System.Collections.Generic.List[object]
    $sameWindow = $true
    $firstWindow = $null
    foreach ($sourceTab in $Tabs) {
        if ($null -eq $sourceTab) { continue }
        $url = [string]$sourceTab.url
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        $windowId = 0
        if ($null -ne $sourceTab.PSObject.Properties['windowId']) { $windowId = [int]$sourceTab.windowId }
        if ($null -eq $firstWindow) { $firstWindow = $windowId } elseif ($windowId -ne $firstWindow) { $sameWindow = $false }
        $title = ''
        if ($null -ne $sourceTab.PSObject.Properties['title']) { $title = [string]$sourceTab.title }
        $pinned = $false
        if ($null -ne $sourceTab.PSObject.Properties['pinned']) { $pinned = [bool]$sourceTab.pinned }
        $capturedTabs.Add([pscustomobject]@{
            url         = $url
            title       = $title
            pinned      = $pinned
            windowId    = $windowId
            matchUrl    = $url.ToLowerInvariant()
            occurrences = 1
            firstSeen   = (Get-Date)
        })
    }
    $unplaced = New-Object System.Collections.Generic.List[object]
    foreach ($sourceTab in $Extra) {
        if ($null -eq $sourceTab) { continue }
        $url = [string]$sourceTab.url
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        $pinned = $false
        $title = ''
        if ($null -ne $sourceTab.PSObject.Properties['pinned']) { $pinned = [bool]$sourceTab.pinned }
        if ($null -ne $sourceTab.PSObject.Properties['title']) { $title = [string]$sourceTab.title }
        $unplaced.Add([pscustomobject]@{
            url         = $url
            title       = $title
            pinned      = $pinned
            windowId    = 0
            matchUrl    = $url.ToLowerInvariant()
            occurrences = 1
            firstSeen   = [DateTime]::UtcNow
        })
    }

    $result = New-Object System.Collections.Generic.List[object]
    if ($unplaced.Count -gt 0 -and $capturedTabs.Count -gt 0) {
        # Spend one occurrence per captured tab, then insert each remaining
        # closed row after the captured tabs of its window.
        $remaining = @{}
        foreach ($tab in $capturedTabs.ToArray()) {
            $key = [string]$tab.matchUrl
            $remaining[$key] = if ($remaining.ContainsKey($key)) { [int]$remaining[$key] + 1 } else { 1 }
        }
        $nextWindow = 0
        foreach ($tab in $capturedTabs.ToArray()) { $nextWindow = [Math]::Max($nextWindow, [int]$tab.windowId + 1) }
        # Closed tabs normally belong to the same window as the tabs that
        # survived it, so keep one window group unless the capture spans many.
        $extraWindow = if ($sameWindow -and $null -ne $firstWindow) { [int]$firstWindow } else { $nextWindow }
        foreach ($tab in $capturedTabs.ToArray()) { $result.Add($tab) }
        foreach ($extraTab in $unplaced.ToArray()) {
            $key = [string]$extraTab.matchUrl
            if ($remaining.ContainsKey($key) -and [int]$remaining[$key] -gt 0) {
                $remaining[$key] = [int]$remaining[$key] - 1
                continue
            }
            $extraTab.windowId = $extraWindow
            $result.Add($extraTab)
        }
    } elseif ($capturedTabs.Count -gt 0) {
        foreach ($tab in $capturedTabs.ToArray()) { $result.Add($tab) }
    } else {
        foreach ($tab in $unplaced.ToArray()) { $result.Add($tab) }
    }
    Write-Output -InputObject ($result.ToArray())
}

function Get-SRChromiumSessionTabs {
    # Reads only the live session tree: open tabs, their window order and the
    # timestamps of closed-tab records. Never falls back to History.
    param([Parameter(Mandatory = $true)][string]$ProfileDirectory)

    Initialize-SRNativeSessionHelpers
    $empty = [pscustomobject]@{ tabs = @(); closedAt = @(); windowOrder = @(); file = $null }
    $sessionsDir = Join-Path $ProfileDirectory 'Sessions'
    if (-not (Test-Path -LiteralPath $sessionsDir)) { return $empty }
    $candidates = New-Object System.Collections.Generic.List[object]
    foreach ($file in @(Get-ChildItem -LiteralPath $sessionsDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'Session_*' -or $_.Name -like 'Tabs_*' })) {
        if ($file.Length -gt 0) { $candidates.Add($file) }
    }
    foreach ($file in @($candidates | Sort-Object -Property LastWriteTime -Descending)) {
        try {
            $bytes = Get-SRFileBytes -Path $file.FullName
            $tabs = @([SessionRecovery.SessionFileReader]::Parse($bytes))
            $closed = @([SessionRecovery.SessionFileReader]::ReadClosedTabTimes($bytes))
            if ($tabs.Count -eq 0 -and $closed.Count -eq 0) { continue }
            $windowOrder = @($tabs | ForEach-Object { [int]$_.WindowId } | Select-Object -Unique)
            return [pscustomobject]@{ tabs = $tabs; closedAt = $closed; windowOrder = $windowOrder; file = $file.FullName }
        } catch {
            Write-SRLog -Level DEBUG -Message ("Could not parse session file {0}: {1}" -f $file.FullName, $_.Exception.Message)
        }
    }
    return $empty
}

function Get-SRChromiumTabs {
    param(
        [Parameter(Mandatory = $true)][string]$ProfileDirectory,
        [IntPtr]$WindowHandle = [IntPtr]::Zero,
        [datetime]$BrowserStartTime = [datetime]::MinValue,
        [int]$HistoryLookbackHours = 24,
        [bool]$AllowApproximate = $true
    )
    Initialize-SRNativeSessionHelpers

    $candidates = New-Object System.Collections.Generic.List[object]

    $sessionsDir = Join-Path $ProfileDirectory 'Sessions'
    if (Test-Path -LiteralPath $sessionsDir) {
        foreach ($file in @(Get-ChildItem -LiteralPath $sessionsDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'Session_*' -or $_.Name -like 'Tabs_*' })) {
            if ($file.Length -gt 0) { $candidates.Add($file) }
        }
    }

    foreach ($legacyName in @('Current Session', 'Last Session', 'Current Tabs', 'Last Tabs')) {
        $legacy = Join-Path $ProfileDirectory $legacyName
        if (Test-Path -LiteralPath $legacy) {
            $item = Get-Item -LiteralPath $legacy -ErrorAction SilentlyContinue
            if ($item -and $item.Length -gt 0) { $candidates.Add($item) }
        }
    }

    $ordered = @($candidates | Sort-Object -Property LastWriteTime -Descending)
    $fallback = $null

    foreach ($file in $ordered) {
        try {
            $bytes = Get-SRFileBytes -Path $file.FullName
            if ($null -eq $fallback) { $fallback = [pscustomobject]@{ File = $file; Bytes = $bytes } }

            $tabs = @([SessionRecovery.SessionFileReader]::Parse($bytes))
            $clean = New-Object System.Collections.Generic.List[object]
            foreach ($tab in $tabs) {
                if (-not (Test-SRRestorableUrl -Url $tab.Url)) { continue }
                $clean.Add([pscustomobject]@{
                    url      = [string]$tab.Url
                    title    = [string]$tab.Title
                    pinned   = [bool]$tab.Pinned
                    windowId = [int]$tab.WindowId
                })
            }
            if ($clean.Count -gt 0) {
                # The session tree only holds tabs that are open right now.
                # Merge the tabs closed shortly before this moment back in, so
                # a snapshot keeps what the user had open when it was taken.
                $merged = @($clean.ToArray())
                try {
                    $closedAt = @([SessionRecovery.SessionFileReader]::ReadClosedTabTimes($bytes))
                    if (@($closedAt).Count -gt 0) {
                        $rebuild = Get-SRChromiumHistoryTabs -ProfileDirectory $ProfileDirectory `
                            -WindowHandle $WindowHandle -BrowserStartTime $BrowserStartTime `
                            -LookbackHours $HistoryLookbackHours -AllowApproximate $AllowApproximate
                        if ($null -ne $rebuild -and @($rebuild.tabs).Count -gt 0) {
                            # Only tabs whose close record is recent are added
                            # back. Everything else in the rebuild is either
                            # still open or was closed long ago.
                            $closedOnly = @($rebuild.tabs | Where-Object {
                                ($null -ne $_.PSObject.Properties['recentlyClosed']) -and [bool]$_.recentlyClosed
                            })
                            if ($closedOnly.Count -gt 0) {
                                $merged = @(Merge-SRClosedTabExtras -Tabs $clean.ToArray() -Extra $closedOnly)
                            }
                        }
                    }
                } catch {
                    Write-SRLog -Level DEBUG -Message ("Closed-tab merge failed: {0}" -f $_.Exception.Message)
                }
                return [pscustomobject]@{
                    tabs        = @($merged)
                    source      = 'session-file'
                    file        = $file.FullName
                    fileAt      = $file.LastWriteTime
                    approximate = $false
                }
            }
        } catch {
            Write-SRLog -Level DEBUG -Message "Could not parse session file $($file.FullName): $($_.Exception.Message)"
        }
    }

    # Fallback for browser versions with a different session format. This is
    # intentionally limited: session files contain navigation history, so a
    # regex scan can include back/forward entries. It is only used when the
    # structured parser found no current tabs at all.
    if ($null -ne $fallback) {
        try {
            # Only trust the raw scan when the browser touched the file
            # recently. An old file can contain URLs from tabs that were
            # closed long ago.
            if ($fallback.File.LastWriteTime -lt (Get-Date).AddMinutes(-30)) { throw 'Session file is stale.' }
            $text = [System.Text.Encoding]::UTF8.GetString($fallback.Bytes)
            $matches = [regex]::Matches($text, '(?i)(?:https?|file)://[^\x00-\x20\x7f"''<>]+')
            $clean = New-Object System.Collections.Generic.List[object]
            $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
            foreach ($match in $matches) {
                $url = $match.Value.TrimEnd(')', ']', '}', '.', ',', ';')
                if (-not (Test-SRRestorableUrl -Url $url)) { continue }
                if ($seen.Add($url)) {
                    $clean.Add([pscustomobject]@{ url = $url; title = ''; pinned = $false; windowId = 0 })
                }
                if ($clean.Count -ge 80) { break }
            }
            if ($clean.Count -gt 0) {
                return [pscustomobject]@{
                    tabs        = $clean.ToArray()
                    source      = 'regex-fallback'
                    file        = $fallback.File.FullName
                    fileAt      = $fallback.File.LastWriteTime
                    approximate = $false
                }
            }
        } catch {
            Write-SRLog -Level DEBUG -Message "Regex tab fallback failed: $($_.Exception.Message)"
        }
    }

    # New Chromium session files can be zero bytes while the browser is
    # running. Keep the exact-session-file path above as the primary source;
    # only use live UI Automation + local History when that produced nothing.
    return Get-SRChromiumHistoryTabs -ProfileDirectory $ProfileDirectory `
        -WindowHandle $WindowHandle -BrowserStartTime $BrowserStartTime `
        -LookbackHours $HistoryLookbackHours -AllowApproximate $AllowApproximate
}

function Get-SRFirefoxDefaultProfiles {
    param([Parameter(Mandatory = $true)]$Definition)

    $profileRoot = Join-Path $Definition.userDataDir 'Profiles'
    $iniPath = Join-Path $Definition.userDataDir 'profiles.ini'
    $defaults = New-Object System.Collections.Generic.List[string]
    $all = New-Object System.Collections.Generic.List[string]

    if (Test-Path -LiteralPath $iniPath) {
        try {
            $section = ''
            $current = @{}
            $sections = @()
            foreach ($line in Get-Content -LiteralPath $iniPath) {
                if ($line -match '^\s*\[(.+)\]\s*$') {
                    if ($current.Count -gt 0) { $sections += [pscustomobject]$current }
                    $current = @{ Section = $Matches[1] }
                } elseif ($line -match '^\s*([^=]+)=(.*)$' -and $current.Count -gt 0) {
                    $current[$Matches[1].Trim()] = $Matches[2].Trim()
                }
            }
            if ($current.Count -gt 0) { $sections += [pscustomobject]$current }

            foreach ($entry in $sections) {
                # profiles.ini keys are read defensively: sections can miss
                # IsRelative or Default, and StrictMode turns a bare read on
                # the converted hashtable entry into a throw that abandons
                # every remaining profile.
                $sectionProperty = $entry.PSObject.Properties['Section']
                if ($null -eq $sectionProperty -or $sectionProperty.Value -notmatch '^Profile\d+$') { continue }
                $pathProperty = $entry.PSObject.Properties['Path']
                if ($null -eq $pathProperty -or [string]::IsNullOrWhiteSpace([string]$pathProperty.Value)) { continue }
                $isRelativeProperty = $entry.PSObject.Properties['IsRelative']
                $relative = $true
                if ($null -ne $isRelativeProperty -and $isRelativeProperty.Value -eq '0') { $relative = $false }
                # A relative Path is relative to the Firefox root, and real
                # inis include the Profiles segment themselves ("Profiles/
                # abc.default-release"). Joining onto Profiles again produced
                # Profiles\Profiles\... and skipped every real profile.
                $path = if ($relative) { Join-Path $Definition.userDataDir ([string]$pathProperty.Value) } else { [string]$pathProperty.Value }
                if (Test-Path -LiteralPath $path) {
                    $all.Add($path)
                    $defaultProperty = $entry.PSObject.Properties['Default']
                    if ($null -ne $defaultProperty -and $defaultProperty.Value -eq '1') { $defaults.Add($path) }
                }
            }
        } catch { }
    }

    if ($all.Count -eq 0 -and (Test-Path -LiteralPath $profileRoot)) {
        foreach ($dir in @(Get-ChildItem -LiteralPath $profileRoot -Directory -ErrorAction SilentlyContinue)) {
            $all.Add($dir.FullName)
        }
    }

    if ($defaults.Count -eq 0) {
        foreach ($path in $all) {
            $recovery = Join-Path $path 'sessionstore-backups\recovery.jsonlz4'
            $session = Join-Path $path 'sessionstore.jsonlz4'
            if ((Test-Path -LiteralPath $recovery) -or (Test-Path -LiteralPath $session)) {
                $defaults.Add($path)
                break
            }
        }
    }

    if ($defaults.Count -eq 0) { return @() }
    return $defaults.ToArray()
}

function Get-SRFirefoxTabs {
    param([Parameter(Mandatory = $true)][string]$ProfileDirectory)

    Initialize-SRNativeSessionHelpers
    $backups = Join-Path $ProfileDirectory 'sessionstore-backups'
    $candidates = @(
        (Join-Path $backups 'recovery.jsonlz4'),
        (Join-Path $backups 'recovery.baklz4'),
        (Join-Path $backups 'previous.jsonlz4'),
        (Join-Path $ProfileDirectory 'sessionstore.jsonlz4')
    )

    foreach ($path in $candidates) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        try {
            $item = Get-Item -LiteralPath $path
            if ($item.Length -lt 12) { continue }
            $bytes = Get-SRFileBytes -Path $path
            $jsonBytes = [SessionRecovery.MozLz4]::Decompress($bytes)
            $jsonText = [System.Text.Encoding]::UTF8.GetString($jsonBytes)
            $data = $jsonText | ConvertFrom-Json
            if ($null -eq $data.windows) { continue }

            $tabs = New-Object System.Collections.Generic.List[object]
            $windowIndex = 0
            foreach ($window in @($data.windows)) {
                $windowIndex++
                foreach ($tab in @($window.tabs)) {
                    $entries = @($tab.entries)
                    if ($entries.Count -eq 0) { continue }
                    # Firefox omits "pinned" for unpinned tabs and can omit
                    # "index"; StrictMode turns either bare read into a throw
                    # that aborts the whole session file and with it every
                    # Firefox tab this profile has open.
                    $pinned = $false
                    $pinnedProperty = $tab.PSObject.Properties['pinned']
                    if ($null -ne $pinnedProperty) { $pinned = [bool]$pinnedProperty.Value }
                    $index = $entries.Count
                    $indexProperty = $tab.PSObject.Properties['index']
                    if ($null -ne $indexProperty) {
                        try { $index = [int]$indexProperty.Value } catch { $index = $entries.Count }
                    }
                    if ($index -lt 1 -or $index -gt $entries.Count) { $index = $entries.Count }
                    $entry = $entries[$index - 1]
                    $url = [string]$entry.url
                    if (-not (Test-SRRestorableUrl -Url $url)) { continue }
                    $tabs.Add([pscustomobject]@{
                        url      = $url
                        title    = [string]$entry.title
                        pinned   = $pinned
                        windowId = $windowIndex
                    })
                }
            }
            if ($tabs.Count -gt 0) {
                return [pscustomobject]@{
                    tabs   = $tabs.ToArray()
                    source = 'firefox-sessionstore'
                    file   = $path
                    fileAt = $item.LastWriteTime
                }
            }
        } catch {
            Write-SRLog -Level DEBUG -Message "Could not parse Firefox sessionstore ${path}: $($_.Exception.Message)"
        }
    }
    return [pscustomobject]@{ tabs = @(); source = 'none'; file = $null; fileAt = $null }
}

function Get-SRFirefoxRestoreOnStartup {
    param([Parameter(Mandatory = $true)][string]$ProfileDirectory)
    $prefsPath = Join-Path $ProfileDirectory 'prefs.js'
    if (-not (Test-Path -LiteralPath $prefsPath)) { return $null }
    try {
        $text = Get-Content -LiteralPath $prefsPath -Raw -ErrorAction Stop
        $match = [regex]::Match($text, 'user_pref\("browser\.startup\.page",\s*(\d+)\)')
        if ($match.Success) { return [int]$match.Groups[1].Value }
    } catch { }
    return $null
}

function Get-SRBrowsers {
    param(
        [Parameter(Mandatory = $true)]$Windows,
        [Parameter(Mandatory = $true)]$ProcessMap,
        $Config = $null
    )

    if ($null -eq $Config) { $Config = Get-SRConfig }
    $lookbackHours = 24
    $allowApproximate = $true
    if ($null -ne $Config.PSObject.Properties['tabHistoryLookbackHours']) {
        $lookbackHours = [Math]::Max(1, [int]$Config.tabHistoryLookbackHours)
    }
    if ($null -ne $Config.PSObject.Properties['captureApproximateTabs']) {
        $allowApproximate = [bool]$Config.captureApproximateTabs
    }

    $definitions = Get-SRBrowserDefinitions
    $browsers = New-Object System.Collections.Generic.List[object]

    foreach ($definition in $definitions) {
        $matchingWindows = @($Windows | Where-Object {
            $process = $ProcessMap[[int]$_.ProcessId]
            if ($null -eq $process) { return $false }
            Test-SRBrowserProcess -Definition $definition -Process $process
        })
        if ($matchingWindows.Count -eq 0) { continue }

        $exe = Resolve-SRBrowserExe -Definition $definition -ProcessMap $ProcessMap
        if ([string]::IsNullOrWhiteSpace($exe)) { continue }

        $primaryWindow = $matchingWindows | Where-Object { -not $_.Minimized } | Select-Object -First 1
        if ($null -eq $primaryWindow) { $primaryWindow = $matchingWindows[0] }
        $browserStarted = [datetime]::MinValue
        try {
            $browserStarted = (Get-Process -Id ([int]$primaryWindow.ProcessId) -ErrorAction Stop).StartTime
        } catch { }

        $profiles = New-Object System.Collections.Generic.List[object]
        if ($definition.kind -eq 'chromium') {
            $userDataDir = Get-SRChromiumUserDataDir -Definition $definition -ProcessMap $ProcessMap
            if (-not (Test-Path -LiteralPath $userDataDir)) { continue }

            $inUse = @(Get-SRChromiumProfileNamesInUse -Definition $definition -ProcessMap $ProcessMap)
            $lastUsed = $null
            $displayNames = @{}
            $localStatePath = Join-Path $userDataDir 'Local State'
            if (Test-Path -LiteralPath $localStatePath) {
                try {
                    $localState = Get-Content -LiteralPath $localStatePath -Raw -ErrorAction Stop | ConvertFrom-Json
                    if ($null -ne $localState.profile) {
                        if ($localState.profile.last_used) { $lastUsed = [string]$localState.profile.last_used }
                        if ($null -ne $localState.profile.info_cache) {
                            foreach ($property in $localState.profile.info_cache.PSObject.Properties) {
                                $displayNames[$property.Name] = [string]$property.Value.name
                            }
                        }
                    }
                } catch { }
            }

            $profileDirs = @(Get-ChildItem -LiteralPath $userDataDir -Directory -ErrorAction SilentlyContinue | Where-Object {
                $_.Name -eq 'Default' -or $_.Name -like 'Profile *'
            })

            foreach ($directory in $profileDirs) {
                $isInUse = ($inUse.Count -eq 0) -or ($inUse -contains $directory.Name)
                $isLastUsed = ($lastUsed -eq $directory.Name)
                $sessionFileTimes = @()
                $sessionsDir = Join-Path $directory.FullName 'Sessions'
                if (Test-Path -LiteralPath $sessionsDir) {
                    $sessionFileTimes += @(Get-ChildItem -LiteralPath $sessionsDir -File -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LastWriteTime)
                }
                foreach ($legacyName in @('Current Session', 'Current Tabs', 'Last Session', 'Last Tabs')) {
                    $legacy = Join-Path $directory.FullName $legacyName
                    if (Test-Path -LiteralPath $legacy) { $sessionFileTimes += (Get-Item -LiteralPath $legacy).LastWriteTime }
                }
                $recent = $false
                if ($sessionFileTimes.Count -gt 0) {
                    $latest = $sessionFileTimes | Sort-Object -Descending | Select-Object -First 1
                    $recent = ($latest -gt (Get-Date).AddHours(-3))
                }

                # Include the profile that is actually in use. If command lines
                # do not identify one, include the last-used profile and any
                # profile whose files were touched recently.
                if ($inUse.Count -gt 0) {
                    if (-not $isInUse) { continue }
                } elseif (-not ($isLastUsed -or $recent -or ($lastUsed -eq $null -and $directory.Name -eq 'Default'))) {
                    continue
                }

                $tabData = Get-SRChromiumTabs -ProfileDirectory $directory.FullName `
                    -WindowHandle $primaryWindow.Handle -BrowserStartTime $browserStarted `
                    -HistoryLookbackHours $lookbackHours -AllowApproximate $allowApproximate
                $restoreOnStartup = Get-SRChromiumRestoreOnStartup -ProfileDirectory $directory.FullName
                $displayName = $displayNames[$directory.Name]
                if ([string]::IsNullOrWhiteSpace($displayName)) { $displayName = $directory.Name }

                $profiles.Add([pscustomobject]@{
                    directory        = $directory.Name
                    displayName      = $displayName
                    path             = $directory.FullName
                    restoreOnStartup = $restoreOnStartup
                    tabs             = @($tabData.tabs)
                    tabsSource       = $tabData.source
                    tabsApproximate  = [bool]$tabData.approximate
                    tabsFile         = $tabData.file
                    tabsFileAt       = $tabData.fileAt
                })
            }
        } else {
            $profilePaths = @(Get-SRFirefoxDefaultProfiles -Definition $definition)
            foreach ($profilePath in $profilePaths) {
                $tabData = Get-SRFirefoxTabs -ProfileDirectory $profilePath
                $restoreOnStartup = Get-SRFirefoxRestoreOnStartup -ProfileDirectory $profilePath
                $profiles.Add([pscustomobject]@{
                    directory        = Split-Path -Leaf $profilePath
                    displayName      = Split-Path -Leaf $profilePath
                    path             = $profilePath
                    restoreOnStartup = $restoreOnStartup
                    tabs             = @($tabData.tabs)
                    tabsSource       = $tabData.source
                    tabsApproximate  = $false
                    tabsFile         = $tabData.file
                    tabsFileAt       = $tabData.fileAt
                })
            }
        }

        if ($profiles.Count -eq 0) { continue }

        $browsers.Add([pscustomobject]@{
            key      = $definition.key
            name     = $definition.name
            exe      = $exe
            kind     = $definition.kind
            profiles = $profiles.ToArray()
            windows  = @($matchingWindows | ForEach-Object { [pscustomobject]@{ title = [string]$_.Title } })
        })
    }

    return $browsers.ToArray()
}

# ---------------------------------------------------------------------------
# Media players (VLC first: file resolution + playback position tracking)
# ---------------------------------------------------------------------------

# Players beyond VLC. Their window title names the file being played; the
# position is dead-reckoned from the first sighting (same idea as the VLC
# fallback) and players that accept a start-position argument resume there.
function Get-SRMediaPlayerDefinitions {
    return @(
        [pscustomobject]@{
            key         = 'mpc-hc'
            processes   = @('mpc-hc64', 'mpc-hc')
            # Window title when nothing is open.
            idleTitle   = '(?i)^(media player classic|mpc-hc|mpc-be)\b.*'
            titleTokens = 'MPC-HC|MPC-BE|Media Player Classic'
            seekKind    = 'none'
        },
        [pscustomobject]@{
            key         = 'mpc-be'
            processes   = @('mpc-be64', 'mpc-be')
            idleTitle   = '(?i)^(media player classic|mpc-be)\b.*'
            titleTokens = 'MPC-BE|Media Player Classic'
            seekKind    = 'startpos'
        },
        [pscustomobject]@{
            key         = 'mpv'
            processes   = @('mpv')
            idleTitle   = '(?i)^mpv$'
            titleTokens = 'mpv'
            seekKind    = 'start'
        },
        [pscustomobject]@{
            key         = 'potplayer'
            processes   = @('potplayermini64', 'potplayermini', 'potplayer')
            idleTitle   = '(?i)^potplayer$'
            titleTokens = 'PotPlayer|Daum PotPlayer'
            seekKind    = 'seek'
        },
        [pscustomobject]@{
            key         = 'wmplayer'
            processes   = @('wmplayer')
            idleTitle   = '(?i)^(windows media player|media player)$'
            titleTokens = 'Windows Media Player'
            seekKind    = 'none'
        }
    )
}

function ConvertTo-SRPlayerMediaTitle {
    # "song.mp3 - MPC-HC", "movie.mkv — mpv" and "PotPlayer - clip.mp4" all
    # reduce to the file name once the player token is stripped.
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][string]$TitleTokens
    )
    if ([string]::IsNullOrWhiteSpace($Title)) { return $null }
    $t = $Title.Trim()
    $t = [regex]::Replace($t, ('\s*[-–—]\s*(?:' + $TitleTokens + ')\s*$'), '', 'IgnoreCase')
    $t = [regex]::Replace($t, ('^(?:' + $TitleTokens + ')\s*[-–—]\s*'), '', 'IgnoreCase')
    if ([string]::IsNullOrWhiteSpace($t)) { return $null }
    return $t
}

function Resolve-SRMediaFileFromTitle {
    # Resolve a bare file name from a player title to a full path: first the
    # Windows Recent items (they point at the actual opened files), then a
    # shallow search of the usual media libraries.
    param([string]$Title)
    if ([string]::IsNullOrWhiteSpace($Title)) { return $null }
    if ($Title -match '^[A-Za-z]:\\' -and (Test-Path -LiteralPath $Title)) { return $Title }

    $leaf = Split-Path -Leaf $Title
    $recentDir = Join-Path $env:APPDATA 'Microsoft\Windows\Recent'
    try {
        $links = @(Get-ChildItem -LiteralPath $recentDir -Filter '*.lnk' -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -ieq ($leaf + '.lnk') } |
            Sort-Object -Property LastWriteTime -Descending)
        foreach ($link in $links) {
            $target = Get-SRShortcutTarget -ShortcutPath $link.FullName
            if (-not [string]::IsNullOrWhiteSpace($target)) { return $target }
        }
    } catch { }

    $roots = @(
        [Environment]::GetFolderPath('MyVideos'),
        [Environment]::GetFolderPath('MyMusic'),
        [Environment]::GetFolderPath('MyDocuments'),
        (Join-Path $env:USERPROFILE 'Downloads'),
        [Environment]::GetFolderPath('Desktop')
    )
    foreach ($root in $roots) {
        if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path -LiteralPath $root)) { continue }
        try {
            $hit = Get-ChildItem -LiteralPath $root -Recurse -Depth 2 -File -Filter $leaf -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($null -ne $hit) { return $hit.FullName }
        } catch { }
    }
    return $null
}

# VLC keeps its recent files and resume positions in vlc-qt-interface.ini.
# The flat format is:  list=<uri>, <uri>, ...   times=<ms>, <ms>, ...
# (parallel arrays; index 0 is the most recent). Older builds used numbered
# groups (1\size=n, 1\1=uri). VLC writes a resume time only when an input is
# stopped or the player closes cleanly, so a crash loses the current
# position. The estimator below reconstructs it between snapshots.
$script:SRVlcConfigPath = Join-Path $env:APPDATA 'vlc\vlc-qt-interface.ini'

function Get-SRVlcRecentMedia {
    $result = [pscustomobject]@{
        Paths   = New-Object System.Collections.Generic.List[string]
        TimesMs = @{}
    }
    if (-not (Test-Path -LiteralPath $script:SRVlcConfigPath)) { return $result }

    $lines = @()
    try {
        $lines = @(Get-Content -LiteralPath $script:SRVlcConfigPath -ErrorAction Stop)
    } catch {
        return $result
    }

    $inRecents = $false
    $flatUris = @()
    $flatTimes = @()
    $numbered = @{}
    foreach ($line in $lines) {
        if ($line -match '^\[(.+)\]\s*$') {
            $inRecents = ($Matches[1] -eq 'RecentsMRL')
            continue
        }
        if (-not $inRecents) { continue }
        if ($line -match '^list=(.*)$') {
            $flatUris = @($Matches[1] -split ', ')
        } elseif ($line -match '^times=(.*)$') {
            $flatTimes = @(($Matches[1] -split ',') | ForEach-Object { $_.Trim() })
        } elseif ($line -match '^(\d+)\\(\d+)=(.*)$') {
            $numbered[('{0}\{1}' -f $Matches[1], $Matches[2])] = $Matches[3]
        }
    }

    $uris = @()
    if ($flatUris.Count -gt 0) {
        $uris = $flatUris
    } else {
        for ($group = 1; $group -le 20; $group++) {
            $groupUris = @()
            for ($item = 1; $item -le 50; $item++) {
                $key = '{0}\{1}' -f $group, $item
                if (-not $numbered.ContainsKey($key)) { break }
                $groupUris += $numbered[$key]
            }
            if ($groupUris.Count -eq 0) { break }
            $uris += $groupUris
        }
    }

    # Heal URIs that contain a literal comma (the list separator). Each healed
    # entry remembers the index of the times= slot it started at: list= and
    # times= are parallel arrays, so merging two URIs must not shift every
    # later file onto its neighbour's saved position.
    $healed = New-Object System.Collections.Generic.List[string]
    $healedIndex = New-Object System.Collections.Generic.List[int]
    for ($part = 0; $part -lt $uris.Count; $part++) {
        $trimmed = ([string]$uris[$part]).Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
        if ($healed.Count -gt 0 -and $trimmed -notmatch '^[a-z][a-z0-9+.\-]*:') {
            $healed[$healed.Count - 1] = $healed[$healed.Count - 1] + ', ' + $trimmed
        } else {
            $healed.Add($trimmed)
            $healedIndex.Add($part)
        }
    }

    for ($i = 0; $i -lt $healed.Count; $i++) {
        $uri = $healed[$i]
        if ($uri -notlike 'file:///*') { continue }
        $path = $null
        try { $path = ([uri]$uri).LocalPath } catch { continue }
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        $result.Paths.Add($path)
        $timeSlot = $healedIndex[$i]
        if ($timeSlot -lt $flatTimes.Count) {
            $ms = [long]0
            try { $ms = [long][double]::Parse($flatTimes[$timeSlot], [System.Globalization.CultureInfo]::InvariantCulture) } catch { $ms = 0 }
            if ($ms -gt 0 -and -not $result.TimesMs.ContainsKey($path)) { $result.TimesMs[$path] = $ms }
        }
    }
    return $result
}

function Get-SRMediaPositionEstimate {
    # Estimates the playback position for a file that is currently open.
    #
    # The only trustworthy anchors are:
    #   1. An exact position the player itself saved (SavedPositionTrusted).
    #   2. Our own previous snapshot of the same file, in the same run.
    #
    # Process uptime is NOT an anchor. Measured on a live machine: VLC had been
    # running 291 s, the file had been playing for 5069 s (the user seeked to
    # 1:19:38), and the old code reported exactly 291 s because it assumed
    # playback began at 0 when the player started. That is a ~80 minute error
    # with no upper bound, so uptime is only used when there is genuinely
    # nothing else - and then the result is explicitly marked as a guess.
    param(
        [datetime]$Now = (Get-Date),
        # Previous estimate for this player, or $null when there is none.
        $Previous = $null,
        # Whether Previous belongs to this same file AND the same player run.
        [bool]$SameSession = $false,
        # The player's exact saved position, when it exposes one.
        [long]$SavedPositionMs = 0,
        # The player honours its own saved position on relaunch.
        [bool]$SavedPositionTrusted = $false,
        # Process start time of the player, or MinValue.
        [datetime]$PlayerStartTime = [datetime]::MinValue,
        [int]$MaxDriftMinutes = 30,
        # When false, no position is returned unless it was actually observed.
        # A caller that cannot tolerate a wrong position sets this false.
        [bool]$AllowUptimeGuess = $false,
        # True when the player's own saved position changed since the previous
        # snapshot, meaning the player wrote it during this session and it is
        # fresher than any dead reckoning.
        [bool]$SavedPositionFresh = $false,
        # CPU time the player consumed since the previous snapshot, in
        # milliseconds, and the wall-clock seconds that delta spans. Negative
        # values mean "not measured".
        [double]$CpuDeltaMs = -1,
        [double]$CpuIntervalSeconds = -1
    )

    $maxDrift = [timespan]::FromMinutes([Math]::Max(1, $MaxDriftMinutes))
    $anchorMs = [long]0
    $anchorAt = $Now
    $anchoredFromPlayer = $false
    $hasAnchor = $false

    if ($SameSession -and $null -ne $Previous) {
        # A previous entry written without an observed position is not an
        # anchor. Treating its placeholder 0 as real would turn "unknown" into
        # a fabricated position on the very next snapshot, which is the same
        # class of bug as the uptime anchor.
        $previousKnown = $true
        $knownProperty = $Previous.PSObject.Properties['positionKnown']
        if ($null -ne $knownProperty -and -not [bool]$knownProperty.Value) { $previousKnown = $false }
        if (-not $previousKnown) { $SameSession = $false }
    }

    if ($SameSession -and $null -ne $Previous) {
        # A position the player itself wrote during this session outranks
        # dead reckoning in either direction. The old rule only accepted it
        # when it moved the position forward, which left a drifted estimate
        # pinned past the end of the file even after the player reported the
        # truth. A changed saved position was written during this session
        # (players only write on stop or clean close), so it is fresh.
        if ($SavedPositionFresh -and $SavedPositionMs -gt 0) {
            if ($SavedPositionTrusted) {
                return [pscustomobject]@{
                    Known      = $true
                    PositionMs = [int64]$SavedPositionMs
                    AnchorMs   = [int64]$SavedPositionMs
                    AnchorAt   = $Now
                    FromPlayer = $true
                }
            }
            # A player that ignores its own saved position starts such an
            # input over from the beginning, so the dead-reckoned position we
            # were carrying no longer describes anything.
            return [pscustomobject]@{
                Known      = $false
                PositionMs = [int64]0
                AnchorMs   = [int64]0
                AnchorAt   = $Now
                FromPlayer = $false
            }
        }

        $previousAnchorMs = [long]0
        $previousAnchorAt = $Now
        try {
            $previousAnchorMs = [long][double]$Previous.anchorPositionMs
            $previousAnchorAt = [datetime]::Parse([string]$Previous.anchorAt, [System.Globalization.CultureInfo]::InvariantCulture)
        } catch {
            $previousAnchorMs = [long]0
            $previousAnchorAt = $Now
        }
        if ($previousAnchorAt -eq [datetime]::MinValue -or $previousAnchorAt -gt $Now) { $previousAnchorAt = $Now }
        $anchorMs = $previousAnchorMs
        $anchorAt = $previousAnchorAt
        if (($Now - $anchorAt) -gt $maxDrift) { $anchorAt = $Now - $maxDrift }
        $hasAnchor = $true

        if ($SavedPositionTrusted -and $SavedPositionMs -gt $anchorMs) {
            $anchorMs = $SavedPositionMs
            $anchorAt = $Now
            if ($null -ne $Previous -and $null -ne $Previous.PSObject.Properties['lastSeenAt']) {
                try {
                    $lastSeen = [datetime]::Parse([string]$Previous.lastSeenAt, [System.Globalization.CultureInfo]::InvariantCulture)
                    if ($lastSeen -gt [datetime]::MinValue -and $lastSeen -le $Now) { $anchorAt = $lastSeen }
                } catch { }
            }
            if (($Now - $anchorAt) -gt $maxDrift) { $anchorAt = $Now - $maxDrift }
            $anchoredFromPlayer = $true
        }
    } elseif ($SavedPositionTrusted -and $SavedPositionMs -gt 0) {
        # The player told us where it is, so this beats any guess. Uptime is
        # meaningful here in a way it never is on its own: we know the
        # position playback started from, so elapsed time since the player
        # started is time actually played, not a guess at total progress.
        $anchorMs = $SavedPositionMs
        $anchorAt = $Now
        if ($PlayerStartTime -ne [datetime]::MinValue -and
            $PlayerStartTime -gt [datetime]::MinValue -and
            $PlayerStartTime -le $Now -and
            (($Now - $PlayerStartTime) -le $maxDrift)) {
            $anchorAt = $PlayerStartTime
        }
        $anchoredFromPlayer = $true
        $hasAnchor = $true
    } elseif ($AllowUptimeGuess -and
        $PlayerStartTime -ne [datetime]::MinValue -and
        (($Now - $PlayerStartTime) -le $maxDrift)) {
        # Only a player that started moments ago and has had no time to be
        # seeked is a plausible "began at 0" anchor. Even then it is a guess.
        $anchorAt = $PlayerStartTime
        $hasAnchor = $true
    }

    if (-not $hasAnchor) {
        # Nothing observed. Say so instead of pretending.
        return [pscustomobject]@{
            Known      = $false
            PositionMs = [int64]0
            AnchorMs   = [int64]0
            AnchorAt   = $Now
            FromPlayer = $false
        }
    }

    $advanceMs = [int64](($Now - $anchorAt).TotalMilliseconds)
    if (-not $anchoredFromPlayer -and
        $CpuDeltaMs -ge 0 -and $CpuIntervalSeconds -gt 0 -and
        $CpuDeltaMs -lt ($CpuIntervalSeconds * 3)) {
        # The player consumed essentially no CPU since the last snapshot, so
        # it is paused. Dead reckoning treats wall-clock time as playback
        # time, which would walk the position through the pause and eventually
        # pin it past the end of the file. Freeze instead.
        $advanceMs = 0
        $anchorAt = $Now
    }
    $positionMs = $anchorMs + $advanceMs
    if ($positionMs -lt 0) { $positionMs = 0 }

    return [pscustomobject]@{
        Known      = $true
        PositionMs = [int64]$positionMs
        AnchorMs   = [int64]$anchorMs
        AnchorAt   = $anchorAt
        FromPlayer = [bool]$anchoredFromPlayer
    }
}

function Get-SRMediaDurationSeconds {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) { return $null }
    $shell = $null
    try {
        $shell = New-Object -ComObject Shell.Application
        $folder = $shell.Namespace((Split-Path -Parent $Path))
        if ($null -eq $folder) { return $null }
        $item = $folder.ParseName((Split-Path -Leaf $Path))
        if ($null -eq $item) { return $null }
        # "Length" is detail index 27 on Windows 10/11.
        $text = [string]$folder.GetDetailsOf($item, 27)
        if ([string]::IsNullOrWhiteSpace($text)) { return $null }
        $parts = @($text -split ':')
        if ($parts.Count -lt 2) { return $null }
        $seconds = [double]0
        for ($i = 0; $i -lt $parts.Count; $i++) {
            $value = 0.0
            if (-not [double]::TryParse($parts[$i], [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$value)) { return $null }
            $seconds = $seconds * 60 + $value
        }
        if ($seconds -le 0) { return $null }
        return [Math]::Round($seconds, 1)
    } catch {
        return $null
    } finally {
        if ($null -ne $shell) {
            try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) } catch { }
        }
    }
}

$script:SRMediaStatePath = Join-Path $script:SRRoot 'media-state.json'

function Get-SRMediaState {
    $empty = [pscustomobject]@{ players = @{} }
    if (-not (Test-Path -LiteralPath $script:SRMediaStatePath)) { return $empty }
    try {
        $saved = Get-Content -LiteralPath $script:SRMediaStatePath -Raw -ErrorAction Stop | ConvertFrom-Json
        if ($null -eq $saved -or $null -eq $saved.PSObject.Properties['players']) { return $empty }
        $map = @{}
        foreach ($property in $saved.players.PSObject.Properties) { $map[$property.Name] = $property.Value }
        return [pscustomobject]@{ players = $map }
    } catch {
        return $empty
    }
}

function Save-SRMediaState {
    param([Parameter(Mandatory = $true)]$State)
    try {
        # Atomic replace, not an in-place write: the scheduled task and the
        # tray both rewrite this file, and a reader that catches a torn write
        # would silently drop every playback anchor (position, freshness,
        # CPU baseline) back to unknown.
        $parent = Split-Path -Parent $script:SRMediaStatePath
        if (-not (Test-Path -LiteralPath $parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        $tempPath = $script:SRMediaStatePath + '.tmp'
        $json = $State | ConvertTo-Json -Depth 6
        [System.IO.File]::WriteAllText($tempPath, $json, (New-Object System.Text.UTF8Encoding($false)))
        if (Test-Path -LiteralPath $script:SRMediaStatePath -PathType Leaf) {
            $backupPath = $script:SRMediaStatePath + '.bak'
            if (Test-Path -LiteralPath $backupPath) { Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue }
            [System.IO.File]::Replace($tempPath, $script:SRMediaStatePath, $backupPath)
            Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue
        } else {
            [System.IO.File]::Move($tempPath, $script:SRMediaStatePath)
        }
    } catch {
        Write-SRLog -Level DEBUG -Message "Could not save media state: $($_.Exception.Message)"
    }
}

function ConvertTo-SRMediaTitle {
    param([string]$Title)
    # "<filename> - VLC media player" (also used while fullscreen).
    $name = [string]$Title
    $name = $name -replace '(?i)\s*-\s*VLC media player\s*$', ''
    return $name.Trim()
}

function Get-SRVlcResumeMode {
    # qt-continue in vlcrc: 0 = ask, 1 = always resume, 2 = never.
    # Only mode 1 guarantees VLC itself restarts from the saved position;
    # otherwise a reopened file starts at 0 and the saved time is stale.
    $vlcrc = Join-Path $env:APPDATA 'vlc\vlcrc'
    if (-not (Test-Path -LiteralPath $vlcrc)) { return 2 }
    try {
        foreach ($line in @(Get-Content -LiteralPath $vlcrc -ErrorAction Stop)) {
            if ($line -match '^qt-continue(?:-playback)?=(\d+)') { return [int]$Matches[1] }
        }
    } catch { }
    return 0
}

function Get-SRMediaPlayerMedia {
    param(
        [Parameter(Mandatory = $true)]$Apps,
        [Parameter(Mandatory = $true)]$Config
    )

    $state = Get-SRMediaState
    $stateDirty = $false
    $now = Get-Date
    $seenPlayer = $false

    # Dead reckoning is only meaningful over a short gap. If the player sat
    # open for hours, or the background app was not running between two
    # snapshots, the elapsed time says nothing about how much was actually
    # watched. Get-SRMediaPositionEstimate bounds every advance by this.
    $MaxPositionDriftMinutes = 30

    # Earliest start time among running VLC processes. A newly started VLC
    # usually begins playing its file immediately, so this anchors the very
    # first snapshot after the player launches.
    $vlcStart = [datetime]::MinValue
    try {
        foreach ($process in @(Get-Process -Name vlc -ErrorAction SilentlyContinue)) {
            try {
                if ($process.StartTime -gt [datetime]::MinValue -and ($vlcStart -eq [datetime]::MinValue -or $process.StartTime -lt $vlcStart)) {
                    $vlcStart = $process.StartTime
                }
            } catch { }
        }
    } catch { }

    $recents = Get-SRVlcRecentMedia

    # Total CPU time across VLC processes. Playing burns CPU; a paused player
    # does not. The delta between snapshots tells the two apart, which is the
    # only playback evidence VLC 3.x exposes (no SMTC session, no UIA time
    # label, no timestamp in the title - all verified on a live machine).
    $vlcCpuMs = -1.0
    try {
        $totalCpu = [timespan]::Zero
        $seenVlcProcess = $false
        foreach ($process in @(Get-Process -Name vlc -ErrorAction SilentlyContinue)) {
            try { $totalCpu += $process.TotalProcessorTime; $seenVlcProcess = $true } catch { }
        }
        if ($seenVlcProcess) { $vlcCpuMs = $totalCpu.TotalMilliseconds }
    } catch { }

    foreach ($app in @($Apps)) {
        if ($null -eq $app) { continue }
        $leaf = ([string]$app.name).ToLowerInvariant()
        if ($leaf -ne 'vlc') { continue }
        $seenPlayer = $true

        # Find the window actually playing something. Some files leave the
        # VLC title empty ("VLC media player"); those resolve through the
        # recents list below.
        $title = $null
        foreach ($window in @($app.windows)) {
            $candidate = ConvertTo-SRMediaTitle -Title ([string]$window.title)
            if (-not [string]::IsNullOrWhiteSpace($candidate) -and $candidate -notmatch '(?i)^vlc( media player)?$') {
                $title = $candidate
                break
            }
        }
        if ($null -eq $title -and $recents.Paths.Count -eq 0) { continue }

        $file = $null
        if ($null -ne $title) {
            foreach ($path in $recents.Paths) {
                if ((Split-Path -Leaf $path) -ieq $title) { $file = $path; break }
            }
        }
        if ($null -eq $file -or -not (Test-Path -LiteralPath $file)) {
            # VLC moves the opened file to the front of its recents while the
            # session runs, so the newest on-disk entry is the playing file
            # when the title is empty or shows metadata.
            foreach ($path in $recents.Paths) {
                if (Test-Path -LiteralPath $path) { $file = $path; break }
            }
        }
        if ($null -eq $file -or -not (Test-Path -LiteralPath $file)) { continue }
        if ($null -eq $title) { $title = Split-Path -Leaf $file }

        $savedMs = [long]0
        if ($recents.TimesMs.ContainsKey($file)) { $savedMs = [long]$recents.TimesMs[$file] }

        # Dead reckoning: advance the last known position by the time the same
        # file has stayed open between snapshots. VLC never writes the current
        # position during playback, so this is what survives a crash.
        $resumeMode = Get-SRVlcResumeMode
        $entry = $null
        if ($state.players.ContainsKey('vlc')) { $entry = $state.players['vlc'] }
        $anchoredFromVlc = $false
        $anchorMs = [long]0
        $anchorAt = $now
        $durationSeconds = $null

        $lastSeen = [datetime]::MinValue
        if ($null -ne $entry) {
            try { $lastSeen = [datetime]::Parse([string]$entry.lastSeenAt, [System.Globalization.CultureInfo]::InvariantCulture) } catch { }
            try { $durationSeconds = [double]$entry.durationSeconds } catch { $durationSeconds = $null }
        }

        # A saved position that differs from the previous snapshot was written
        # by VLC during this session, so it is fresh evidence.
        $savedFresh = $false
        if ($null -ne $entry) {
            $previousSavedMs = [long]-1
            try { $previousSavedMs = [long][double]$entry.savedPositionMs } catch { }
            if ($previousSavedMs -ge 0 -and $previousSavedMs -ne $savedMs) { $savedFresh = $true }
        }

        # CPU the player burned since the previous snapshot, with the seconds
        # that delta spans. Both negative when not measurable.
        $cpuDeltaMs = -1.0
        $cpuIntervalSeconds = -1.0
        if ($vlcCpuMs -ge 0 -and $null -ne $entry) {
            $previousCpuMs = -1.0
            try { $previousCpuMs = [double]$entry.cpuMs } catch { }
            if ($previousCpuMs -ge 0 -and $vlcCpuMs -ge $previousCpuMs) {
                $cpuDeltaMs = $vlcCpuMs - $previousCpuMs
                if ($lastSeen -gt [datetime]::MinValue -and $lastSeen -lt $now) {
                    $cpuIntervalSeconds = ($now - $lastSeen).TotalSeconds
                }
            }
        }

        $sameSession = ($null -ne $entry -and
            [string]$entry.file -eq $file -and
            $lastSeen -gt [datetime]::MinValue -and $lastSeen -lt $now -and
            ($vlcStart -eq [datetime]::MinValue -or $vlcStart -le $lastSeen))

        # VLC never writes the live position while playing (verified: the ini
        # is untouched for many minutes of playback), exposes no time through
        # UI Automation, and registers no media session. So the only honest
        # anchors are our own previous snapshot or a saved position VLC will
        # actually resume from. Uptime is not an anchor: it produced an ~80
        # minute error in the field.
        $estimate = Get-SRMediaPositionEstimate -Now $now -Previous $entry -SameSession $sameSession `
            -SavedPositionMs $savedMs -SavedPositionTrusted ($resumeMode -eq 1) `
            -PlayerStartTime $vlcStart -MaxDriftMinutes $MaxPositionDriftMinutes -AllowUptimeGuess $false `
            -SavedPositionFresh $savedFresh -CpuDeltaMs $cpuDeltaMs -CpuIntervalSeconds $cpuIntervalSeconds

        if ($null -eq $durationSeconds) { $durationSeconds = Get-SRMediaDurationSeconds -Path $file }

        if (-not $estimate.Known) {
            # Record the file, but no position. Restoring this opens the right
            # episode at the start, which is honest, instead of seeking to a
            # made-up time.
            $media = [pscustomobject]@{
                file            = $file
                title           = $title
                positionSeconds = $null
                durationSeconds = $durationSeconds
                estimated       = $true
                positionKnown   = $false
            }
            $app | Add-Member -NotePropertyName media -NotePropertyValue $media -Force
            $state.players['vlc'] = [pscustomobject]@{
                file             = $file
                savedPositionMs  = $savedMs
                anchorPositionMs = 0
                anchorAt         = $now.ToString('o')
                lastSeenAt       = $now.ToString('o')
                durationSeconds  = $durationSeconds
                positionKnown    = $false
                cpuMs            = $vlcCpuMs
            }
            $stateDirty = $true
            Write-SRLog -Level DEBUG -Message ("VLC media captured without a position (no anchor): {0}" -f $file)
            continue
        }

        $positionMs = [int64]$estimate.PositionMs
        $anchorMs = [int64]$estimate.AnchorMs
        $anchorAt = $estimate.AnchorAt
        $anchoredFromVlc = [bool]$estimate.FromPlayer

        if ($positionMs -lt 0) { $positionMs = 0 }
        if ($null -ne $durationSeconds -and $durationSeconds -gt 0) {
            $capMs = [int64]($durationSeconds * 1000) - 5000
            if ($capMs -lt 0) { $capMs = 0 }
            if ($positionMs -gt $capMs) { $positionMs = $capMs }
        }

        $media = [pscustomobject]@{
            file            = $file
            title           = $title
            positionSeconds = [Math]::Round($positionMs / 1000.0, 1)
            durationSeconds = $durationSeconds
            estimated       = (-not $anchoredFromVlc)
            positionKnown   = $true
        }
        $app | Add-Member -NotePropertyName media -NotePropertyValue $media -Force

        $state.players['vlc'] = [pscustomobject]@{
            file             = $file
            savedPositionMs  = $savedMs
            anchorPositionMs = $positionMs
            anchorAt         = $now.ToString('o')
            lastSeenAt       = $now.ToString('o')
            durationSeconds  = $durationSeconds
            cpuMs            = $vlcCpuMs
        }
        $stateDirty = $true
        Write-SRLog -Level DEBUG -Message ("VLC media captured: {0} at {1}s" -f $file, $media.positionSeconds)
    }

    # A player that is not running (or has nothing open) ends its session;
    # VLC will have written the exact position if it closed cleanly.
    if (-not $seenPlayer -and $state.players.ContainsKey('vlc')) {
        $state.players.Remove('vlc')
        $stateDirty = $true
    }

    # Other players: the window title names the file, and the position is
    # dead-reckoned from the first sighting of that file.
    $knownPlayerKeys = @{}
    foreach ($player in Get-SRMediaPlayerDefinitions) {
        foreach ($processName in @($player.processes)) { $knownPlayerKeys[$processName] = $player }
    }
    $seenKeys = @{}
    foreach ($app in @($Apps)) {
        if ($null -eq $app -or $null -ne $app.PSObject.Properties['media']) { continue }
        $player = $knownPlayerKeys[([string]$app.name).ToLowerInvariant()]
        if ($null -eq $player) { continue }

        $rawTitle = $null
        foreach ($window in @($app.windows)) {
            $candidate = ([string]$window.title).Trim()
            if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
            if ($candidate -match [string]$player.idleTitle) { continue }
            $rawTitle = $candidate
            break
        }
        if ($null -eq $rawTitle) { continue }

        $title = ConvertTo-SRPlayerMediaTitle -Title $rawTitle -TitleTokens ([string]$player.titleTokens)
        if ([string]::IsNullOrWhiteSpace($title)) { continue }
        $file = Resolve-SRMediaFileFromTitle -Title $title
        if ([string]::IsNullOrWhiteSpace($file)) { continue }
        $seenKeys[[string]$player.key] = $true

        # mpv only: ask its JSON IPC pipe for the exact position first. When
        # mpv runs without --input-ipc-server that fails, so fall through to
        # the watch_later file, which is exact and always written on quit.
        $mpvExact = $null
        if ([string]$player.key -eq 'mpv') { $mpvExact = Get-SRMpvPlayback }

        # Players that really do record a position: mpv (watch_later) and
        # MPC-HC (MediaHistory). Verified empirically. MPC-BE and PotPlayer
        # were checked the same way and store nothing usable.
        $exact = Get-SRMediaPlayerExactPosition -Key ([string]$player.key) -MediaPath $file

        $entry = $null
        if ($state.players.ContainsKey([string]$player.key)) { $entry = $state.players[[string]$player.key] }
        $sameSession = ($null -ne $entry -and [string]$entry.file -eq $file)
        # These players expose no reliable live position, so the same rule
        # applies as for VLC: only our own previous snapshot or an exact
        # recorded position is an anchor.
        if ($exact.Known) {
            # An exact recorded position wins over dead reckoning outright.
            $estimate = [pscustomobject]@{
                Known      = $true
                PositionMs = [int64]$exact.PositionMs
                AnchorMs   = [int64]$exact.PositionMs
                AnchorAt   = $now
                FromPlayer = $true
            }
        } else {
            $estimate = Get-SRMediaPositionEstimate -Now $now -Previous $entry -SameSession $sameSession `
                -MaxDriftMinutes $MaxPositionDriftMinutes -AllowUptimeGuess $false
        }
        $anchorMs = [int64]$estimate.AnchorMs
        $anchorAt = $estimate.AnchorAt

        $durationSeconds = Get-SRMediaDurationSeconds -Path $file

        if (-not $estimate.Known -and
            -not ($null -ne $mpvExact -and $null -ne $mpvExact.Position -and [double]$mpvExact.Position -ge 0)) {
            $media = [pscustomobject]@{
                file            = $file
                title           = Split-Path -Leaf $file
                positionSeconds = $null
                durationSeconds = $durationSeconds
                estimated       = $true
                positionKnown   = $false
            }
            $app | Add-Member -NotePropertyName media -NotePropertyValue $media -Force
            $state.players[[string]$player.key] = [pscustomobject]@{
                file             = $file
                savedPositionMs  = [long]0
                anchorPositionMs = 0
                anchorAt         = $now.ToString('o')
                lastSeenAt       = $now.ToString('o')
                durationSeconds  = $durationSeconds
                positionKnown    = $false
            }
            $stateDirty = $true
            Write-SRLog -Level DEBUG -Message ("{0} media captured without a position: {1}" -f $player.key, $file)
            continue
        }

        $positionMs = [int64]$estimate.PositionMs
        if ($positionMs -lt 0) { $positionMs = 0 }
        $estimated = $true
        if ($null -ne $mpvExact -and $null -ne $mpvExact.Position -and [double]$mpvExact.Position -ge 0) {
            # Exact state straight from the player.
            $positionMs = [int64]([double]$mpvExact.Position * 1000)
            $anchorMs = $positionMs
            $anchorAt = $now
            $estimated = $false
            if ($null -ne $mpvExact.Duration -and [double]$mpvExact.Duration -gt 0) { $durationSeconds = [double]$mpvExact.Duration }
            if (-not [string]::IsNullOrWhiteSpace([string]$mpvExact.File) -and (Test-Path -LiteralPath ([string]$mpvExact.File))) {
                $file = [string]$mpvExact.File
            }
        }
        if ($null -ne $durationSeconds -and $durationSeconds -gt 0) {
            $capMs = [int64]($durationSeconds * 1000) - 5000
            if ($capMs -lt 0) { $capMs = 0 }
            if ($positionMs -gt $capMs) { $positionMs = $capMs }
        }

        $media = [pscustomobject]@{
            file            = $file
            title           = Split-Path -Leaf $file
            positionSeconds = [Math]::Round($positionMs / 1000.0, 1)
            durationSeconds = $durationSeconds
            estimated       = $estimated
            positionKnown   = $true
        }
        $app | Add-Member -NotePropertyName media -NotePropertyValue $media -Force
        $state.players[[string]$player.key] = [pscustomobject]@{
            file             = $file
            savedPositionMs  = [long]0
            anchorPositionMs = $positionMs
            anchorAt         = $now.ToString('o')
            lastSeenAt       = $now.ToString('o')
            durationSeconds  = $durationSeconds
        }
        $stateDirty = $true
        Write-SRLog -Level DEBUG -Message ("{0} media captured: {1} at {2}s" -f $player.key, $file, $media.positionSeconds)
    }
    foreach ($player in Get-SRMediaPlayerDefinitions) {
        if (-not $seenKeys.ContainsKey([string]$player.key) -and $state.players.ContainsKey([string]$player.key)) {
            $state.players.Remove([string]$player.key)
            $stateDirty = $true
        }
    }

    if ($stateDirty) { Save-SRMediaState -State $state }
}

function Get-SRMediaLaunchArguments {
    param(
        [Parameter(Mandatory = $true)][string]$ExePath,
        $Media
    )
    if ($null -eq $Media) { return $null }
    $file = [string]$Media.file
    if ([string]::IsNullOrWhiteSpace($file) -or -not (Test-Path -LiteralPath $file)) { return $null }
    # The media path reaches this point from the snapshot, which is user
    # data: an imported or hand-edited snapshot must not send the restore to
    # a network share (an outbound SMB handshake) or a removable drive. The
    # media file gets exactly the same screen as a program path.
    $fileCheck = Test-SRLocalFixedPath -Path $file
    if (-not $fileCheck.Ok) {
        Write-SRLog -Level WARN -Message ("Media file not restored: {0} ({1})" -f $file, $fileCheck.Reason)
        return $null
    }

    $leaf = [System.IO.Path]::GetFileNameWithoutExtension($ExePath).ToLowerInvariant()
    # A snapshot may hold no position at all when nothing observed one. Opening
    # the file at the start is correct then; seeking to a guess is not.
    $position = 0.0
    $positionKnown = $true
    $knownProperty = $Media.PSObject.Properties['positionKnown']
    if ($null -ne $knownProperty -and -not [bool]$knownProperty.Value) { $positionKnown = $false }
    if ($null -eq $Media.positionSeconds) { $positionKnown = $false }
    if ($positionKnown) {
        try { $position = [double]$Media.positionSeconds } catch { $position = 0.0; $positionKnown = $false }
    }

    if ($leaf -eq 'vlc') {
        $arguments = New-Object System.Collections.Generic.List[string]
        if ($position -ge 10) {
            # Suppress VLC's own (stale) resume prompt so our position wins.
            $arguments.Add('--qt-continue=2')
            $arguments.Add(('--start-time={0}' -f [int][Math]::Floor($position)))
        }
        $arguments.Add($file)
        return $arguments.ToArray()
    }
    if ($leaf -eq 'mpv') {
        $arguments = New-Object System.Collections.Generic.List[string]
        if ($position -ge 10) { $arguments.Add(('--start={0}' -f [int][Math]::Floor($position))) }
        $arguments.Add($file)
        return $arguments.ToArray()
    }
    if ($leaf -like 'potplayer*') {
        $arguments = New-Object System.Collections.Generic.List[string]
        if ($position -ge 10) {
            $span = [timespan]::FromSeconds([int][Math]::Floor($position))
            $arguments.Add(('/seek={0:00}:{1:00}:{2:00}' -f [int]$span.TotalHours, $span.Minutes, $span.Seconds))
        }
        $arguments.Add($file)
        return $arguments.ToArray()
    }
    if ($leaf -eq 'mpc-be' -or $leaf -eq 'mpc-be64') {
        $arguments = New-Object System.Collections.Generic.List[string]
        if ($position -ge 10) { $arguments.Add(('/startpos {0}' -f [int][Math]::Floor($position))) }
        $arguments.Add($file)
        return $arguments.ToArray()
    }
    if ($leaf -eq 'mpc-hc' -or $leaf -eq 'mpc-hc64') {
        # MPC-HC takes /start in MILLISECONDS as a separate argument. It also
        # used to fall through to "open the file", so a captured position was
        # never applied at all.
        $arguments = New-Object System.Collections.Generic.List[string]
        if ($position -ge 10) { $arguments.Add('/start') ; $arguments.Add(('{0}' -f [int64]([Math]::Floor($position) * 1000))) }
        $arguments.Add($file)
        return $arguments.ToArray()
    }
    return @($file)
}

function Get-SRMpvWatchLaterPosition {
    # Exact resume position from mpv's own watch_later file.
    #
    # Verified against mpv 0.41: the file name is the uppercase MD5 of the
    # full file path, and the contents hold the position as a line
    #   start=125.066667
    # mpv only writes this on a clean quit (or when --save-position-on-quit is
    # on and playback is replaced), so a hard crash still leaves the previous
    # value - which is the position playback actually continued from.
    param(
        [Parameter(Mandatory = $true)][string]$MediaPath,
        [string[]]$SearchDirs = @()
    )
    $result = [pscustomobject]@{ Known = $false; PositionMs = [long]0; Source = '' }
    if ([string]::IsNullOrWhiteSpace($MediaPath)) { return $result }

    if ($null -eq $SearchDirs -or @($SearchDirs).Count -eq 0) {
        $SearchDirs = @(
            (Join-Path $env:APPDATA 'mpv\watch_later'),
            (Join-Path $env:LOCALAPPDATA 'mpv\watch_later'),
            (Join-Path $env:APPDATA 'mpv.net\watch_later')
        )
    }

    $hash = ''
    try {
        $md5 = [System.Security.Cryptography.MD5]::Create()
        try {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$MediaPath)
            $hash = (($md5.ComputeHash($bytes) | ForEach-Object { $_.ToString('X2') }) -join '')
        } finally { $md5.Dispose() }
    } catch { return $result }
    if ([string]::IsNullOrWhiteSpace($hash)) { return $result }

    foreach ($dir in @($SearchDirs)) {
        if ([string]::IsNullOrWhiteSpace($dir) -or -not (Test-Path -LiteralPath $dir)) { continue }
        # mpv writes the name uppercase; match case-insensitively regardless.
        $candidate = Join-Path $dir $hash
        if (-not (Test-Path -LiteralPath $candidate)) { continue }
        try {
            foreach ($line in @(Get-Content -LiteralPath $candidate -ErrorAction Stop)) {
                if ($line -match '^\s*start\s*=\s*(-?[0-9]*\.?[0-9]+)\s*$') {
                    $seconds = 0.0
                    if ([double]::TryParse($Matches[1], [System.Globalization.NumberStyles]::Float,
                            [System.Globalization.CultureInfo]::InvariantCulture, [ref]$seconds) -and $seconds -ge 0) {
                        return [pscustomobject]@{
                            Known      = $true
                            PositionMs = [int64]($seconds * 1000)
                            Source     = 'mpv-watch-later'
                        }
                    }
                }
            }
        } catch { }
    }
    return $result
}

function Get-SRMpcHcPosition {
    # Exact position from MPC-HC's own resume store.
    #
    # Verified against MPC-HC 2.8.4: positions live under
    #   HKCU\Software\MPC-HC\MPC-HC\MediaHistory\<random id>
    # with "Filename" and "FilePosition" (milliseconds). MPC-HC only keeps
    # them when Settings\RememberFilePos is on; when it is off the player
    # itself will not resume, so there is nothing to restore either.
    param([Parameter(Mandatory = $true)][string]$MediaPath)
    $result = [pscustomobject]@{ Known = $false; PositionMs = [long]0; Source = '' }
    if ([string]::IsNullOrWhiteSpace($MediaPath)) { return $result }
    if (-not (Test-Path -LiteralPath 'HKCU:\Software\MPC-HC\MPC-HC\MediaHistory')) { return $result }

    try {
        foreach ($key in @(Get-ChildItem 'HKCU:\Software\MPC-HC\MPC-HC\MediaHistory' -ErrorAction SilentlyContinue)) {
            $props = $null
            try { $props = Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction Stop } catch { continue }
            $name = ''
            $position = [long]0
            $nameProperty = $props.PSObject.Properties['Filename']
            if ($null -eq $nameProperty) { continue }
            $name = [string]$nameProperty.Value
            if ($name -ine $MediaPath) { continue }
            $positionProperty = $props.PSObject.Properties['FilePosition']
            if ($null -ne $positionProperty -and $null -ne $positionProperty.Value) {
                $parsed = [int64]0
                if ([int64]::TryParse([string]$positionProperty.Value, [ref]$parsed)) { $position = $parsed }
            }
            if ($position -gt 0) {
                return [pscustomobject]@{ Known = $true; PositionMs = $position; Source = 'mpc-hc-history' }
            }
        }
    } catch { }
    return $result
}

function Get-SRMediaPlayerExactPosition {
    # Routes to the reader for players that really do record a position.
    # MPC-BE and PotPlayer expose nothing usable: verified by diffing their
    # whole settings store across a play/quit cycle, MPC-BE never writes a
    # position, and PotPlayer's "Positions" key holds only window geometry.
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [Parameter(Mandatory = $true)][string]$MediaPath
    )
    $none = [pscustomobject]@{ Known = $false; PositionMs = [long]0; Source = '' }
    switch ([string]$Key) {
        'mpv' { return Get-SRMpvWatchLaterPosition -MediaPath $MediaPath }
        'mpc-hc' { return Get-SRMpcHcPosition -MediaPath $MediaPath }
        default { return $none }
    }
}

function Get-SRMpvPlayback {
    # Exact playback state from mpv's JSON IPC pipe. Only available when mpv
    # was started with --input-ipc-server; everything else keeps the
    # title-based estimate.
    param([string[]]$PipeNames = @('mpvsocket', 'mpvpipe', 'mpv-socket'))
    foreach ($name in @($PipeNames)) {
        $pipe = $null
        try {
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $name, [System.IO.Pipes.PipeDirection]::InOut)
            $pipe.Connect(400)
            $writer = New-Object System.IO.StreamWriter($pipe)
            $writer.AutoFlush = $true
            $writer.NewLine = "`n"
            $reader = New-Object System.IO.StreamReader($pipe)
            # mpv sends no greeting on connect - the only unsolicited lines
            # are events, and a paused player emits none. A synchronous
            # ReadLine here had no timeout, so one idle mpv could block the
            # snapshot pipeline (which holds the save lock) indefinitely.
            # Requests go out immediately; the reply loop below is bounded.

            $answers = @{}
            $requests = @(
                @{ Id = 101; Command = 'path' },
                @{ Id = 102; Command = 'time-pos' },
                @{ Id = 103; Command = 'duration' },
                @{ Id = 104; Command = 'pause' }
            )
            foreach ($request in $requests) {
                $writer.WriteLine(('{{"command":["get_property","{0}"],"request_id":{1}}}' -f $request.Command, $request.Id))
            }
            $deadline = [DateTime]::UtcNow.AddMilliseconds(1200)
            while ([DateTime]::UtcNow -lt $deadline -and $answers.Count -lt $requests.Count) {
                $task = $reader.ReadLineAsync()
                if (-not $task.Wait(250)) { continue }
                $line = $task.Result
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                try {
                    $reply = $line | ConvertFrom-Json
                    if ($null -ne $reply -and $null -ne $reply.PSObject.Properties['request_id']) {
                        $answers[[int]$reply.request_id] = $reply
                    }
                } catch { }
            }
            $path = $null
            $timePos = $null
            $duration = $null
            $paused = $false
            try { if ($answers.ContainsKey(101) -and $answers[101].data) { $path = [string]$answers[101].data } } catch { }
            try { if ($answers.ContainsKey(102) -and $null -ne $answers[102].data) { $timePos = [double]$answers[102].data } } catch { }
            try { if ($answers.ContainsKey(103) -and $null -ne $answers[103].data) { $duration = [double]$answers[103].data } } catch { }
            try { if ($answers.ContainsKey(104)) { $paused = [bool]$answers[104].data } } catch { }
            if ([string]::IsNullOrWhiteSpace($path) -and $null -eq $timePos) { continue }
            try { $reader.Dispose() } catch { }
            try { $writer.Dispose() } catch { }
            try { $pipe.Dispose() } catch { }
            return [pscustomobject]@{
                File        = $path
                Position    = $timePos
                Duration    = $duration
                Paused      = $paused
                PipeName    = $name
            }
        } catch {
            if ($null -ne $pipe) { try { $pipe.Dispose() } catch { } }
        }
    }
    return $null
}

# ---------------------------------------------------------------------------
# Virtual desktops, monitor layout, remote sessions
# ---------------------------------------------------------------------------

$script:SRVirtualDesktopType = $null
function Get-SRVirtualDesktopHelper {
    # Documented IVirtualDesktopManager: it can read which desktop a window is
    # on and move windows. Best-effort only; every failure is non-fatal.
    if ($null -ne $script:SRVirtualDesktopType) { return $script:SRVirtualDesktopType }
    try {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace SessionRecovery
{
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    public interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, out bool onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    [ComImport]
    [Guid("aa509086-5ca9-4c25-b814-4ce35a3a0e10")]
    public class VirtualDesktopManagerComObject { }

    public static class VirtualDesktop
    {
        public static string GetDesktopId(IntPtr window)
        {
            try
            {
                IVirtualDesktopManager manager = (IVirtualDesktopManager)new VirtualDesktopManagerComObject();
                Guid id;
                int hr = manager.GetWindowDesktopId(window, out id);
                if (hr != 0 || id == Guid.Empty) return null;
                return id.ToString("D");
            }
            catch { return null; }
        }

        public static bool MoveToDesktop(IntPtr window, string desktopIdText)
        {
            try
            {
                Guid id = new Guid(desktopIdText);
                IVirtualDesktopManager manager = (IVirtualDesktopManager)new VirtualDesktopManagerComObject();
                int hr = manager.MoveWindowToDesktop(window, ref id);
                return hr == 0;
            }
            catch { return false; }
        }

        public static void QueueMove(int processId, string desktopIdText, int timeoutMs)
        {
            // Own background thread: wait for the process to show its main
            // window, then move it to the desktop it was captured on. If the
            // desktop no longer exists (rebuilt profile, different machine)
            // the call simply fails and the window stays where Windows put it.
            System.Threading.Thread thread = new System.Threading.Thread(delegate()
            {
                try { MoveProcessWhenReady(processId, desktopIdText, timeoutMs); }
                catch { }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private static void MoveProcessWhenReady(int processId, string desktopIdText, int timeoutMs)
        {
            try
            {
                IntPtr handle = IntPtr.Zero;
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(500, timeoutMs));
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(processId);
                        process.Refresh();
                        if (process.MainWindowHandle != IntPtr.Zero) { handle = process.MainWindowHandle; break; }
                    }
                    catch { break; }
                    System.Threading.Thread.Sleep(250);
                }
                if (handle == IntPtr.Zero) return;
                System.Threading.Thread.Sleep(400);
                try
                {
                    System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(processId);
                    process.Refresh();
                    if (process.MainWindowHandle != IntPtr.Zero) handle = process.MainWindowHandle;
                }
                catch { }
                MoveToDesktop(handle, desktopIdText);
            }
            catch { }
        }
    }
}
'@ -ErrorAction Stop
        $script:SRVirtualDesktopType = $true
    } catch {
        $script:SRVirtualDesktopType = $false
    }
    return $script:SRVirtualDesktopType
}

function Get-SRWindowDesktopId {
    param([Parameter(Mandatory = $true)][IntPtr]$WindowHandle)
    if (-not (Get-SRVirtualDesktopHelper)) { return $null }
    try {
        return [SessionRecovery.VirtualDesktop]::GetDesktopId($WindowHandle)
    } catch { return $null }
}

function Move-SRWindowToDesktop {
    param(
        [Parameter(Mandatory = $true)][IntPtr]$WindowHandle,
        [Parameter(Mandatory = $true)][string]$DesktopId
    )
    if (-not (Get-SRVirtualDesktopHelper)) { return $false }
    try {
        return [bool][SessionRecovery.VirtualDesktop]::MoveToDesktop($WindowHandle, $DesktopId)
    } catch { return $false }
}

function Get-SRMonitors {
    # Current monitor layout, remembered in each snapshot so restore can map
    # windows from missing monitors instead of only clamping them.
    $result = New-Object System.Collections.Generic.List[object]
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        foreach ($screen in @([System.Windows.Forms.Screen]::AllScreens)) {
            $bounds = $screen.Bounds
            $result.Add([pscustomobject]@{
                device  = [string]$screen.DeviceName
                x       = [int]$bounds.X
                y       = [int]$bounds.Y
                width   = [int]$bounds.Width
                height  = [int]$bounds.Height
                primary = [bool]$screen.Primary
            })
        }
    } catch { }
    return $result.ToArray()
}

function ConvertTo-SRScreenPlacement {
    # Translates a captured window position into the current monitor layout.
    # Same device present: keep coordinates. Monitor missing (undocked laptop):
    # keep the window's relative position on the best-matching current monitor
    # instead of dumping it at a clamped screen edge.
    param(
        [Parameter(Mandatory = $true)]$Placement,
        $SnapshotMonitors
    )
    if ($null -eq $Placement) { return $Placement }
    $current = @(Get-SRMonitors)
    if ($current.Count -eq 0) { return $Placement }

    if (@($SnapshotMonitors).Count -eq 0) {
        # Old snapshot without monitor info: keep as-is, the placer clamps.
        return $Placement
    }

    $centerX = $Placement.X + [int]($Placement.Width / 2)
    $centerY = $Placement.Y + [int]($Placement.Height / 2)

    $source = $null
    foreach ($monitor in @($SnapshotMonitors)) {
        if ($centerX -ge [int]$monitor.x -and $centerX -lt ([int]$monitor.x + [int]$monitor.width) -and
            $centerY -ge [int]$monitor.y -and $centerY -lt ([int]$monitor.y + [int]$monitor.height)) {
            $source = $monitor
            break
        }
    }
    if ($null -eq $source) { return $Placement }

    foreach ($monitor in $current) {
        if ([string]::Equals([string]$monitor.device, [string]$source.device, [System.StringComparison]::OrdinalIgnoreCase)) {
            # The captured monitor still exists: coordinates stay valid.
            return $Placement
        }
    }

    # Monitor is gone. Prefer the primary, else the largest remaining screen.
    $target = @($current | Where-Object { $_.primary } | Select-Object -First 1)
    if ($target.Count -eq 0) {
        $target = @($current | Sort-Object -Property @{ Expression = { $_.width * $_.height } } -Descending | Select-Object -First 1)
    }
    if ($target.Count -eq 0) { return $Placement }
    $target = $target[0]

    $sourceWidth = [Math]::Max(1, [int]$source.width)
    $sourceHeight = [Math]::Max(1, [int]$source.height)
    $fractionX = ([double]($centerX - [int]$source.x)) / $sourceWidth
    $fractionY = ([double]($centerY - [int]$source.y)) / $sourceHeight

    $width = [Math]::Min([int]$Placement.Width, [int]$target.width)
    $height = [Math]::Min([int]$Placement.Height, [int]$target.height)
    $x = [int]$target.x + [int][Math]::Round($fractionX * ([int]$target.width - $width))
    $y = [int]$target.y + [int][Math]::Round($fractionY * ([int]$target.height - $height))
    $x = [Math]::Max([int]$target.x, [Math]::Min($x, [int]$target.x + [int]$target.width - $width))
    $y = [Math]::Max([int]$target.y, [Math]::Min($y, [int]$target.y + [int]$target.height - $height))

    return [pscustomobject]@{
        X        = $x
        Y        = $y
        Width    = $width
        Height   = $height
        Maximized = [bool]$Placement.Maximized
    }
}

function Get-SRRemoteSessions {
    # PuTTY session names and Remote Desktop targets that were actually open,
    # so restore can reconnect to them instead of opening a blank client.
    param([Parameter(Mandatory = $true)]$Windows)

    $result = New-Object System.Collections.Generic.List[object]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

    $puttySessions = @()
    try {
        $sessionsKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\SimonTatham\PuTTY\Sessions')
        if ($null -ne $sessionsKey) {
            try {
                foreach ($name in $sessionsKey.GetSubKeyNames()) {
                    $decoded = [Uri]::UnescapeDataString($name.Replace('%20', ' '))
                    $puttySessions += $decoded
                }
            } finally { $sessionsKey.Dispose() }
        }
    } catch { }

    foreach ($window in @($Windows)) {
        $processName = ([string]$window.ProcessName).ToLowerInvariant()
        $title = ([string]$window.Title).Trim()
        if ([string]::IsNullOrWhiteSpace($title)) { continue }
        if ($processName -eq 'putty') {
            $session = $title -replace '(?i)\s*-\s*PuTTY\s*$', ''
            if ($session -and ($puttySessions -contains $session)) {
                $key = 'putty:' + $session
                if ($seen.Add($key)) {
                    $result.Add([pscustomobject]@{ kind = 'putty'; session = $session; title = $title })
                }
            }
        } elseif ($processName -eq 'mstsc') {
            $target = $title -replace '(?i)\s*-\s*(Remote Desktop Connection|Connexion Bureau à distance|Editor de conexão de área de trabalho remota)\s*$', ''
            if ($target) {
                $key = 'rdp:' + $target
                if ($seen.Add($key)) {
                    $result.Add([pscustomobject]@{ kind = 'rdp'; target = $target; title = $title })
                }
            }
        }
    }
    return $result.ToArray()
}

function Resolve-SRRdpFile {
    # Finds the .rdp file for a captured Remote Desktop window title, if any.
    param([Parameter(Mandatory = $true)][string]$Target)
    $candidates = @()
    try { $candidates += (Join-Path [Environment]::GetFolderPath('MyDocuments') ($Target + '.rdp')) } catch { }
    try { $candidates += (Join-Path [Environment]::GetFolderPath('MyDocuments') $Target) } catch { }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    return $null
}

# ---------------------------------------------------------------------------
# Snapshot comparison and restore preview
# ---------------------------------------------------------------------------

function Compare-SRSnapshot {
    # Side-by-side diff of two snapshots: which apps, folders and tabs were
    # added or removed between two moments.
    param(
        [Parameter(Mandatory = $true)]$Reference,
        [Parameter(Mandatory = $true)]$Difference
    )
    $appNameOf = {
        param($App)
        # Older snapshots can miss displayName; StrictMode makes a bare read
        # throw and would kill the whole comparison.
        $n = ''
        $displayNameProperty = $App.PSObject.Properties['displayName']
        if ($null -ne $displayNameProperty) { $n = [string]$displayNameProperty.Value }
        if ([string]::IsNullOrWhiteSpace($n)) { $n = [string]$App.name }
        if ([string]::IsNullOrWhiteSpace($n)) { $n = [string]$App.exe }
        return $n
    }
    $refApps = @(@($Reference.apps) | ForEach-Object { & $appNameOf $_ } | Where-Object { $_ })
    $diffApps = @(@($Difference.apps) | ForEach-Object { & $appNameOf $_ } | Where-Object { $_ })
    $refFolders = @(@($Reference.explorer) | ForEach-Object { [string]$_ } | Where-Object { $_ })
    $diffFolders = @(@($Difference.explorer) | ForEach-Object { [string]$_ } | Where-Object { $_ })
    $refUrls = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $diffUrls = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($browser in @($Reference.browsers)) {
        foreach ($profile in @($browser.profiles)) {
            foreach ($tab in @($profile.tabs)) {
                $urlProperty = $tab.PSObject.Properties['url']
                if ($null -ne $urlProperty -and $urlProperty.Value) { [void]$refUrls.Add([string]$urlProperty.Value) }
            }
        }
    }
    foreach ($browser in @($Difference.browsers)) {
        foreach ($profile in @($browser.profiles)) {
            foreach ($tab in @($profile.tabs)) {
                $urlProperty = $tab.PSObject.Properties['url']
                if ($null -ne $urlProperty -and $urlProperty.Value) { [void]$diffUrls.Add([string]$urlProperty.Value) }
            }
        }
    }
    $refDev = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $diffDev = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    # Older snapshots predate devWorkspaces. Avoid a StrictMode error
    # when comparing them with a newer capture.
    foreach ($side in @(@{ Snapshot = $Reference; Paths = $refDev }, @{ Snapshot = $Difference; Paths = $diffDev })) {
        $workspaces = $side.Snapshot.PSObject.Properties['devWorkspaces']
        if ($null -eq $workspaces) { continue }
        foreach ($workspace in $workspaces.Value) {
            if ($null -eq $workspace) { continue }
            $foldersProperty = $workspace.PSObject.Properties['folders']
            if ($null -eq $foldersProperty) { continue }
            foreach ($folder in $foldersProperty.Value) { [void]$side.Paths.Add([string]$folder) }
        }
    }

    return [pscustomobject]@{
        AppsAdded        = @($diffApps | Where-Object { $refApps -notcontains $_ })
        AppsRemoved      = @($refApps | Where-Object { $diffApps -notcontains $_ })
        FoldersAdded     = @($diffFolders | Where-Object { $refFolders -notcontains $_ })
        FoldersRemoved   = @($refFolders | Where-Object { $diffFolders -notcontains $_ })
        TabsAdded        = @($diffUrls | Where-Object { -not $refUrls.Contains($_) })
        TabsRemoved      = @($refUrls | Where-Object { -not $diffUrls.Contains($_) })
        DevFoldersAdded  = @($diffDev | Where-Object { -not $refDev.Contains($_) })
        DevFoldersRemoved = @($refDev | Where-Object { -not $diffDev.Contains($_) })
    }
}

function Get-SRRestorePreview {
    # What a restore would do right now: which apps are already running, which
    # will start, and which are missing from this machine.
    param([Parameter(Mandatory = $true)]$Plan)
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($app in @($Plan.apps)) {
        if ($null -eq $app) { continue }
        $exe = [string]$app.exe
        $state = 'will-start'
        if ([string]::IsNullOrWhiteSpace($exe) -or -not (Test-Path -LiteralPath $exe)) { $state = 'missing' }
        elseif (Test-SRExeRunning -ExePath $exe) { $state = 'running' }
        $rows.Add([pscustomobject]@{
            Kind  = 'app'
            Name  = if ($app.name) { [string]$app.name } else { $exe }
            State = $state
        })
    }
    foreach ($folder in @($Plan.explorer)) {
        if ([string]::IsNullOrWhiteSpace([string]$folder)) { continue }
        $rows.Add([pscustomobject]@{
            Kind  = 'folder'
            Name  = [string]$folder
            State = if (Test-Path -LiteralPath ([string]$folder)) { 'will-open' } else { 'missing' }
        })
    }
    foreach ($browser in @($Plan.browsers)) {
        if ($null -eq $browser) { continue }
        $exe = [string]$browser.exe
        $state = 'will-start'
        if ([string]::IsNullOrWhiteSpace($exe) -or -not (Test-Path -LiteralPath $exe)) { $state = 'missing' }
        elseif (Test-SRExeRunning -ExePath $exe) { $state = 'running' }
        $rows.Add([pscustomobject]@{
            Kind  = 'browser'
            Name  = [string]$browser.name
            State = $state
        })
    }
    return [pscustomobject]@{
        Rows       = $rows.ToArray()
        Running    = @($rows | Where-Object { $_.State -eq 'running' }).Count
        WillStart  = @($rows | Where-Object { $_.State -in 'will-start', 'will-open' }).Count
        Missing    = @($rows | Where-Object { $_.State -eq 'missing' }).Count
    }
}

# ---------------------------------------------------------------------------
# Local control API (named pipe, used by the tray and Control-SessionRecovery)
# ---------------------------------------------------------------------------

function Send-SRControl {
    # Sends one command to the running tray app over the SessionRecoveryControl
    # named pipe. Commands: snapshot, pause, resume, status, restore-latest,
    # workspace-save <name>, workspace-restore <name>.
    param(
        [Parameter(Mandatory = $true)][ValidateSet('snapshot', 'pause', 'resume', 'status', 'restore-latest', 'undo-restore', 'workspace-save', 'workspace-restore', 'workspace-delete')][string]$Command,
        [string]$Name = '',
        [int]$TimeoutMilliseconds = 4000
    )
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'SessionRecoveryControl', [System.IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect($TimeoutMilliseconds)
        $payload = @{ command = $Command; name = $Name } | ConvertTo-Json -Compress
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
        $pipe.Write($bytes, 0, $bytes.Length)
        $pipe.WriteByte(10)
        $pipe.Flush()
        $pipe.ReadMode = [System.IO.Pipes.PipeTransmissionMode]::Byte
        $reader = New-Object System.IO.StreamReader($pipe)
        $task = $reader.ReadLineAsync()
        if (-not $task.Wait($TimeoutMilliseconds)) { throw 'The control pipe did not answer in time.' }
        return ($task.Result | ConvertFrom-Json)
    } finally {
        try { $pipe.Dispose() } catch { }
    }
}

# ---------------------------------------------------------------------------
# Snapshot creation
# ---------------------------------------------------------------------------

# ---------------------------------------------------------------------------
# Window thumbnails (opt-in), URL redaction, gzip and encrypted storage
# ---------------------------------------------------------------------------

$script:SRThumbHelper = $null
function Get-SRThumbHelper {
    if ($null -ne $script:SRThumbHelper) { return $script:SRThumbHelper }
    $source = @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace SessionRecovery {
    public static class WindowThumb {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);

        public static bool Capture(IntPtr hWnd, string path, int targetWidth) {
            if (hWnd == IntPtr.Zero || IsIconic(hWnd)) { return false; }
            RECT rect;
            if (!GetWindowRect(hWnd, out rect)) { return false; }
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width < 120 || height < 80) { return false; }
            if (width > 2000) { width = 2000; }
            if (height > 1200) { height = 1200; }
            try {
                using (Bitmap window = new Bitmap(width, height, PixelFormat.Format32bppRgb)) {
                    using (Graphics g = Graphics.FromImage(window)) {
                        IntPtr hdc = g.GetHdc();
                        try { PrintWindow(hWnd, hdc, 2); } finally { g.ReleaseHdc(hdc); }
                    }
                    int thumbWidth = targetWidth;
                    int thumbHeight = Math.Max(1, (int)Math.Round(height * (targetWidth / (double)width)));
                    using (Bitmap thumb = new Bitmap(thumbWidth, thumbHeight, PixelFormat.Format32bppRgb)) {
                        using (Graphics tg = Graphics.FromImage(thumb)) {
                            tg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            tg.DrawImage(window, 0, 0, thumbWidth, thumbHeight);
                        }
                        ImageCodecInfo jpeg = null;
                        foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders()) {
                            if (codec.MimeType == "image/jpeg") { jpeg = codec; }
                        }
                        EncoderParameters quality = new EncoderParameters(1);
                        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
                        string parent = Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) { Directory.CreateDirectory(parent); }
                        thumb.Save(path, jpeg, quality);
                        quality.Dispose();
                    }
                }
                return true;
            } catch {
                return false;
            }
        }
    }
}
'@
    Add-Type -TypeDefinition $source -ReferencedAssemblies System.Drawing -ErrorAction Stop
    $script:SRThumbHelper = $true
    return $script:SRThumbHelper
}

function New-SRThumbnailSet {
    # Saves one downscaled JPEG per captured application and browser window.
    # Only entries that survived the exclusion rules are asked for a picture,
    # so excluded apps are never rendered to disk.
    param(
        [Parameter(Mandatory = $true)]$Snapshot,
        [Parameter(Mandatory = $true)][object[]]$Windows,
        [Parameter(Mandatory = $true)][string]$Name,
        [int]$MaxThumbnails = 24
    )
    $result = @()
    try { Get-SRThumbHelper | Out-Null } catch { return $result }
    $thumbsRoot = Join-Path $script:SRSnapshotDir 'thumbs'
    $targetDir = Join-Path $thumbsRoot $Name
    $captured = 0
    $index = 0

    $candidates = New-Object System.Collections.Generic.List[object]
    foreach ($app in @($Snapshot.apps)) {
        $candidates.Add([pscustomobject]@{ Entry = $app; ProcessName = ([string]$app.name).ToLowerInvariant(); Owner = 'apps' })
    }
    foreach ($browser in @($Snapshot.browsers)) {
        $processNames = @('chrome', 'msedge', 'brave', 'vivaldi', 'opera', 'chromium', 'firefox', 'waterfox', 'librewolf')
        $matchName = ([string]$browser.exe)
        if (-not [string]::IsNullOrWhiteSpace($matchName)) {
            $matchName = [System.IO.Path]::GetFileNameWithoutExtension($matchName).ToLowerInvariant()
        }
        if ([string]::IsNullOrWhiteSpace($matchName)) { $matchName = 'chrome' }
        $candidates.Add([pscustomobject]@{ Entry = $browser; ProcessName = $matchName; Owner = 'browsers' })
    }

    foreach ($candidate in $candidates) {
        if ($captured -ge $MaxThumbnails) { break }
        $best = $null
        $bestArea = 0
        foreach ($window in $Windows) {
            if (([string]$window.ProcessName).ToLowerInvariant() -ne $candidate.ProcessName) { continue }
            if ([bool]$window.Minimized) { continue }
            $area = ([int]$window.Width) * ([int]$window.Height)
            if ($area -gt $bestArea) { $bestArea = $area; $best = $window }
        }
        if ($null -eq $best) { continue }
        $index++
        $fileName = '{0:d2}-{1}.jpg' -f $index, ($candidate.ProcessName -replace '[^a-z0-9_.-]', '_')
        $filePath = Join-Path $targetDir $fileName
        try {
            $ok = [SessionRecovery.WindowThumb]::Capture([IntPtr][int64]$best.Handle, $filePath, 240)
            if ($ok) {
                $relative = 'thumbs/' + $Name + '/' + $fileName
                if ($candidate.Owner -eq 'apps') {
                    $candidate.Entry | Add-Member -NotePropertyName thumb -NotePropertyValue $relative -Force
                } else {
                    $candidate.Entry | Add-Member -NotePropertyName thumb -NotePropertyValue $relative -Force
                }
                $result += $relative
                $captured++
            }
        } catch { }
    }
    return $result
}

function Remove-SRThumbnails {
    param([Parameter(Mandatory = $true)][string]$SnapshotName)
    try {
        $dir = Join-Path (Join-Path $script:SRSnapshotDir 'thumbs') $SnapshotName
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
    } catch { }
}

function Test-SRSensitiveQueryName {
    # Names that carry a credential in a query string. Used by the Safe
    # redaction mode, which keeps ordinary parameters (deep links, search ids,
    # YouTube's ?t= offset) but never writes these values to disk.
    param([string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) { return $false }
    # Deliberately narrow. Short, ambiguous names like 't', 'u', 'state' and
    # 'hl' are ordinary deep-link parameters, not credentials, and redacting
    # them would break the page a restore is meant to reopen.
    return ($Name -match '(?i)^(access_?token|refresh_?token|id_?token|token|auth(?:orization)?|oauth|session_?id|sid|sig|signature|api_?key|secret|password|passwd|pwd|code|otp|nonce|jwt|bearer|ticket|saml|assertion|assertion_?data)$' -or
        $Name -match '(?i)(token|secret|password|passwd|api_?key|signature|credential)')
}

function Protect-SRUrl {
    # Keeps credentials out of snapshots.
    #   Full (default) strips the whole query string and fragment, so nothing
    #                  site-specific survives and deep links are lost.
    #   Safe           keeps the query string but blanks the value of any
    #                  parameter that looks like a credential, so a restore
    #                  still reopens the right page.
    # The fragment is always dropped: it commonly carries OAuth tokens and is
    # never sent to the server.
    param(
        [string]$Url,
        [ValidateSet('Full', 'Safe')][string]$Mode = 'Full'
    )
    if ([string]::IsNullOrWhiteSpace($Url)) { return $Url }
    $value = [string]$Url
    $hashIndex = $value.IndexOf('#')
    if ($hashIndex -ge 0) { $value = $value.Substring(0, $hashIndex) }
    $queryIndex = $value.IndexOf('?')
    if ($queryIndex -lt 0) { return $value }
    $path = $value.Substring(0, $queryIndex)
    if ($Mode -ne 'Safe') { return $path }

    $query = $value.Substring($queryIndex + 1)
    if ([string]::IsNullOrEmpty($query)) { return $path }
    $parts = New-Object System.Collections.Generic.List[string]
    foreach ($pair in $query.Split('&')) {
        if ([string]::IsNullOrEmpty($pair)) { continue }
        $equals = $pair.IndexOf('=')
        $name = if ($equals -ge 0) { $pair.Substring(0, $equals) } else { $pair }
        if (Test-SRSensitiveQueryName -Name $name) {
            $parts.Add(('{0}=REDACTED' -f $name))
        } else {
            $parts.Add($pair)
        }
    }
    if ($parts.Count -eq 0) { return $path }
    return ($path + '?' + ($parts -join '&'))
}

function ConvertTo-SRTabMatchKey {
    # Identity used to decide whether a tab is already open. Query strings and
    # fragments are ignored, because a snapshot stores redacted URLs while the
    # browser's live session still holds "?utm_source=..." for the same tab,
    # and a trailing slash or host-case difference must not create a duplicate.
    param([string]$Url)
    if ([string]::IsNullOrWhiteSpace($Url)) { return '' }
    $value = Protect-SRUrl -Url ([string]$Url).Trim() -Mode 'Full'
    $value = $value -replace '/+$', ''
    return $value.ToLowerInvariant()
}

function Select-SRMissingTabs {
    # Captured tabs minus the ones the browser already has open. Reopening a tab
    # that is already on screen is what makes a crash restore end up with every
    # page twice, so the diff is applied whenever a live session was readable.
    param(
        [object[]]$Captured = @(),
        [object[]]$Live = @()
    )
    $liveKeys = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($tab in @($Live)) {
        if ($null -eq $tab) { continue }
        $key = ConvertTo-SRTabMatchKey -Url ([string]$tab.url)
        if ($key) { [void]$liveKeys.Add($key) }
    }

    $result = New-Object System.Collections.Generic.List[object]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($tab in @($Captured)) {
        if ($null -eq $tab) { continue }
        $key = ConvertTo-SRTabMatchKey -Url ([string]$tab.url)
        if (-not $key) { continue }
        if ($liveKeys.Contains($key)) { continue }
        if (-not $seen.Add($key)) { continue }
        $result.Add($tab)
    }
    return $result.ToArray()
}

function Invoke-SRUrlRedaction {
    param(
        [Parameter(Mandatory = $true)]$Snapshot,
        [ValidateSet('Full', 'Safe')][string]$Mode = 'Full'
    )
    foreach ($browser in @($Snapshot.browsers)) {
        foreach ($profile in @($browser.profiles)) {
            foreach ($tab in @($profile.tabs)) {
                $urlProperty = $tab.PSObject.Properties['url']
                if ($null -ne $urlProperty) {
                    $tab.url = Protect-SRUrl -Url ([string]$urlProperty.Value) -Mode $Mode
                }
            }
        }
    }
    # App command lines carry URLs too: Electron and IDE windows are often
    # opened with a document or deep link that holds a token, and the argument
    # list is written verbatim. Apply the same rule to any http(s) argument.
    foreach ($app in @($Snapshot.apps)) {
        $argsProperty = $app.PSObject.Properties['args']
        if ($null -eq $argsProperty -or $null -eq $argsProperty.Value) { continue }
        $redacted = New-Object System.Collections.Generic.List[string]
        foreach ($argument in @($argsProperty.Value)) {
            $value = [string]$argument
            if ($value -match '^(?i)https?://') {
                $redacted.Add((Protect-SRUrl -Url $value -Mode $Mode))
            } else {
                $redacted.Add($value)
            }
        }
        $app.args = @($redacted.ToArray())
    }
}

function Get-SRSnapshotStateHash {
    # A stable fingerprint of everything that matters in a snapshot, used to
    # skip writing files when nothing on screen changed.
    param([Parameter(Mandatory = $true)]$Snapshot)
    $parts = New-Object System.Collections.Generic.List[string]
    foreach ($app in @($Snapshot.apps)) {
        # Unsaved-work count is part of the fingerprint: a document going from
        # dirty to saved is a real change worth a new snapshot.
        $unsaved = 0
        try {
            $unsavedProperty = $app.PSObject.Properties['unsavedWindows']
            if ($null -ne $unsavedProperty) { $unsaved = [int]$unsavedProperty.Value }
        } catch { }
        $parts.Add('a:' + [string]$app.exe + ':' + @($app.windows).Count + ':' + $unsaved)
        # Open documents are part of the work context. Without them, opening a
        # file in an already-running editor leaves every other fingerprint
        # component unchanged and periodic capture skips the new document set.
        try {
            $documentsProperty = $app.PSObject.Properties['documents']
            if ($null -ne $documentsProperty -and $null -ne $documentsProperty.Value) {
                $documents = @($documentsProperty.Value | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Sort-Object)
                if ($documents.Count -gt 0) { $parts.Add('o:' + ($documents -join '|')) }
            }
        } catch { }
        # The restore block is what actually places the main window. Without
        # it, moving, resizing or maximizing the only changed window produced
        # the same fingerprint and periodic capture skipped the new position.
        try {
            $restoreProperty = $app.PSObject.Properties['restore']
            if ($null -ne $restoreProperty -and $null -ne $restoreProperty.Value) {
                $restore = $restoreProperty.Value
                $parts.Add('r:' + [string]$restore.x + ',' + [string]$restore.y + ',' +
                    [string]$restore.width + ',' + [string]$restore.height + ':' + [string]$restore.maximized)
            }
            $startMinimizedProperty = $app.PSObject.Properties['startMinimized']
            if ($null -ne $startMinimizedProperty) {
                $parts.Add('s:' + [string][bool]$startMinimizedProperty.Value)
            }
        } catch { }
        # Media position is part of the fingerprint, quantized to 30 seconds
        # so a playing video keeps producing snapshots without writing one
        # every few seconds. Without this a movie played windowed would never
        # change the fingerprint, every snapshot during it would be skipped
        # as unchanged, and a crash would restore the episode at wherever it
        # was when the last window somewhere on the desktop changed.
        try {
            $mediaProperty = $app.PSObject.Properties['media']
            if ($null -ne $mediaProperty -and $null -ne $mediaProperty.Value) {
                $media = $mediaProperty.Value
                $position = -1
                $positionProperty = $media.PSObject.Properties['positionSeconds']
                if ($null -ne $positionProperty -and $null -ne $positionProperty.Value) {
                    try { $position = [int][Math]::Floor([double]$positionProperty.Value / 30) } catch { $position = -1 }
                }
                $known = $false
                $knownProperty = $media.PSObject.Properties['positionKnown']
                if ($null -ne $knownProperty) { try { $known = [bool]$knownProperty.Value } catch { } }
                $parts.Add('p:' + [string]$media.file + ':' + $position + ':' + $known)
            }
        } catch { }
    }
    foreach ($folder in @($Snapshot.explorer)) { $parts.Add('f:' + [string]$folder) }
    foreach ($browser in @($Snapshot.browsers)) {
        foreach ($profile in @($browser.profiles)) {
            foreach ($tab in @($profile.tabs)) { $parts.Add('t:' + [string]$tab.url + ':' + [string]$tab.title) }
        }
    }
    foreach ($workspace in @($Snapshot.devWorkspaces)) {
        foreach ($folder in @($workspace.folders)) { $parts.Add('d:' + [string]$folder) }
        # Terminal tabs are part of the desktop too: opening a tab in another
        # profile or directory is a real change, even when no folder list and
        # no window changed shape.
        $tabs = @()
        try { $tabs = @($workspace.tabs) } catch { $tabs = @() }
        foreach ($tab in $tabs) {
            if ($null -eq $tab) { continue }
            $parts.Add('w:' + [string]$workspace.kind + ':' + [string]$tab.cwd + ':' + [string]$tab.profile + ':' + [string]$tab.title)
        }
    }
    # Display layout matters too: docking or unplugging a monitor is a real
    # change worth capturing, even when no window opened or closed.
    $monitors = $null
    try { $monitors = $Snapshot.PSObject.Properties['monitors'] } catch { }
    if ($null -ne $monitors) {
        foreach ($monitor in @($monitors.Value)) {
            if ($null -eq $monitor) { continue }
            $parts.Add('m:' + [string]$monitor.width + 'x' + [string]$monitor.height + '@' + [string]$monitor.x + ',' + [string]$monitor.y)
        }
    }
    $text = ($parts -join "`n")
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
    $md5 = [System.Security.Cryptography.MD5]::Create()
    try { return ([System.BitConverter]::ToString($md5.ComputeHash($bytes)) -replace '-', '') } finally { $md5.Dispose() }
}

function Get-SRSnapshotEncryptionEntropy {
    # Fixed secondary entropy so every Session Recovery install on the machine
    # agrees with itself. The real protection is the DPAPI user key.
    return [System.Text.Encoding]::ASCII.GetBytes('SessionRecovery.Snapshot.v1')
}

function Protect-SRSnapshotBytes {
    # DPAPI (per-user) encryption for snapshot payloads. Returns a "SRDP1"
    # header followed by the protected blob so readers can detect it.
    param([Parameter(Mandatory = $true)][byte[]]$Bytes)
    Add-Type -AssemblyName System.Security -ErrorAction Stop
    $entropy = Get-SRSnapshotEncryptionEntropy
    $protected = [System.Security.Cryptography.ProtectedData]::Protect($Bytes, $entropy, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    $stream = New-Object System.IO.MemoryStream
    $stream.Write([System.Text.Encoding]::ASCII.GetBytes('SRDP1'), 0, 5)
    $stream.Write($protected, 0, $protected.Length)
    return $stream.ToArray()
}

function Unprotect-SRSnapshotBytes {
    param([Parameter(Mandatory = $true)][byte[]]$Bytes)
    if ($Bytes.Length -le 5) { throw 'Encrypted snapshot payload is empty.' }
    Add-Type -AssemblyName System.Security -ErrorAction Stop
    $entropy = Get-SRSnapshotEncryptionEntropy
    $protected = New-Object byte[] ($Bytes.Length - 5)
    [Array]::Copy($Bytes, 5, $protected, 0, $protected.Length)
    return [System.Security.Cryptography.ProtectedData]::Unprotect($protected, $entropy, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
}

function Read-SRSnapshotFile {
    # Reads a snapshot as parsed JSON, transparently handling DPAPI-encrypted
    # ("SRDP1" header) and gzip (session-*.json.gz) files.
    param([Parameter(Mandatory = $true)][string]$Path)
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -ge 5 -and $bytes[0] -eq 0x53 -and $bytes[1] -eq 0x52 -and $bytes[2] -eq 0x44 -and $bytes[3] -eq 0x50 -and $bytes[4] -eq 0x31) {
        $bytes = Unprotect-SRSnapshotBytes -Bytes $bytes
    }
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0x1F -and $bytes[1] -eq 0x8B) {
        $inputStream = $null; $gzip = $null
        try {
            $inputStream = New-Object System.IO.MemoryStream(,$bytes)
            $gzip = New-Object System.IO.Compression.GZipStream($inputStream, [System.IO.Compression.CompressionMode]::Decompress)
            $output = New-Object System.IO.MemoryStream
            $gzip.CopyTo($output)
            $text = [System.Text.Encoding]::UTF8.GetString($output.ToArray())
        } finally {
            if ($null -ne $gzip) { $gzip.Dispose() }
            if ($null -ne $inputStream) { $inputStream.Dispose() }
        }
    } else {
        $text = [System.Text.Encoding]::UTF8.GetString($bytes)
    }
    # Hand-edited or externally restored snapshots may carry a UTF-8 BOM.
    # ConvertFrom-Json rejects it, so drop a single leading BOM.
    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }
    return ($text | ConvertFrom-Json)
}

function Get-SRSnapshotFiles {
    # Both plain and gzip snapshots, newest first.
    return @(Get-ChildItem -LiteralPath $script:SRSnapshotDir -Filter 'session-*.json*' -File -ErrorAction SilentlyContinue |
        Sort-Object -Property LastWriteTime -Descending)
}

$script:SRVerificationCache = @{}

function Reset-SRVerificationCache {
    $script:SRVerificationCache = @{}
}

function Test-SRSnapshotShape {
    # Structural validation only: this function never reads or writes files.
    # A missing or unparseable capturedAt is corrupt because the rest of the
    # product cannot order or display the snapshot; everything else is a
    # warning so a mostly usable snapshot is still recoverable.
    param([AllowNull()]$Snapshot)
    $issues = New-Object System.Collections.Generic.List[object]
    if ($null -eq $Snapshot) {
        $issues.Add([pscustomobject]@{ Code = 'MissingSnapshot'; Severity = 'corrupt'; Detail = 'The snapshot is empty.' })
        return [pscustomobject]@{
            Status = 'corrupt'
            Issues = $issues.ToArray()
            Counts = [pscustomobject]@{ Apps = 0; Folders = 0; Browsers = 0; Tabs = 0; Documents = 0 }
        }
    }

    $capturedAtProperty = $Snapshot.PSObject.Properties['capturedAt']
    if ($null -eq $capturedAtProperty -or [string]::IsNullOrWhiteSpace([string]$capturedAtProperty.Value)) {
        $issues.Add([pscustomobject]@{ Code = 'MissingCapturedAt'; Severity = 'corrupt'; Detail = 'The snapshot has no capturedAt timestamp.' })
    } else {
        $captured = [datetime]::MinValue
        if (-not [datetime]::TryParse([string]$capturedAtProperty.Value, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind, [ref]$captured)) {
            $issues.Add([pscustomobject]@{ Code = 'InvalidCapturedAt'; Severity = 'corrupt'; Detail = 'capturedAt is not a valid date and time.' })
        } elseif ($captured -gt (Get-Date).AddMinutes(5)) {
            $issues.Add([pscustomobject]@{ Code = 'FutureCapturedAt'; Severity = 'warning'; Detail = 'capturedAt is in the future.' })
        }
    }

    $schemaProperty = $Snapshot.PSObject.Properties['schemaVersion']
    if ($null -eq $schemaProperty) {
        $issues.Add([pscustomobject]@{ Code = 'MissingSchemaVersion'; Severity = 'warning'; Detail = 'The snapshot has no schemaVersion.' })
    }

    $stateHashProperty = $Snapshot.PSObject.Properties['stateHash']
    if ($null -eq $stateHashProperty -or [string]::IsNullOrWhiteSpace([string]$stateHashProperty.Value)) {
        $issues.Add([pscustomobject]@{ Code = 'MissingStateHash'; Severity = 'warning'; Detail = 'The snapshot has no stateHash.' })
    }

    $apps = @()
    $appsProperty = $Snapshot.PSObject.Properties['apps']
    if ($null -eq $appsProperty -or $null -eq $appsProperty.Value) {
        $issues.Add([pscustomobject]@{ Code = 'MissingApps'; Severity = 'warning'; Detail = 'The snapshot has no apps array.' })
    } else {
        $apps = @($appsProperty.Value)
    }

    $folders = @()
    $explorerProperty = $Snapshot.PSObject.Properties['explorer']
    if ($null -eq $explorerProperty -or $null -eq $explorerProperty.Value) {
        $issues.Add([pscustomobject]@{ Code = 'MissingExplorer'; Severity = 'warning'; Detail = 'The snapshot has no explorer array.' })
    } else {
        $folders = @($explorerProperty.Value)
    }

    $browsers = @()
    $browsersProperty = $Snapshot.PSObject.Properties['browsers']
    if ($null -eq $browsersProperty -or $null -eq $browsersProperty.Value) {
        $issues.Add([pscustomobject]@{ Code = 'MissingBrowsers'; Severity = 'warning'; Detail = 'The snapshot has no browsers array.' })
    } else {
        $browsers = @($browsersProperty.Value)
    }

    $tabCount = 0
    $documentCount = 0
    foreach ($app in $apps) {
        if ($null -eq $app) { continue }
        $exeProperty = $app.PSObject.Properties['exe']
        if ($null -eq $exeProperty -or [string]::IsNullOrWhiteSpace([string]$exeProperty.Value)) {
            $issues.Add([pscustomobject]@{ Code = 'AppWithoutExe'; Severity = 'warning'; Detail = 'An app entry has no executable path.' })
        }
        $documentsProperty = $app.PSObject.Properties['documents']
        if ($null -ne $documentsProperty -and $null -ne $documentsProperty.Value) {
            if ($documentsProperty.Value -is [string]) {
                $issues.Add([pscustomobject]@{ Code = 'InvalidDocuments'; Severity = 'warning'; Detail = 'An app documents value is not an array.' })
            } else {
                $documentCount += @($documentsProperty.Value).Count
            }
        }
    }
    foreach ($browser in $browsers) {
        if ($null -eq $browser) { continue }
        $profilesProperty = $browser.PSObject.Properties['profiles']
        if ($null -eq $profilesProperty -or $null -eq $profilesProperty.Value) {
            $issues.Add([pscustomobject]@{ Code = 'ProfileWithoutTabs'; Severity = 'warning'; Detail = 'A browser entry has no profiles.' })
            continue
        }
        foreach ($profile in @($profilesProperty.Value)) {
            if ($null -eq $profile) { continue }
            $tabsProperty = $profile.PSObject.Properties['tabs']
            if ($null -eq $tabsProperty -or $null -eq $tabsProperty.Value) {
                $issues.Add([pscustomobject]@{ Code = 'ProfileWithoutTabs'; Severity = 'warning'; Detail = 'A browser profile has no tabs array.' })
            } else {
                $tabCount += @($tabsProperty.Value).Count
            }
        }
    }

    $statsProperty = $Snapshot.PSObject.Properties['stats']
    if ($null -ne $statsProperty -and $null -ne $statsProperty.Value) {
        $stats = $statsProperty.Value
        $expected = [pscustomobject]@{ apps = $apps.Count; folders = $folders.Count; browsers = $browsers.Count; tabs = $tabCount }
        foreach ($name in @('apps', 'folders', 'browsers', 'tabs')) {
            $statProperty = $stats.PSObject.Properties[$name]
            if ($null -eq $statProperty) { continue }
            if ([int]$statProperty.Value -ne [int]$expected.$name) {
                $issues.Add([pscustomobject]@{ Code = 'StatsMismatch'; Severity = 'warning'; Detail = ("stats.{0} is {1}, actual {2}." -f $name, [int]$statProperty.Value, [int]$expected.$name) })
            }
        }
    }

    $status = 'verified'
    if (@($issues | Where-Object { $_.Severity -eq 'corrupt' }).Count -gt 0) {
        $status = 'corrupt'
    } elseif ($issues.Count -gt 0) {
        $status = 'warning'
    }
    return [pscustomobject]@{
        Status = $status
        Issues = $issues.ToArray()
        Counts = [pscustomobject]@{ Apps = $apps.Count; Folders = $folders.Count; Browsers = $browsers.Count; Tabs = $tabCount; Documents = $documentCount }
    }
}

function Get-SRSnapshotVerification {
    # Reads one snapshot file once, hashes its stored bytes, parses it through
    # the normal reader (plain, gzip or DPAPI) and merges the shape audit.
    # Results are cached by path, write time and length; the cache is memory
    # only and is invalidated when the file changes.
    param([Parameter(Mandatory = $true)][string]$Path)
    $file = $null
    try { $file = Get-Item -LiteralPath $Path -ErrorAction Stop } catch { }
    if ($null -eq $file) {
        return [pscustomobject]@{
            Path = $Path
            Name = Split-Path -Leaf $Path
            Bytes = [int64]0
            Sha256 = ''
            CapturedAt = $null
            Status = 'corrupt'
            Issues = @([pscustomobject]@{ Code = 'MissingFile'; Severity = 'corrupt'; Detail = 'The snapshot file does not exist.' })
            Counts = [pscustomobject]@{ Apps = 0; Folders = 0; Browsers = 0; Tabs = 0; Documents = 0 }
            VerifiedAt = (Get-Date).ToString('o')
        }
    }

    $key = ('{0}|{1}|{2}' -f $file.FullName, $file.LastWriteTimeUtc.Ticks, $file.Length)
    if ($script:SRVerificationCache.ContainsKey($key)) { return $script:SRVerificationCache[$key] }

    $bytes = @()
    $sha256 = ''
    $issues = New-Object System.Collections.Generic.List[object]
    $snapshot = $null
    try {
        $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
        $hashAlgorithm = [System.Security.Cryptography.SHA256]::Create()
        try {
            $hashBytes = $hashAlgorithm.ComputeHash($bytes)
            $sha256 = ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
        } finally {
            $hashAlgorithm.Dispose()
        }
    } catch {
        $issues.Add([pscustomobject]@{ Code = 'UnreadableFile'; Severity = 'corrupt'; Detail = $_.Exception.Message })
    }

    if ($issues.Count -eq 0) {
        try {
            $snapshot = Read-SRSnapshotFile -Path $file.FullName
        } catch {
            $isDpapi = ($bytes.Length -ge 5 -and $bytes[0] -eq 0x53 -and $bytes[1] -eq 0x52 -and $bytes[2] -eq 0x44 -and $bytes[3] -eq 0x50 -and $bytes[4] -eq 0x31)
            $detail = if ($isDpapi) { 'The DPAPI-encrypted snapshot cannot be read by this Windows account.' } else { $_.Exception.Message }
            $issues.Add([pscustomobject]@{ Code = 'InvalidJson'; Severity = 'corrupt'; Detail = $detail })
        }
    }

    $shape = $null
    if ($null -ne $snapshot) {
        $shape = Test-SRSnapshotShape -Snapshot $snapshot
        foreach ($issue in @($shape.Issues)) { $issues.Add($issue) }
    }

    $counts = [pscustomobject]@{ Apps = 0; Folders = 0; Browsers = 0; Tabs = 0; Documents = 0 }
    if ($null -ne $shape) { $counts = $shape.Counts }
    $capturedAt = $null
    if ($null -ne $snapshot) {
        $capturedProperty = $snapshot.PSObject.Properties['capturedAt']
        if ($null -ne $capturedProperty -and -not [string]::IsNullOrWhiteSpace([string]$capturedProperty.Value)) {
            $capturedAt = [string]$capturedProperty.Value
        }
    }

    $status = 'verified'
    if (@($issues | Where-Object { $_.Severity -eq 'corrupt' }).Count -gt 0) {
        $status = 'corrupt'
    } elseif ($issues.Count -gt 0) {
        $status = 'warning'
    }

    $result = [pscustomobject]@{
        Path = $file.FullName
        Name = $file.Name
        Bytes = [int64]$file.Length
        Sha256 = $sha256
        CapturedAt = $capturedAt
        Status = $status
        Issues = $issues.ToArray()
        Counts = $counts
        VerifiedAt = (Get-Date).ToString('o')
    }
    $script:SRVerificationCache[$key] = $result
    if ($script:SRVerificationCache.Count -gt 256) { $script:SRVerificationCache = @{ $key = $result } }
    return $result
}

function Get-SRSnapshotStoreVerification {
    param([int]$MaxFiles = 0)
    $files = @(Get-SRSnapshotFiles)
    if ($MaxFiles -gt 0) { $files = @($files | Select-Object -First $MaxFiles) }
    $items = New-Object System.Collections.Generic.List[object]
    $verified = 0
    $warnings = 0
    $corrupt = 0
    $bytes = [int64]0
    foreach ($file in $files) {
        $verification = Get-SRSnapshotVerification -Path $file.FullName
        $items.Add($verification)
        $bytes += [int64]$verification.Bytes
        switch ([string]$verification.Status) {
            'verified' { $verified++ }
            'warning' { $warnings++ }
            default { $corrupt++ }
        }
    }
    return [pscustomobject]@{
        Total = $items.Count
        Verified = $verified
        Warnings = $warnings
        Corrupt = $corrupt
        Bytes = $bytes
        Items = $items.ToArray()
        VerifiedAt = (Get-Date).ToString('o')
    }
}

function Get-SRSnapshotInventory {
    # Cheap file-level inventory for the confidence path. It parses the newest
    # file and keeps walking only if that file is broken, so a Dashboard
    # refresh never parses the whole store.
    param([object[]]$Files = $null)
    $list = @()
    if ($PSBoundParameters.ContainsKey('Files') -and $null -ne $Files) {
        $list = @($Files | Sort-Object -Property LastWriteTime -Descending)
    } else {
        $list = @(Get-SRSnapshotFiles)
    }
    if ($list.Count -eq 0) {
        return [pscustomobject]@{
            FileCount = 0
            NewestFile = $null
            NewestVerification = $null
            NewestReadable = $null
            NewestReadableAt = $null
            NewerUnreadable = $false
            SkippedFile = ''
        }
    }

    $newest = $list[0]
    $newestVerification = Get-SRSnapshotVerification -Path $newest.FullName
    $newerUnreadable = ([string]$newestVerification.Status -eq 'corrupt')
    $skippedFile = if ($newerUnreadable) { [string]$newest.FullName } else { '' }

    $readable = $null
    $start = if ($newerUnreadable) { 1 } else { 0 }
    for ($i = $start; $i -lt $list.Count; $i++) {
        $file = $list[$i]
        try {
            $snapshot = Read-SRSnapshotFile -Path $file.FullName
            $captured = [DateTimeOffset]::Parse([string]$snapshot.capturedAt, [System.Globalization.CultureInfo]::InvariantCulture)
            $readable = [pscustomobject]@{
                Path = $file.FullName
                CapturedAt = $captured.LocalDateTime
                Snapshot = $snapshot
            }
            break
        } catch { }
    }

    return [pscustomobject]@{
        FileCount = $list.Count
        NewestFile = $newest
        NewestVerification = $newestVerification
        NewestReadable = $readable
        NewestReadableAt = if ($null -ne $readable) { $readable.CapturedAt } else { $null }
        NewerUnreadable = $newerUnreadable
        SkippedFile = $skippedFile
    }
}

function Get-SRRecoveryReadiness {
    # Pure score. Every input is explicit so the grades are testable without a
    # desktop, a task scheduler or an event log.
    param(
        [int]$SnapshotFileCount = 0,
        [bool]$NewestSnapshotUnreadable = $false,
        [AllowNull()]$LatestSnapshotAt = $null,
        [int]$IntervalMinutes = 3,
        [int]$MaxRestoreAgeHours = 72,
        [bool]$Paused = $false,
        [string]$ScheduleMode = 'Unknown',
        [bool]$ConfigValid = $true,
        [string]$LatestVerificationStatus = 'unknown',
        [int]$StorageIssues = -1,
        [int]$FreeDiskMB = -1,
        [AllowNull()]$LastRestore = $null,
        [datetime]$Now = (Get-Date)
    )

    $findings = New-Object System.Collections.Generic.List[object]
    $addFinding = {
        param($code, $severity, $points, $arg)
        $findings.Add([pscustomobject]@{ Code = [string]$code; Severity = [string]$severity; Points = [int]$points; Arg = [string]$arg })
    }

    $latest = $null
    if ($LatestSnapshotAt -is [datetime]) {
        $latest = [datetime]$LatestSnapshotAt
    } elseif (-not [string]::IsNullOrWhiteSpace([string]$LatestSnapshotAt)) {
        try { $latest = [datetime]::Parse([string]$LatestSnapshotAt, [System.Globalization.CultureInfo]::InvariantCulture) } catch { $latest = $null }
    }

    if ($SnapshotFileCount -le 0) {
        & $addFinding 'NoSnapshots' 'critical' 100 '0'
        return [pscustomobject]@{
            Score = 0
            Grade = 'Critical'
            Findings = $findings.ToArray()
            EvaluatedAt = $Now.ToString('o')
        }
    }

    if ($null -eq $latest) {
        # Files exist but none could be read. This is not "no snapshots"; it is
        # the worst possible confidence state.
        & $addFinding 'CorruptLatest' 'critical' 100 'no readable snapshot'
        return [pscustomobject]@{
            Score = 0
            Grade = 'Critical'
            Findings = $findings.ToArray()
            EvaluatedAt = $Now.ToString('o')
        }
    }

    $score = 100
    $cap = 100

    $isCorrupt = ($NewestSnapshotUnreadable -or ([string]$LatestVerificationStatus -eq 'corrupt'))
    if ($isCorrupt) {
        & $addFinding 'CorruptLatest' 'critical' 60 'newest file'
        $score -= 60
        $cap = 40
    } elseif ([string]$LatestVerificationStatus -eq 'warning') {
        & $addFinding 'SnapshotWarning' 'warning' 15 'newest file'
        $score -= 15
    }

    $ageMinutes = [Math]::Max(0, ($Now - $latest).TotalMinutes)
    $interval = [Math]::Max(1, [int]$IntervalMinutes)

    if ($Paused) {
        & $addFinding 'Paused' 'critical' 35 ''
        $score -= 35
    } elseif ([string]$ScheduleMode -eq 'Not running') {
        & $addFinding 'BackgroundStopped' 'warning' 25 ''
        $score -= 25
    } elseif (@('Scheduled tasks + tray', 'Scheduled tasks', 'Background tray', 'Startup watcher') -contains [string]$ScheduleMode) {
        if ($ageMinutes -gt ($interval * 2.5)) {
            & $addFinding 'StaleSnapshot' 'warning' 20 ([string][int][Math]::Round($ageMinutes))
            $score -= 20
        }
        if ($ageMinutes -gt (24 * 60)) {
            & $addFinding 'VeryStaleSnapshot' 'critical' 20 ([string][int][Math]::Round($ageMinutes / 60))
            $score -= 20
        }
        if ($MaxRestoreAgeHours -gt 0 -and $ageMinutes -gt ($MaxRestoreAgeHours * 60)) {
            & $addFinding 'BeyondRestoreAge' 'critical' 20 ([string][int]$MaxRestoreAgeHours)
            $score -= 20
        }
    }

    if (-not $ConfigValid) {
        & $addFinding 'ConfigInvalid' 'warning' 20 ''
        $score -= 20
    }
    if ($StorageIssues -gt 0) {
        & $addFinding 'StorageIssues' 'warning' 10 ([string][int]$StorageIssues)
        $score -= 10
    }
    if ($FreeDiskMB -ge 0 -and $FreeDiskMB -lt 200) {
        & $addFinding 'LowDisk' 'warning' 15 ([string][int]$FreeDiskMB)
        $score -= 15
        if ($FreeDiskMB -lt 50) {
            & $addFinding 'LowDiskCritical' 'critical' 15 ([string][int]$FreeDiskMB)
            $score -= 15
        }
    }

    if ($null -eq $LastRestore) {
        & $addFinding 'NoRestoreTest' 'info' 0 ''
    } else {
        $status = ''
        $verificationStatus = ''
        $expected = 0
        $verifiedCount = 0
        try { $status = [string]$LastRestore.Status } catch { }
        try { $verificationStatus = [string]$LastRestore.VerificationStatus } catch { }
        try { $expected = [int]$LastRestore.Expected } catch { }
        try { $verifiedCount = [int]$LastRestore.VerifiedCount } catch { }
        if ($status -eq 'failed') {
            & $addFinding 'LastRestoreFailed' 'warning' 15 ''
            $score -= 15
        } elseif ($verificationStatus -eq 'partial' -or ($expected -gt 0 -and $verifiedCount -lt $expected)) {
            $missing = [Math]::Max(0, $expected - $verifiedCount)
            & $addFinding 'RestoreIncomplete' 'warning' 10 ([string]$missing)
            $score -= 10
        }
    }

    $score = [Math]::Max(0, [Math]::Min($cap, $score))
    $grade = if ($score -ge 90) { 'Excellent' } elseif ($score -ge 75) { 'Good' } elseif ($score -ge 55) { 'Fair' } elseif ($score -ge 30) { 'Poor' } else { 'Critical' }

    return [pscustomobject]@{
        Score = [int]$score
        Grade = $grade
        Findings = $findings.ToArray()
        EvaluatedAt = $Now.ToString('o')
    }
}

function Get-SRRecoveryReadinessContext {
    # Gathers only the probes the caller did not supply. Diagnostics can pass
    # its already-computed storage health; the Dashboard leaves it unknown.
    param(
        [int]$SnapshotFileCount = -1,
        [AllowNull()]$LatestSnapshotAt = $null,
        [bool]$NewestSnapshotUnreadable = $false,
        [AllowNull()]$Config = $null,
        [AllowNull()]$Paused = $null,
        [string]$ScheduleMode = 'Unknown',
        [bool]$ConfigValid = $true,
        [AllowNull()]$StorageHealth = $null,
        [AllowNull()]$LastRestore = $null,
        [AllowNull()]$Shutdown = $null,
        [int]$FreeDiskMB = -1,
        [AllowNull()]$LatestVerification = $null,
        [datetime]$Now = (Get-Date)
    )

    $inventory = $null
    if ($SnapshotFileCount -lt 0 -or $null -eq $LatestSnapshotAt) {
        $inventory = Get-SRSnapshotInventory
        if ($SnapshotFileCount -lt 0) { $SnapshotFileCount = [int]$inventory.FileCount }
        if ($null -eq $LatestSnapshotAt -and $null -ne $inventory.NewestReadableAt) {
            $LatestSnapshotAt = $inventory.NewestReadableAt
        }
        if ($null -eq $LatestVerification -and $null -ne $inventory.NewestVerification) {
            $LatestVerification = $inventory.NewestVerification
        }
        if ($inventory.NewerUnreadable) { $NewestSnapshotUnreadable = $true }
    }

    if ($null -eq $Config) { $Config = Get-SRConfig }
    if ($null -eq $Paused) { $Paused = Get-SRSnapshotPause }
    if ($null -eq $LastRestore) {
        try {
            $history = @(Get-SRRestoreHistory -Limit 1)
            if ($history.Count -gt 0) { $LastRestore = $history[0] }
        } catch { }
    }
    if ($null -eq $Shutdown) {
        try { $Shutdown = Get-SRLastShutdownReason } catch { }
    }
    if ($FreeDiskMB -lt 0) {
        try {
            $free = Get-SRFreeDiskSpaceMB -Path (Get-SRSnapshotDirectory)
            if ($null -ne $free) { $FreeDiskMB = [int]$free }
        } catch { $FreeDiskMB = -1 }
    }

    $interval = 3
    $maxAge = 72
    try { $interval = [int]$Config.snapshotIntervalMinutes } catch { }
    try { $maxAge = [int]$Config.maxRestoreAgeHours } catch { }

    $pausedValue = $false
    if ($null -ne $Paused) { try { $pausedValue = [bool]$Paused.Paused } catch { } }

    $storageIssues = -1
    if ($null -ne $StorageHealth) {
        $storageIssues = 0
        foreach ($name in @('UnreadableCount', 'OrphanedCount', 'TempCount', 'WorkspaceThumbnailCount')) {
            try { $storageIssues += [int]$StorageHealth.$name } catch { }
        }
    }

    $verificationStatus = 'unknown'
    if ($null -ne $LatestVerification) {
        try { $verificationStatus = [string]$LatestVerification.Status } catch { }
    } elseif ($NewestSnapshotUnreadable) {
        $verificationStatus = 'corrupt'
    }

    $readiness = Get-SRRecoveryReadiness -SnapshotFileCount $SnapshotFileCount -NewestSnapshotUnreadable $NewestSnapshotUnreadable `
        -LatestSnapshotAt $LatestSnapshotAt -IntervalMinutes $interval -MaxRestoreAgeHours $maxAge `
        -Paused $pausedValue -ScheduleMode $ScheduleMode -ConfigValid $ConfigValid `
        -LatestVerificationStatus $verificationStatus -StorageIssues $storageIssues -FreeDiskMB $FreeDiskMB `
        -LastRestore $LastRestore -Now $Now

    $crashInsight = $null
    if ($null -ne $Shutdown -and (Get-Command Get-SRCrashInsight -ErrorAction SilentlyContinue)) {
        try {
            $files = @(Get-SRSnapshotFiles)
            $crashInsight = Get-SRCrashInsight -Crash $Shutdown -Files $files -Now $Now
        } catch { }
    }

    return [pscustomobject]@{
        Readiness = $readiness
        Inventory = $inventory
        CrashInsight = $crashInsight
        LatestVerification = $LatestVerification
        Inputs = [pscustomobject]@{
            SnapshotFileCount = [int]$SnapshotFileCount
            LatestSnapshotAt = $LatestSnapshotAt
            NewestSnapshotUnreadable = [bool]$NewestSnapshotUnreadable
            IntervalMinutes = [int]$interval
            MaxRestoreAgeHours = [int]$maxAge
            Paused = [bool]$pausedValue
            ScheduleMode = [string]$ScheduleMode
            ConfigValid = [bool]$ConfigValid
            StorageIssues = [int]$storageIssues
            FreeDiskMB = [int]$FreeDiskMB
            VerificationStatus = [string]$verificationStatus
        }
    }
}

function Test-SRDocumentPaths {
    # Validates document paths without reading them and without touching the
    # network. A UNC/removable path is blocked; a local path that no longer
    # exists is missing; a local existing file is valid.
    param(
        [string[]]$Documents = @(),
        [scriptblock]$PathTest = $null
    )
    $valid = New-Object System.Collections.Generic.List[string]
    $missing = New-Object System.Collections.Generic.List[string]
    $blocked = New-Object System.Collections.Generic.List[string]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($document in @($Documents)) {
        $value = [string]$document
        if ([string]::IsNullOrWhiteSpace($value)) { continue }
        $value = $value.Trim()
        if ($value.Length -gt 2048 -or $value -match '[\x00-\x1F\x7F"]') {
            $blocked.Add($value)
            continue
        }
        if (-not $seen.Add($value)) { continue }
        $local = Test-SRLocalFixedPath -Path $value
        if (-not $local.Ok) {
            $blocked.Add($value)
            continue
        }
        $exists = if ($null -ne $PathTest) { [bool](& $PathTest $value) } else { Test-Path -LiteralPath $value -PathType Leaf }
        if ($exists) { $valid.Add($value) } else { $missing.Add($value) }
    }
    return [pscustomobject]@{
        Valid = $valid.ToArray()
        Missing = $missing.ToArray()
        Blocked = $blocked.ToArray()
    }
}

function Get-SRRecoveryDrill {
    # A dry run of one snapshot. It never launches, opens or moves anything.
    # The verdict is honest: missing individual apps are visible as Blocked,
    # and a snapshot with no remaining restorable target is not Ready.
    param(
        [AllowNull()]$Entry = $null,
        [AllowNull()]$Config = $null,
        [scriptblock]$RunningCheck = $null,
        [datetime]$Now = (Get-Date)
    )

    $items = New-Object System.Collections.Generic.List[object]
    $blockers = New-Object System.Collections.Generic.List[object]
    $warnings = 0
    $restorable = 0
    $blocked = 0
    $foldersOnly = $false
    $source = 'explicit'
    $newerUnreadable = $false
    $skippedFile = ''
    $snapshotAt = $null

    if ($null -eq $Entry) {
        $inventory = Get-SRSnapshotInventory
        $source = 'newest-readable'
        if ($null -ne $inventory) {
            $newerUnreadable = [bool]$inventory.NewerUnreadable
            $skippedFile = [string]$inventory.SkippedFile
        }
        if ($null -eq $inventory -or $null -eq $inventory.NewestReadable) {
            $blockers.Add([pscustomobject]@{ Kind = 'snapshot'; Name = ''; Code = 'NoReadableSnapshot'; Reason = 'No readable snapshot is available to check.' })
            return [pscustomobject]@{
                Ready = $false; Total = 0; Restorable = 0; Blocked = 0; Warnings = 0
                Items = @(); Blockers = $blockers.ToArray(); DataLossMinutes = 0
                SnapshotAt = $null; Source = $source; NewerUnreadable = $newerUnreadable
                SkippedFile = $skippedFile; FoldersOnly = $false; ImportedNeedsConfirmation = $false; GeneratedAt = $Now.ToString('o')
            }
        }
        $Entry = $inventory.NewestReadable
    }

    if ($null -eq $Config) { $Config = Get-SRConfig }
    $snapshot = $null
    try { $snapshot = $Entry.Snapshot } catch { }
    if ($null -eq $snapshot) {
        $blockers.Add([pscustomobject]@{ Kind = 'snapshot'; Name = ''; Code = 'NoReadableSnapshot'; Reason = 'The snapshot could not be read.' })
        return [pscustomobject]@{
            Ready = $false; Total = 0; Restorable = 0; Blocked = 0; Warnings = 0
            Items = @(); Blockers = $blockers.ToArray(); DataLossMinutes = 0
            SnapshotAt = $null; Source = $source; NewerUnreadable = $newerUnreadable
            SkippedFile = $skippedFile; FoldersOnly = $false; ImportedNeedsConfirmation = $false; GeneratedAt = $Now.ToString('o')
        }
    }

    $capturedAt = $null
    try { $capturedAt = [datetime]$Entry.CapturedAt } catch { }
    if ($null -eq $capturedAt) {
        try {
            $capturedProperty = $snapshot.PSObject.Properties['capturedAt']
            if ($null -ne $capturedProperty) { $capturedAt = [datetime]$capturedProperty.Value }
        } catch { }
    }
    if ($null -ne $capturedAt) { $snapshotAt = $capturedAt.ToString('o') }

    $shape = Test-SRSnapshotShape -Snapshot $snapshot
    if ([string]$shape.Status -eq 'corrupt') {
        $detail = (@($shape.Issues) | Where-Object { $_.Severity -eq 'corrupt' } | ForEach-Object { $_.Code } | Select-Object -First 1)
        $blockers.Add([pscustomobject]@{ Kind = 'snapshot'; Name = ''; Code = 'SnapshotStructureProblem'; Reason = 'The snapshot structure is not readable.'; Detail = [string]$detail })
        return [pscustomobject]@{
            Ready = $false; Total = 0; Restorable = 0; Blocked = 0; Warnings = 0
            Items = @(); Blockers = $blockers.ToArray(); DataLossMinutes = 0
            SnapshotAt = $snapshotAt; Source = $source; NewerUnreadable = $newerUnreadable
            SkippedFile = $skippedFile; FoldersOnly = $false; ImportedNeedsConfirmation = $false
            GeneratedAt = $Now.ToString('o')
        }
    }
    if ([string]$shape.Status -eq 'warning') { $warnings++ }

    # A warning snapshot may be missing optional arrays that New-SRRestorePlan
    # accesses directly. Normalize them to empty arrays instead of crashing.
    $planSnapshot = $snapshot
    $missingArrays = @()
    foreach ($name in @('apps', 'explorer', 'browsers')) {
        if ($null -eq $snapshot.PSObject.Properties[$name] -or $null -eq $snapshot.PSObject.Properties[$name].Value) {
            $missingArrays += $name
        }
    }
    if ($missingArrays.Count -gt 0) {
        $copy = [pscustomobject]@{}
        foreach ($property in $snapshot.PSObject.Properties) {
            $copy | Add-Member -NotePropertyName $property.Name -NotePropertyValue $property.Value -Force
        }
        foreach ($name in @('apps', 'explorer', 'browsers')) {
            if ($null -eq $copy.PSObject.Properties[$name] -or $null -eq $copy.PSObject.Properties[$name].Value) {
                $copy | Add-Member -NotePropertyName $name -NotePropertyValue @() -Force
            }
        }
        $planSnapshot = $copy
    }

    $maxAgeHours = 72
    $restoreBrowsers = $true
    $tabMode = 'Smart'
    try { $maxAgeHours = [int]$Config.maxRestoreAgeHours } catch { }
    try { $restoreBrowsers = [bool]$Config.restoreBrowsers } catch { }
    try { $tabMode = [string]$Config.defaultTabMode } catch { }

    if ($maxAgeHours -gt 0 -and $null -ne $capturedAt -and ((($Now - $capturedAt).TotalHours) -gt $maxAgeHours)) {
        $blockers.Add([pscustomobject]@{ Kind = 'snapshot'; Name = ''; Code = 'SnapshotTooOld'; Reason = ('The snapshot is older than the {0}-hour restore limit.' -f $maxAgeHours) })
    }

    $importedNeedsConfirmation = $false
    try { $importedNeedsConfirmation = [bool](Test-SRImportedSnapshot -Snapshot $snapshot) } catch { }
    if ($importedNeedsConfirmation) { $warnings++ }

    $plan = $null
    try {
        $plan = New-SRRestorePlan -Snapshot $planSnapshot -All -TabMode $tabMode
    } catch {
        $blockers.Add([pscustomobject]@{ Kind = 'snapshot'; Name = ''; Code = 'SnapshotStructureProblem'; Reason = 'The snapshot structure is not readable.'; Detail = $_.Exception.Message })
        return [pscustomobject]@{
            Ready = $false; Total = 0; Restorable = 0; Blocked = 0; Warnings = [int]$warnings
            Items = @(); Blockers = $blockers.ToArray(); DataLossMinutes = 0
            SnapshotAt = $snapshotAt; Source = $source; NewerUnreadable = $newerUnreadable
            SkippedFile = $skippedFile; FoldersOnly = $false; ImportedNeedsConfirmation = [bool]$importedNeedsConfirmation
            GeneratedAt = $Now.ToString('o')
        }
    }
    if (-not $restoreBrowsers -or $tabMode -eq 'None') { $plan.browsers = @() }

    $apps = @($plan.apps)
    $appBlockedCount = 0
    foreach ($app in $apps) {
        if ($null -eq $app) { continue }
        if ($null -eq $app.PSObject.Properties['exe']) {
            $warnings++
            $blocked++
            $appBlockedCount++
            $items.Add([pscustomobject]@{ Kind = 'app'; Name = ''; State = 'blocked'; Reason = 'SnapshotStructureProblem'; ReasonDetail = ''; Exe = ''; Documents = 0; MissingDocuments = 0 })
            continue
        }
        $exe = [string]$app.exe
        $name = [string]$app.name
        if ([string]::IsNullOrWhiteSpace($name)) { $name = Split-Path -Leaf $exe }
        $state = 'ready'
        $reason = ''
        $reasonDetail = ''
        $documentCount = 0
        $missingDocuments = 0
        $appArgs = @()
        $argsProperty = $app.PSObject.Properties['args']
        if ($null -ne $argsProperty -and $null -ne $argsProperty.Value) { $appArgs = @($argsProperty.Value) }

        if ([string]::IsNullOrWhiteSpace($exe)) {
            $state = 'missing'
            $reason = 'MissingExecutable'
        } else {
            $local = Test-SRLocalFixedPath -Path $exe
            if (-not $local.Ok) {
                $state = 'blocked'
                $reason = 'UnsafePath'
                $reasonDetail = [string]$local.Reason
            } elseif (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
                $state = 'missing'
                $reason = 'MissingExecutable'
            } else {
                $exeCheck = Test-SRRestoreExecutable -Path $exe
                if (-not $exeCheck.Ok) {
                    $state = 'blocked'
                    $reason = 'UnsafeExecutable'
                    $reasonDetail = [string]$exeCheck.Reason
                }
            }
        }

        $documentLaunch = Get-SRDocumentLaunchArguments -App $app -BaseArguments $appArgs
        $documentCount = [int]$documentLaunch.DocumentCount
        $missingDocuments = [int]$documentLaunch.MissingCount
        if ($missingDocuments -gt 0) {
            $warnings++
            if ([string]::IsNullOrWhiteSpace($reason)) { $reason = 'SomeDocumentsMissing' }
        }
        if (-not [bool]$documentLaunch.HasDocuments -and $state -eq 'ready') {
            $argumentCheck = Test-SRRestoreArgumentList -Arguments $appArgs
            if (-not $argumentCheck.Ok) {
                if ([bool]$documentLaunch.Supported -and $missingDocuments -gt 0) {
                    # The editor can still return bare; do not block it just
                    # because every captured document disappeared.
                    if ([string]::IsNullOrWhiteSpace($reason)) { $reason = 'SomeDocumentsMissing' }
                } else {
                    $state = 'blocked'
                    $reason = 'UnsafeArguments'
                    $reasonDetail = [string]$argumentCheck.Reason
                }
            }
        }

        if ($state -eq 'ready') {
            try {
                $isRunning = if ($null -ne $RunningCheck) { [bool](& $RunningCheck $exe) } else { [bool](Test-SRExeRunning -ExePath $exe) }
                if ($isRunning) { $state = 'already-running' }
            } catch { }
        }

        $items.Add([pscustomobject]@{
            Kind = 'app'
            Name = $name
            State = $state
            Reason = $reason
            ReasonDetail = $reasonDetail
            Exe = $exe
            Documents = $documentCount
            MissingDocuments = $missingDocuments
        })
        if ($state -eq 'ready' -or $state -eq 'already-running') { $restorable++ }
        if ($state -eq 'missing' -or $state -eq 'blocked') { $blocked++; $appBlockedCount++ }
    }

    if ($apps.Count -gt 0 -and $appBlockedCount -eq $apps.Count) {
        $blockers.Add([pscustomobject]@{ Kind = 'apps'; Name = ''; Code = 'AllApplicationsMissing'; Reason = 'Every captured application is missing or blocked.' })
    }

    foreach ($folder in @($plan.explorer)) {
        if ([string]::IsNullOrWhiteSpace([string]$folder)) { continue }
        $folderPath = [string]$folder
        $local = Test-SRLocalFixedPath -Path $folderPath
        if (-not $local.Ok) {
            $state = 'warning'
            $reason = 'UnsafePath'
            $warnings++
        } elseif (Test-Path -LiteralPath $folderPath -PathType Container) {
            $state = 'ready'
            $reason = ''
            $restorable++
        } else {
            $state = 'warning'
            $reason = 'MissingFolder'
            $warnings++
        }
        $items.Add([pscustomobject]@{ Kind = 'folder'; Name = $folderPath; State = $state; Reason = $reason; ReasonDetail = ''; Exe = ''; Documents = 0; MissingDocuments = 0 })
    }

    foreach ($browser in @($plan.browsers)) {
        if ($null -eq $browser) { continue }
        $exe = [string]$browser.exe
        $tabs = 0
        foreach ($profile in @($browser.profiles)) { $tabs += @($profile.tabs).Count }
        $local = if ([string]::IsNullOrWhiteSpace($exe)) { [pscustomobject]@{ Ok = $false; Reason = 'The program path is empty.' } } else { Test-SRLocalFixedPath -Path $exe }
        if (-not $local.Ok) {
            $state = 'warning'
            $warnings++
            $reason = 'UnsafePath'
        } elseif (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
            $state = 'warning'
            $warnings++
            $reason = 'MissingBrowserExecutable'
        } else {
            $state = 'ready'
            $restorable++
            $reason = if ($tabs -eq 0) { 'NoTabsCaptured' } else { '' }
            if ($tabs -eq 0) { $warnings++ }
        }
        $items.Add([pscustomobject]@{ Kind = 'browser'; Name = [string]$browser.name; State = $state; Reason = $reason; ReasonDetail = ''; Exe = $exe; Documents = 0; MissingDocuments = 0; Tabs = $tabs })
    }

    foreach ($workspace in @($plan.dev)) {
        if ($null -eq $workspace) { continue }
        $workspaceFolders = @()
        try { $workspaceFolders = @($workspace.folders) } catch { $workspaceFolders = @() }
        $missing = 0
        $unsafe = 0
        foreach ($folder in $workspaceFolders) {
            if ([string]::IsNullOrWhiteSpace([string]$folder)) { continue }
            $local = Test-SRLocalFixedPath -Path ([string]$folder)
            if (-not $local.Ok) { $unsafe++; continue }
            if (-not (Test-Path -LiteralPath ([string]$folder) -PathType Container)) { $missing++ }
        }
        $reason = ''
        $state = 'ready'
        if ($unsafe -gt 0) { $state = 'warning'; $reason = 'UnsafePath'; $warnings++ }
        elseif ($missing -gt 0) { $state = 'warning'; $reason = 'MissingWorkspaceFolder'; $warnings++ }
        # A terminal workspace needs Windows Terminal to actually reopen.
        $workspaceKind = ''
        try { $workspaceKind = [string]$workspace.kind } catch { }
        if ($workspaceKind -eq 'terminal') {
            $wtExe = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\wt.exe'
            if (-not (Test-Path -LiteralPath $wtExe -PathType Leaf)) {
                if ($state -eq 'ready') { $state = 'warning'; $reason = 'TerminalMissing'; $warnings++ }
            }
        }
        if ($state -eq 'ready') { $restorable++ }
        $toolName = ''
        try { $toolName = [string]$workspace.tool } catch { }
        $items.Add([pscustomobject]@{ Kind = 'dev'; Name = $toolName; State = $state; Reason = $reason; ReasonDetail = ''; Exe = ''; Documents = 0; MissingDocuments = 0 })
    }

    foreach ($session in @($plan.remote)) {
        if ($null -eq $session) { continue }
        $kind = ''
        try { $kind = [string]$session.kind } catch { }
        $client = $null
        if ($kind -eq 'putty') { $client = Get-Command 'putty.exe' -ErrorAction SilentlyContinue }
        elseif ($kind -eq 'rdp') { $client = Get-Command 'mstsc.exe' -ErrorAction SilentlyContinue }
        if ($null -eq $client) {
            $warnings++
            $items.Add([pscustomobject]@{ Kind = 'remote'; Name = $kind; State = 'warning'; Reason = 'RemoteClientMissing'; ReasonDetail = ''; Exe = ''; Documents = 0; MissingDocuments = 0 })
        } else {
            $restorable++
            $items.Add([pscustomobject]@{ Kind = 'remote'; Name = $kind; State = 'ready'; Reason = ''; ReasonDetail = ''; Exe = ''; Documents = 0; MissingDocuments = 0 })
        }
    }

    $foldersOnly = ($apps.Count -eq 0 -and @($plan.explorer).Count -gt 0 -and @($plan.browsers).Count -eq 0 -and @($plan.dev).Count -eq 0 -and @($plan.remote).Count -eq 0)
    if ($restorable -eq 0) {
        $blockers.Add([pscustomobject]@{ Kind = 'snapshot'; Name = ''; Code = 'NoRestorableTargets'; Reason = 'The snapshot contains no restorable apps, folders or tabs.' })
    }

    $ready = ($blockers.Count -eq 0 -and $restorable -gt 0)
    $dataLoss = 0
    if ($null -ne $capturedAt) { $dataLoss = [Math]::Max(0, [Math]::Round(($Now - $capturedAt).TotalMinutes, 1)) }

    return [pscustomobject]@{
        Ready = [bool]$ready
        Total = $items.Count
        Restorable = [int]$restorable
        Blocked = [int]$blocked
        Warnings = [int]$warnings
        Items = $items.ToArray()
        Blockers = $blockers.ToArray()
        DataLossMinutes = [double]$dataLoss
        SnapshotAt = $snapshotAt
        Source = $source
        NewerUnreadable = [bool]$newerUnreadable
        SkippedFile = $skippedFile
        FoldersOnly = [bool]$foldersOnly
        ImportedNeedsConfirmation = [bool]$importedNeedsConfirmation
        GeneratedAt = $Now.ToString('o')
    }
}

function ConvertFrom-SRFileUri {
    # 'file:///c%3A/Users/x' -> 'C:\Users\x' without relying on Uri parsing.
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return $null }
    if (-not $Value.StartsWith('file://')) { return $Value }
    try {
        $rest = $Value.Substring('file://'.Length)
        $rest = [Uri]::UnescapeDataString($rest)
        if (-not $rest.StartsWith('/')) {
            # file://server/share is the UNC host form.
            return '\\' + $rest.Replace('/', '\')
        }
        if ($rest.StartsWith('/')) {
            # file:/<host>/share for UNC paths, file:///c:/ for local drives.
            $trimmed = $rest.TrimStart('/')
            $slash = $trimmed.IndexOf('/')
            if ($slash -gt 0 -and $trimmed.Substring(0, $slash) -notmatch '^[a-zA-Z]:$') {
                return '\\' + $trimmed.Replace('/', '\')
            }
            $rest = $trimmed
        }
        $path = $rest.Replace('/', '\')
        if ($path -match '^([a-zA-Z]):\\') {
            $path = $path.Substring(0, 1).ToUpperInvariant() + $path.Substring(1)
        }
        return $path
    } catch {
        return $Value
    }
}

# Test seam: lets the suite point the Windows Terminal reader at a fixture so
# no test ever writes into the real Terminal package folder.
$script:SRTerminalStateOverride = $null

function Set-SRTestTerminalStatePath {
    param([string]$Path = '')
    $script:SRTerminalStateOverride = $Path
}

# Test seam: point the whole snapshot store somewhere else so a test can
# exercise Save-SRSnapshot (file writes and retention) without touching real
# user snapshots or colliding with other tests.
function Set-SRTestSnapshotDirectory {
    param([string]$Path = '')
    if ([string]::IsNullOrWhiteSpace($Path)) { return }
    $script:SRSnapshotDir = $Path
    if (-not (Test-Path -LiteralPath $Path)) {
        New-Item -ItemType Directory -Path $Path -Force | Out-Null
    }
}

function Get-SRDevWorkspaces {
    # Reads the editors' own state files (no processes needed) so a restore
    # can reopen the exact folders and projects that were open.
    $result = New-Object System.Collections.Generic.List[object]

    foreach ($pair in @(@('VS Code', (Join-Path $env:APPDATA 'Code')), @('Cursor', (Join-Path $env:APPDATA 'Cursor')))) {
        $tool = [string]$pair[0]
        $root = [string]$pair[1]
        try {
            $storagePath = Join-Path $root 'User\globalStorage\storage.json'
            if (-not (Test-Path -LiteralPath $storagePath)) { $storagePath = Join-Path $root 'storage.json' }
            if (-not (Test-Path -LiteralPath $storagePath)) { $storagePath = Join-Path $root 'backup\storage.json' }
            if (-not (Test-Path -LiteralPath $storagePath)) { continue }
            $storage = Get-Content -LiteralPath $storagePath -Raw -ErrorAction Stop | ConvertFrom-Json
            $folders = New-Object System.Collections.Generic.List[string]
            $state = $storage.windowsState
            if ($null -ne $state) {
                # Property-bag access keeps this working regardless of which
                # windowsState fields a given editor build persists.
                $candidates = @()
                $lastWindowProperty = $state.PSObject.Properties['lastActiveWindow']
                if ($null -ne $lastWindowProperty) { $candidates += @($lastWindowProperty.Value) }
                $openedProperty = $state.PSObject.Properties['openedWindows']
                if ($null -ne $openedProperty) { $candidates += @($openedProperty.Value) }
                $workspaceProperty = $state.PSObject.Properties['workspaceFolders']
                if ($null -ne $workspaceProperty) { $candidates += @($workspaceProperty.Value) }
                foreach ($entry in $candidates) {
                    if ($null -eq $entry) { continue }
                    foreach ($propertyName in @('folder', 'workspace')) {
                        $property = $entry.PSObject.Properties[$propertyName]
                        if ($null -eq $property) { continue }
                        $value = ConvertFrom-SRFileUri ([string]$property.Value)
                        if (-not [string]::IsNullOrWhiteSpace($value) -and -not $folders.Contains($value)) {
                            $folders.Add($value)
                        }
                    }
                }
            }
            if ($folders.Count -gt 0) {
                $result.Add([pscustomobject]@{
                    kind    = 'vscode'
                    tool    = $tool
                    folders = $folders.ToArray()
                })
            }
        } catch {
            try { Write-SRLog -Level DEBUG -Message ("DevWorkspace {0} failed: {1}" -f $tool, $_.Exception.Message) } catch { }
        }
    }

    # JetBrains IDEs keep recent projects in recentProjects.xml.
    try {
        $jetbrainsRoot = Join-Path $env:APPDATA 'JetBrains'
        if (Test-Path -LiteralPath $jetbrainsRoot) {
            foreach ($product in @(Get-ChildItem -LiteralPath $jetbrainsRoot -Directory -ErrorAction SilentlyContinue)) {
                $recentPath = Join-Path $product.FullName 'options\recentProjects.xml'
                if (-not (Test-Path -LiteralPath $recentPath)) { continue }
                try {
                    [xml]$xml = Get-Content -LiteralPath $recentPath -Raw -ErrorAction Stop
                    $folders = New-Object System.Collections.Generic.List[string]
                    foreach ($component in @($xml.component)) {
                        if ([string]$component.name -ne 'RecentProjectsManager') { continue }
                        foreach ($project in @($component.option | Where-Object { $_.name -eq 'recentPaths' } | ForEach-Object { $_.list.path })) {
                            $value = ([string]$project).Replace('$USER_HOME$', $env:USERPROFILE)
                            if (-not [string]::IsNullOrWhiteSpace($value) -and (Test-Path -LiteralPath $value) -and -not $folders.Contains($value)) {
                                $folders.Add($value)
                                if ($folders.Count -ge 5) { break }
                            }
                        }
                    }
                    if ($folders.Count -gt 0) {
                        $result.Add([pscustomobject]@{
                            kind    = 'jetbrains'
                            tool    = $product.Name
                            folders = $folders.ToArray()
                        })
                    }
                } catch { }
            }
        }
    } catch { }

    # Windows Terminal layouts live in state.json inside the store package,
    # under persistedWindowLayouts[].tabLayout[]. The exact nesting has changed
    # between Terminal versions (tabs vs panes vs a nested tab object), and a
    # fixed path silently captured nothing at all, so this walks the whole
    # structure and collects anything that looks like a tab.
    #
    # Verified against Terminal's source: WindowLayout serializes as
    # { tabLayout, initialPosition, launchMode, initialSize }, and tab
    # settings carry "startingDirectory" and "tabTitle".
    try {
        $wtStates = @(
            (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\state.json'),
            (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\state.json'),
            (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminalCanary_8wekyb3d8bbwe\LocalState\state.json'),
            (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\LocalState\state.json')
        )
        $wtState = $null
        foreach ($candidate in $wtStates) {
            if (Test-Path -LiteralPath $candidate) { $wtState = $candidate; break }
        }
        if (-not [string]::IsNullOrWhiteSpace([string]$script:SRTerminalStateOverride)) {
            $wtState = [string]$script:SRTerminalStateOverride
        }
        if ($null -ne $wtState) {
            $state = Get-Content -LiteralPath $wtState -Raw -ErrorAction Stop | ConvertFrom-Json
            $dirs = New-Object System.Collections.Generic.List[string]
            $tabRows = New-Object System.Collections.Generic.List[object]

            # Recursive walk. A node counts as a tab when it carries a
            # directory or a title; children live under any of the known
            # container keys. A node budget stops a malformed file from
            # hanging the capture.
            $maxNodes = 5000
            $visited = 0
            $walk = $null
            $walk = {
                param($Node, [int]$Depth)
                if ($null -eq $Node -or $Depth -gt 12 -or $visited -ge $maxNodes) { return }
                foreach ($item in @($Node)) {
                    if ($null -eq $item) { continue }
                    if ($item -is [string] -or $item -is [ValueType]) { continue }
                    $visited++
                    if ($visited -ge $maxNodes) { return }
                    if ($item -isnot [System.Management.Automation.PSCustomObject]) { continue }
                    $dirValue = ''
                    foreach ($key in @('startingDirectory', 'cwd', 'directory')) {
                        $property = $item.PSObject.Properties[$key]
                        if ($null -ne $property -and -not [string]::IsNullOrWhiteSpace([string]$property.Value)) {
                            $dirValue = [string]$property.Value
                            break
                        }
                    }
                    $titleValue = ''
                    foreach ($key in @('tabTitle', 'title')) {
                        $property = $item.PSObject.Properties[$key]
                        if ($null -ne $property -and -not [string]::IsNullOrWhiteSpace([string]$property.Value)) {
                            $titleValue = [string]$property.Value
                            break
                        }
                    }
                    $profileValue = ''
                    $profileProperty = $item.PSObject.Properties['profile']
                    if ($null -ne $profileProperty -and $null -ne $profileProperty.Value) { $profileValue = [string]$profileProperty.Value }

                    if (-not [string]::IsNullOrWhiteSpace($dirValue)) {
                        $dirValue = $dirValue.Trim()
                        if ($dirValue.StartsWith('file://')) { try { $dirValue = ([uri]$dirValue).LocalPath } catch { } }
                        $dirValue = [Environment]::ExpandEnvironmentVariables($dirValue)
                    }
                    if (-not [string]::IsNullOrWhiteSpace($dirValue)) {
                        $tabRows.Add([pscustomobject]@{ title = $titleValue; profile = $profileValue; cwd = $dirValue })
                        if (-not $dirs.Contains($dirValue)) { $dirs.Add($dirValue) }
                    } elseif (-not [string]::IsNullOrWhiteSpace($titleValue) -and -not [string]::IsNullOrWhiteSpace($profileValue)) {
                        # A tab with no directory is still a tab worth reopening.
                        $tabRows.Add([pscustomobject]@{ title = $titleValue; profile = $profileValue; cwd = '' })
                    }

                    foreach ($childKey in @('tabLayout', 'tabs', 'panes', 'tab', 'persistedWindowLayouts', 'windows')) {
                        $child = $item.PSObject.Properties[$childKey]
                        if ($null -ne $child) { & $walk $child.Value ($Depth + 1) }
                    }
                }
            }
            & $walk $state 0

            if ($tabRows.Count -gt 0) {
                $result.Add([pscustomobject]@{
                    kind    = 'terminal'
                    tool    = 'Windows Terminal'
                    folders = $dirs.ToArray()
                    tabs    = $tabRows.ToArray()
                })
            } else {
                # Verified on real Windows Terminal: state.json does not grow a
                # persistedWindowLayouts section during a session or on a clean
                # exit unless firstWindowPreference is set to
                # persistedWindowLayout (it defaults to defaultProfile). So this
                # file is usually empty and a crash leaves nothing to read.
                # Log it once at debug level rather than capturing silently.
                try {
                    Write-SRLog -Level DEBUG -Message ('Windows Terminal state.json has no persisted layouts ({0}); its tabs were not captured. Set firstWindowPreference to persistedWindowLayout to enable this.' -f $wtState)
                } catch { }
            }
        }
    } catch {
        try { Write-SRLog -Level DEBUG -Message ("Windows Terminal state could not be read: {0}" -f $_.Exception.Message) } catch { }
    }

    return $result.ToArray()
}

function Get-SRJetBrainsLauncher {
    # Maps a JetBrains config folder (for example IntelliJIdea2024.1) to the
    # installed IDE launcher so restore can open the project directly instead
    # of falling back to an Explorer window.
    param([string]$Product)
    if ([string]::IsNullOrWhiteSpace($Product)) { return $null }

    $executables = @{
        'IntelliJIdea' = 'idea64.exe'
        'IdeaIC'       = 'idea64.exe'
        'PyCharm'      = 'pycharm64.exe'
        'WebStorm'     = 'webstorm64.exe'
        'PhpStorm'     = 'phpstorm64.exe'
        'RubyMine'     = 'rubymine64.exe'
        'CLion'        = 'clion64.exe'
        'GoLand'       = 'goland64.exe'
        'Rider'        = 'rider64.exe'
        'DataGrip'     = 'datagrip64.exe'
        'DataSpell'    = 'dataspell64.exe'
        'AppCode'      = 'appcode64.exe'
        'Aqua'         = 'aqua64.exe'
        'RustRover'    = 'rustrover64.exe'
        'Writerside'   = 'writerside64.exe'
    }
    $exeName = $null
    foreach ($prefix in @($executables.Keys | Sort-Object -Property Length -Descending)) {
        if ($Product -like ($prefix + '*')) {
            $exeName = [string]$executables[$prefix]
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($exeName)) { return $null }

    $roots = @(
        (Join-Path $env:LOCALAPPDATA 'Programs'),
        (Join-Path $env:LOCALAPPDATA 'JetBrains\Toolbox\apps'),
        (Join-Path $env:ProgramFiles 'JetBrains')
    )
    # 32-bit Windows has no ProgramFiles(x86); a null would throw Join-Path.
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $roots += (Join-Path ${env:ProgramFiles(x86)} 'JetBrains')
    }
    foreach ($root in $roots) {
        if ([string]::IsNullOrWhiteSpace([string]$root) -or -not (Test-Path -LiteralPath $root)) { continue }
        try {
            $found = Get-ChildItem -LiteralPath $root -Filter $exeName -File -Recurse -Depth 4 -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($null -ne $found) { return $found.FullName }
        } catch { }
    }
    return $null
}

function Get-SRSystemProfile {
    # Static facts about this PC, written into every snapshot so a restore
    # opened on a different machine can explain what changed. Nothing here is
    # identity or hardware serial data: only version, locale and screen sizes.
    $scale = 100
    try {
        $dpi = 0
        $dpiSetting = Get-ItemProperty -LiteralPath 'HKCU:\Control Panel\Desktop\WindowMetrics' -Name 'AppliedDPI' -ErrorAction Stop
        $dpi = [int]$dpiSetting.AppliedDPI
        if ($dpi -gt 0) { $scale = [int][Math]::Round(($dpi / 96.0) * 100, 0) }
    } catch { }

    $monitors = @()
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        $monitors = @(
            [System.Windows.Forms.Screen]::AllScreens |
                ForEach-Object { '{0}x{1}' -f $_.Bounds.Width, $_.Bounds.Height } |
                Sort-Object -Unique
        )
    } catch { }
    $culture = ''
    try { $culture = [System.Globalization.CultureInfo]::CurrentUICulture.Name } catch { }

    return [pscustomobject]@{
        machineName = [string]$env:COMPUTERNAME
        osVersion   = [string][Environment]::OSVersion.Version
        osBuild     = [System.Environment]::OSVersion.VersionString
        scale       = $scale
        culture     = $culture
        monitors    = $monitors
    }
}

function Compare-SRSystemProfile {
    # Differences between the machine that captured a snapshot and this one.
    # Returns an empty list when both profiles match or either is missing, so
    # older snapshots never produce false warnings.
    param(
        [object]$FromSnapshot,
        [object]$Current = (Get-SRSystemProfile)
    )
    $changes = New-Object System.Collections.Generic.List[object]
    if ($null -eq $FromSnapshot -or $null -eq $Current) { return @() }

    $currentMachine = [string]$Current.machineName
    $snapshotMachine = ''
    try { $snapshotMachine = [string]$FromSnapshot.machineName } catch { }
    if (-not [string]::IsNullOrWhiteSpace($snapshotMachine) -and
        -not [string]::IsNullOrWhiteSpace($currentMachine) -and
        -not [string]::Equals($snapshotMachine, $currentMachine, [System.StringComparison]::OrdinalIgnoreCase)) {
        $changes.Add([pscustomobject]@{ Key = 'ProfileMachine'; Arg = $snapshotMachine })
    }

    $snapshotMonitors = @()
    try { $snapshotMonitors = @($FromSnapshot.monitors | Where-Object { $_ }) } catch { }
    $currentMonitors = @($Current.monitors | Where-Object { $_ })
    if ($snapshotMonitors.Count -gt 0 -and $currentMonitors.Count -gt 0) {
        $from = (@($snapshotMonitors | Sort-Object) -join ', ')
        $to = (@($currentMonitors | Sort-Object) -join ', ')
        if (-not [string]::Equals($from, $to, [System.StringComparison]::OrdinalIgnoreCase)) {
            $changes.Add([pscustomobject]@{ Key = 'ProfileMonitors'; Arg = ('{0} -> {1}' -f $from, $to) })
        }
    }

    $snapshotScale = 0
    try { $snapshotScale = [int]$FromSnapshot.scale } catch { }
    if ($snapshotScale -gt 0 -and [int]$Current.scale -gt 0 -and $snapshotScale -ne [int]$Current.scale) {
        $changes.Add([pscustomobject]@{ Key = 'ProfileScale'; Arg = ('{0}% -> {1}%' -f $snapshotScale, [int]$Current.scale) })
    }

    $snapshotCulture = ''
    try { $snapshotCulture = [string]$FromSnapshot.culture } catch { }
    if (-not [string]::IsNullOrWhiteSpace($snapshotCulture) -and
        -not [string]::IsNullOrWhiteSpace([string]$Current.culture) -and
        -not [string]::Equals($snapshotCulture, [string]$Current.culture, [System.StringComparison]::OrdinalIgnoreCase)) {
        $changes.Add([pscustomobject]@{ Key = 'ProfileCulture'; Arg = $snapshotCulture })
    }

    return $changes.ToArray()
}

function Get-SRRecoveryTimeline {
    # Recent crash, restart and kernel-power events in one ordered list for
    # the Studio. Reading the event log is read-only locally; nothing leaves
    # the PC. Days without events are simply absent from the result.
    param(
        [int]$Days = 30,
        [ValidateRange(1, 200)][int]$MaxEvents = 40,
        [datetime]$Now = (Get-Date)
    )
    if ($Days -lt 1) { $Days = 1 }
    $since = $Now.AddDays(-1 * $Days)
    $entries = New-Object System.Collections.Generic.List[object]

    # (Id, provider, kind key, description expression)
    $eventMap = @(
        @{ Id = 41;   Provider = 'Microsoft-Windows-Kernel-Power';          Kind = 'PowerLoss'; Priority = 0 },
        @{ Id = 1001; Provider = 'Microsoft-Windows-WER-SystemErrorReporting'; Kind = 'BlueScreen'; Priority = 1 },
        @{ Id = 6008; Provider = '';                                          Kind = 'Unexpected'; Priority = 2 },
        @{ Id = 1074; Provider = '';                                          Kind = 'Initiated';  Priority = 3 },
        @{ Id = 6006; Provider = '';                                          Kind = 'Clean';      Priority = 4 },
        @{ Id = 6005; Provider = 'EventLog';                                  Kind = 'Boot';       Priority = 5 }
    )

    foreach ($definition in $eventMap) {
        $query = @{ LogName = 'System'; Id = $definition.Id; StartTime = $since }
        if (-not [string]::IsNullOrWhiteSpace($definition.Provider)) { $query['ProviderName'] = $definition.Provider }
        $events = @()
        try { $events = @(Get-WinEvent -FilterHashtable $query -ErrorAction SilentlyContinue) } catch { }
        foreach ($event in $events) {
            $arg = ''
            if ($definition.Kind -eq 'BlueScreen') {
                if ([string]$event.Message -match '0x[0-9a-fA-F]{8}') { $arg = $Matches[0] }
            } elseif ($definition.Kind -eq 'Initiated') {
                # Event 1074 messages are localized, so read the structured
                # properties: 0 process path, 2 reason code, 6 user, 7 action.
                try {
                    $properties = @($event.Properties | ForEach-Object { [string]$_.Value })
                    if ($properties.Count -gt 2) {
                        $action = [int]$properties[2]
                        if ($action -eq 2) { $arg = 'restart' }
                        elseif ($action -eq 3) { $arg = 'poweroff' }
                        elseif ($action -eq 4) { $arg = 'logoff' }
                        elseif ($action -eq 5) { $arg = 'sleep' }
                    }
                    if ([string]::IsNullOrWhiteSpace($arg)) {
                        if ($properties.Count -gt 0 -and $properties[0] -match '([^\\/]+\.exe)') { $arg = $Matches[1] }
                        elseif ($properties.Count -gt 6 -and -not [string]::IsNullOrWhiteSpace($properties[6])) { $arg = $properties[6] }
                    }
                } catch { }
                if ([string]::IsNullOrWhiteSpace($arg)) { $arg = 'Windows' }
            }
            $entries.Add([pscustomobject]@{
                At       = [datetime]$event.TimeCreated
                Kind     = $definition.Kind
                Priority = $definition.Priority
                Arg      = $arg
                Id       = $definition.Id
            })
        }
    }

    # A crash and the "unexpected shutdown" notice Windows writes for it are
    # one event. Keep the highest-priority record per timestamp minute.
    $seen = @{}
    $kept = New-Object System.Collections.Generic.List[object]
    $ordered = @($entries | Sort-Object -Property Priority, At)
    foreach ($entry in $ordered) {
        $bucket = ('{0:yyyyMMddHHmm}' -f $entry.At)
        if ($seen.ContainsKey($bucket)) { continue }
        $seen[$bucket] = $true
        $kept.Add($entry)
    }

    return @($kept |
        Sort-Object -Property At -Descending |
        Select-Object -First $MaxEvents)
}

function Get-SRLastShutdownReason {
    # Plain-language reason for the most recent shutdown, and whether it was
    # a crash. Replaces guesswork in the restore prompt with facts. ReasonKey
    # and ReasonArg let the UI translate the reason; Reason stays in English
    # for diagnostics/CLI output.
    $result = [pscustomobject]@{ Kind = 'unknown'; Reason = ''; ReasonKey = ''; ReasonArg = ''; At = $null }
    try {
        $since = (Get-Date).AddDays(-7)
        $events = @()
        foreach ($filter in @(
            @{ LogName = 'System'; Id = 41; ProviderName = 'Microsoft-Windows-Kernel-Power' },
            @{ LogName = 'System'; Id = 1001; ProviderName = 'Microsoft-Windows-WER-SystemErrorReporting' },
            @{ LogName = 'System'; Id = 6008 },
            @{ LogName = 'System'; Id = 1074 },
            @{ LogName = 'System'; Id = 6006 }
        )) {
            $query = @{ LogName = 'System'; Id = $filter['Id']; StartTime = $since }
            if ($filter['ProviderName']) { $query['ProviderName'] = $filter['ProviderName'] }
            foreach ($event in @(Get-WinEvent -FilterHashtable $query -ErrorAction SilentlyContinue)) {
                $properties = @()
                try { $properties = @($event.Properties | ForEach-Object { [string]$_.Value }) } catch { }
                $events += [pscustomobject]@{ Id = $filter['Id']; At = $event.TimeCreated; Message = [string]$event.Message; Properties = $properties }
            }
        }
        $events = @($events | Sort-Object -Property At -Descending)
        if ($events.Count -eq 0) { return $result }

        $bugcheck = @($events | Where-Object { $_.Id -eq 1001 } | Select-Object -First 1)
        $kernelPower = @($events | Where-Object { $_.Id -eq 41 } | Select-Object -First 1)
        $unexpected = @($events | Where-Object { $_.Id -eq 6008 } | Select-Object -First 1)
        $initiated = @($events | Where-Object { $_.Id -eq 1074 } | Select-Object -First 1)
        $clean = @($events | Where-Object { $_.Id -eq 6006 } | Select-Object -First 1)

        $cleanAt = [datetime]::MinValue
        if ($clean.Count -gt 0) { $cleanAt = $clean[0].At }
        if ($bugcheck.Count -gt 0 -and $cleanAt -lt $bugcheck[0].At) {
            $stop = ''
            if ($bugcheck[0].Message -match '0x[0-9a-fA-F]{8}') { $stop = $Matches[0] }
            $result.Kind = 'crash'
            $result.ReasonKey = 'ShutdownBlueScreen'
            $result.ReasonArg = $stop
            $result.Reason = 'Blue screen (stop code ' + $stop + ')'
            $result.At = $bugcheck[0].At
            return $result
        }
        if ($kernelPower.Count -gt 0 -and $cleanAt -lt $kernelPower[0].At) {
            $result.Kind = 'crash'
            $result.ReasonKey = 'ShutdownPowerLoss'
            $result.Reason = 'Power loss or forced restart (the system did not shut down cleanly)'
            $result.At = $kernelPower[0].At
            return $result
        }
        if ($unexpected.Count -gt 0 -and $cleanAt -lt $unexpected[0].At) {
            $result.Kind = 'crash'
            $result.ReasonKey = 'ShutdownUnexpected'
            $result.Reason = 'Unexpected shutdown'
            $result.At = $unexpected[0].At
            return $result
        }
        if ($initiated.Count -gt 0) {
            # Event 1074 messages are localized, so parse the structured
            # properties: the first is the process path, the last is the user.
            # Never return an empty "initiated by" name.
            $by = ''
            $properties = @($initiated[0].Properties)
            if ($properties.Count -gt 0) {
                $processValue = [string]$properties[0]
                if ($processValue -match '([^\\/]+\.exe)') { $by = $Matches[1] }
                elseif ($properties.Count -gt 6 -and -not [string]::IsNullOrWhiteSpace([string]$properties[6])) {
                    $by = [string]$properties[6]
                }
            }
            if ([string]::IsNullOrWhiteSpace($by)) { $by = 'Windows' }
            $result.Kind = 'clean'
            $result.ReasonKey = 'ShutdownInitiated'
            $result.ReasonArg = $by
            $result.Reason = 'Shutdown initiated by ' + $by
            $result.At = $initiated[0].At
            return $result
        }
        if ($clean.Count -gt 0) {
            $result.Kind = 'clean'
            $result.ReasonKey = 'ShutdownNormal'
            $result.Reason = 'Normal shutdown'
            $result.At = $clean[0].At
        }
    } catch { }
    return $result
}

function Get-SRCrashInsight {
    # Correlates the last unexpected shutdown with the newest snapshot taken
    # before it. Event 41/6008 are written at the next boot, so LossMinutes is
    # an upper bound, never a claim about the exact crash instant.
    param(
        [AllowNull()]$Crash,
        [object[]]$Files = $null,
        [datetime]$Now = (Get-Date)
    )

    $result = [pscustomobject]@{
        Kind             = 'unknown'
        At               = $null
        Basis            = 'event-time'
        RecoveryPointAt  = $null
        RecoverySnapshot = ''
        LossMinutes      = 0
        LossIsUpperBound = $true
        Available        = $false
        NewerSnapshotAt  = $null
        IsRecent         = $false
        Reason           = ''
    }

    if ($null -eq $Crash) { return $result }
    try { $result.Kind = [string]$Crash.Kind } catch { }
    if ([string]$result.Kind -ne 'crash') { return $result }

    $crashAt = $null
    try { $crashAt = [datetime]$Crash.At } catch { }
    if ($null -eq $crashAt) { return $result }
    $result.At = $crashAt.ToString('o')
    $result.IsRecent = ((($Now - $crashAt).TotalDays -le 7) -and (($Now - $crashAt).TotalDays -ge 0))

    $list = if ($null -ne $Files -and @($Files).Count -gt 0) {
        @($Files | Sort-Object -Property LastWriteTime -Descending)
    } else {
        @(Get-SRSnapshotFiles)
    }

    $recovery = $null
    $newerAt = $null
    foreach ($file in $list) {
        try {
            $snapshot = Read-SRSnapshotFile -Path $file.FullName
            $captured = [DateTimeOffset]::Parse([string]$snapshot.capturedAt, [System.Globalization.CultureInfo]::InvariantCulture).LocalDateTime
        } catch {
            continue
        }
        if ($null -eq $newerAt -and $captured -gt $crashAt) { $newerAt = $captured }
        if ($captured -le $crashAt) {
            $recovery = [pscustomobject]@{ File = $file; CapturedAt = $captured }
            break
        }
    }

    if ($null -ne $newerAt) { $result.NewerSnapshotAt = ([datetime]$newerAt).ToString('o') }
    if ($null -eq $recovery) {
        $result.Reason = 'NoSnapshotBeforeCrash'
        return $result
    }

    $loss = [Math]::Max(0, [Math]::Round(($crashAt - $recovery.CapturedAt).TotalMinutes, 1))
    $result.Available = $true
    $result.RecoveryPointAt = ([datetime]$recovery.CapturedAt).ToString('o')
    $result.RecoverySnapshot = [string]$recovery.File.Name
    $result.LossMinutes = $loss
    return $result
}

function Get-SROfficeRecoveryFiles {
    # Lists the AutoRecover files Office keeps after a crash, so the user can
    # be pointed straight at them from the restore window.
    $result = New-Object System.Collections.Generic.List[object]
    $roots = @(
        @{ App = 'Word';  Path = Join-Path $env:APPDATA 'Microsoft\Word' },
        @{ App = 'Excel'; Path = Join-Path $env:APPDATA 'Microsoft\Excel' },
        @{ App = 'PowerPoint'; Path = Join-Path $env:APPDATA 'Microsoft\PowerPoint' },
        @{ App = 'Office'; Path = Join-Path $env:LOCALAPPDATA 'Microsoft\Office\UnsavedFiles' }
    )
    foreach ($root in $roots) {
        try {
            if (-not (Test-Path -LiteralPath $root.Path)) { continue }
            $files = @(Get-ChildItem -LiteralPath $root.Path -File -ErrorAction SilentlyContinue |
                Where-Object { $_.Extension -in '.asd', '.wbk', '.xar', '.xlsb' -and $_.LastWriteTime -gt (Get-Date).AddDays(-3) })
            foreach ($file in $files) {
                $result.Add([pscustomobject]@{
                    app  = $root.App
                    file = $file.FullName
                    at   = $file.LastWriteTime.ToString('o')
                    size = $file.Length
                })
            }
        } catch { }
    }
    return $result.ToArray()
}

function Get-SRWorkspaces {
    # Named, manually saved sessions. Each is a full snapshot copy under
    # <data>\workspaces\<name>.json that the tray can restore directly.
    $result = New-Object System.Collections.Generic.List[object]
    try {
        $dir = Join-Path $script:SRRoot 'workspaces'
        if (-not (Test-Path -LiteralPath $dir)) { return $result.ToArray() }
        foreach ($file in @(Get-ChildItem -LiteralPath $dir -Filter '*.json' -File -ErrorAction SilentlyContinue | Sort-Object -Property Name)) {
            $entry = [pscustomobject]@{
                Name       = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
                Path       = $file.FullName
                At         = $file.LastWriteTime
                CapturedAt = $file.LastWriteTime
                Size       = [int64]$file.Length
                Apps       = 0
                Folders    = 0
                Browsers   = 0
                Tabs       = 0
            }
            try {
                $snapshot = Read-SRSnapshotFile -Path $file.FullName
                $capturedProperty = $snapshot.PSObject.Properties['capturedAt']
                if ($null -ne $capturedProperty -and -not [string]::IsNullOrWhiteSpace([string]$capturedProperty.Value)) {
                    $entry.CapturedAt = [DateTimeOffset]::Parse([string]$capturedProperty.Value, [System.Globalization.CultureInfo]::InvariantCulture).LocalDateTime
                }
                $entry.Apps = @($snapshot.apps).Count
                $entry.Folders = @($snapshot.explorer).Count
                $entry.Browsers = @($snapshot.browsers).Count
                $tabs = 0
                foreach ($browser in @($snapshot.browsers)) {
                    foreach ($profile in @($browser.profiles)) { $tabs += @($profile.tabs).Count }
                }
                $entry.Tabs = $tabs
            } catch { }
            $result.Add($entry)
        }
    } catch { }
    return $result.ToArray()
}

function Save-SRWorkspace {
    param([Parameter(Mandatory = $true)][string]$Name)
    $safe = ($Name -replace '[^\w\-. ]', '_').Trim()
    if ([string]::IsNullOrWhiteSpace($safe)) { throw 'Workspace name is empty.' }
    # A workspace must save the newest captured desktop, not whichever file
    # happens to have the newest write time after an import or copy.
    $entries = @(Get-SRSnapshots)
    if ($entries.Count -eq 0) { throw 'No snapshot exists yet.' }
    $source = $entries[0].Path
    $snapshot = $entries[0].Snapshot
    $dir = Join-Path $script:SRRoot 'workspaces'
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $target = Join-Path $dir ($safe + '.json')
    $json = $snapshot | ConvertTo-Json -Depth 12
    [System.IO.File]::WriteAllText($target, $json, (New-Object System.Text.UTF8Encoding($false)))
    try {
        $sourceThumbs = Join-Path $script:SRSnapshotDir ('thumbs\' + [System.IO.Path]::GetFileNameWithoutExtension($source))
        if (Test-Path -LiteralPath $sourceThumbs) {
            Copy-Item -LiteralPath $sourceThumbs -Destination (Join-Path $dir ($safe + '-thumbs')) -Recurse -Force
        }
    } catch { }
    return $target
}

function Remove-SRWorkspace {
    param([Parameter(Mandatory = $true)][string]$Name)
    $match = @(Get-SRWorkspaces) | Where-Object { [string]::Equals([string]$_.Name, [string]$Name, [System.StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
    if ($null -eq $match) { throw "Workspace not found: $Name" }
    Remove-Item -LiteralPath $match.Path -Force
    $thumbDir = Join-Path (Split-Path -Parent $match.Path) ($match.Name + '-thumbs')
    if (Test-Path -LiteralPath $thumbDir) {
        Remove-Item -LiteralPath $thumbDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    return $true
}

function Write-SRJsonAtomic {
    # Small JSON sidecars (restore history, checkpoint marker) must survive a
    # power cut without ever being left half-written.
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)]$Value
    )
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    $json = $Value | ConvertTo-Json -Depth 8
    $temp = Join-Path $parent ('.' + [System.IO.Path]::GetFileName($Path) + '.' + [guid]::NewGuid().ToString('N') + '.tmp')
    $temp = [System.IO.Path]::GetFullPath($temp)
    $Path = [System.IO.Path]::GetFullPath($Path)
    [System.IO.File]::WriteAllText($temp, $json, (New-Object System.Text.UTF8Encoding($false)))
    try {
        if (Test-Path -LiteralPath $Path) {
            # File.Replace keeps the old file's ACLs, but it rejects a null or
            # relative backup path; delete-then-move is equivalent and works
            # on every Windows PowerShell file system provider.
            [System.IO.File]::Delete($Path)
        }
        [System.IO.File]::Move($temp, $Path)
    } catch {
        try { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue } catch { }
        throw
    }
}

function Get-SRRestoreCheckpointPath {
    return (Join-Path $script:SRRoot 'last-restore-checkpoint.json')
}

function Get-SRRestoreCheckpoint {
    # The safety snapshot captured immediately before the newest restore.
    # A marker file makes this a single small read; when the marker is missing
    # the newest pre-restore snapshot is discovered by its reason field.
    $markerPath = Get-SRRestoreCheckpointPath
    if (Test-Path -LiteralPath $markerPath) {
        try {
            $marker = Get-Content -LiteralPath $markerPath -Raw -ErrorAction Stop | ConvertFrom-Json
            $path = [string]$marker.Path
            if (-not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path)) {
                return [pscustomobject]@{
                    Path         = $path
                    SnapshotName = Split-Path -Leaf $path
                    At           = [string]$marker.At
                    Source       = [string]$marker.Source
                }
            }
        } catch { }
    }
    foreach ($file in @(Get-SRSnapshotFiles | Select-Object -First 30)) {
        try {
            $snapshot = Read-SRSnapshotFile -Path $file.FullName
            $reasonProperty = $snapshot.PSObject.Properties['reason']
            if ($null -ne $reasonProperty -and [string]$reasonProperty.Value -eq 'pre-restore') {
                return [pscustomobject]@{
                    Path         = $file.FullName
                    SnapshotName = $file.Name
                    At           = $file.LastWriteTime.ToString('o')
                    Source       = 'restore'
                }
            }
        } catch { }
    }
    return $null
}

function New-SRRestoreCheckpoint {
    param([string]$Source = 'restore')
    $config = Get-SRConfig
    $enabled = $true
    try {
        $property = $config.PSObject.Properties['savePreRestoreSnapshot']
        if ($null -ne $property) { $enabled = [bool]$property.Value }
    } catch { }
    if (-not $enabled) { return $null }

    try {
        $previous = Get-SRRestoreCheckpoint
        $path = Save-SRSnapshot -Force -Reason 'pre-restore'
        if ([string]::IsNullOrWhiteSpace([string]$path) -or -not (Test-Path -LiteralPath $path)) { return $null }
        # Keep exactly one undo checkpoint pinned. The previous one is unpinned
        # so retention can reclaim it after the next few snapshots.
        if ($null -ne $previous -and -not [string]::IsNullOrWhiteSpace([string]$previous.Path) -and [string]$previous.Path -ne [string]$path) {
            try { [void](Set-SRSnapshotPinned -Path ([string]$previous.Path) -Pinned $false) } catch { }
        }
        [void](Set-SRSnapshotPinned -Path ([string]$path) -Pinned $true)
        $marker = [pscustomobject]@{
            Path         = [string]$path
            SnapshotName = Split-Path -Leaf $path
            At           = (Get-Date).ToString('o')
            Source       = [string]$Source
        }
        Write-SRJsonAtomic -Path (Get-SRRestoreCheckpointPath) -Value $marker
        Write-SRLog -Message ("Safety snapshot saved before restore: {0}" -f $path)
        return $marker
    } catch {
        Write-SRLog -Level WARN -Message ("Safety snapshot failed: {0}" -f $_.Exception.Message)
        return $null
    }
}

function Get-SRRestoreHistoryPath {
    return (Join-Path $script:SRRoot 'restore-history.json')
}

function Get-SRRestoreHistoryEntry {
    # Normalizes one stored entry. Storing a bare array in a one-line JSON file
    # makes ConvertFrom-Json return a single object for a one-entry file, so
    # every read walks the raw object's properties instead.
    param($Item)
    if ($null -eq $Item) { return $null }
    $verified = $false
    $verificationStatus = ''
    $expected = 0
    $verifiedCount = 0
    $verifiedAt = ''
    $missingTargets = @()
    $verifiedProperty = $Item.PSObject.Properties['Verified']
    if ($null -ne $verifiedProperty) { try { $verified = [bool]$verifiedProperty.Value } catch { } }
    $verificationProperty = $Item.PSObject.Properties['VerificationStatus']
    if ($null -ne $verificationProperty) { $verificationStatus = [string]$verificationProperty.Value }
    $expectedProperty = $Item.PSObject.Properties['Expected']
    if ($null -ne $expectedProperty) { try { $expected = [int]$expectedProperty.Value } catch { } }
    $verifiedCountProperty = $Item.PSObject.Properties['VerifiedCount']
    if ($null -ne $verifiedCountProperty) { try { $verifiedCount = [int]$verifiedCountProperty.Value } catch { } }
    $verifiedAtProperty = $Item.PSObject.Properties['VerifiedAt']
    if ($null -ne $verifiedAtProperty) { $verifiedAt = [string]$verifiedAtProperty.Value }
    $missingProperty = $Item.PSObject.Properties['MissingTargets']
    if ($null -ne $missingProperty -and $null -ne $missingProperty.Value) {
        $missingTargets = @($missingProperty.Value | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    }
    return [pscustomobject]@{
        At                 = [string]$Item.At
        Source             = [string]$Item.Source
        SnapshotName       = [string]$Item.SnapshotName
        SnapshotAt         = [string]$Item.SnapshotAt
        Started            = [int]$Item.Started
        Failed             = [int]$Item.Failed
        Checkpoint         = [string]$Item.Checkpoint
        Status             = [string]$Item.Status
        Verified           = [bool]$verified
        VerificationStatus = [string]$verificationStatus
        Expected           = [int]$expected
        VerifiedCount      = [int]$verifiedCount
        MissingTargets     = @($missingTargets)
        VerifiedAt         = [string]$verifiedAt
    }
}

function Get-SRRestoreHistory {
    param([int]$Limit = 8)
    $path = Get-SRRestoreHistoryPath
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    try {
        $raw = Get-Content -LiteralPath $path -Raw -ErrorAction Stop | ConvertFrom-Json
        $entries = New-Object System.Collections.Generic.List[object]
        foreach ($item in @($raw)) {
            $entry = Get-SRRestoreHistoryEntry -Item $item
            if ($null -ne $entry) { $entries.Add($entry) }
        }
        $all = $entries.ToArray()
        if ($Limit -gt 0) { $all = @($all | Select-Object -First $Limit) }
        return $all
    } catch {
        Write-SRLog -Level WARN -Message ("Could not read restore history: {0}" -f $_.Exception.Message)
        return @()
    }
}

function Get-SRRestoreResultCounts {
    # Restore history counts an app that was already running as restored, not
    # failed: the user's desktop target was present. Disposition exists exactly
    # to keep that distinction.
    param([object[]]$Results = @())
    $started = 0
    $failed = 0
    foreach ($result in @($Results)) {
        if ($null -eq $result) { continue }
        $disposition = ''
        $property = $result.PSObject.Properties['Disposition']
        if ($null -ne $property) { $disposition = [string]$property.Value }
        if ($disposition -eq 'already-running' -or $disposition -eq 'started' -or [bool]$result.Started) {
            $started++
        } else {
            $failed++
        }
    }
    return [pscustomobject]@{ Started = [int]$started; Failed = [int]$failed }
}

function Add-SRRestoreHistory {
    param(
        [string]$SnapshotPath = '',
        [string]$SnapshotAt = '',
        [string]$Source = 'manual',
        [int]$Started = 0,
        [int]$Failed = 0,
        [string]$CheckpointPath = '',
        [string]$Status = 'completed',
        [bool]$Verified = $false,
        [string]$VerificationStatus = '',
        [int]$Expected = 0,
        [int]$VerifiedCount = 0,
        [string[]]$MissingTargets = @(),
        [string]$VerifiedAt = ''
    )
    $entry = [pscustomobject]@{
        At                 = (Get-Date).ToString('o')
        Source             = [string]$Source
        SnapshotName       = if ([string]::IsNullOrWhiteSpace($SnapshotPath)) { '' } else { Split-Path -Leaf $SnapshotPath }
        SnapshotAt         = [string]$SnapshotAt
        Started            = [int]$Started
        Failed             = [int]$Failed
        Checkpoint         = [string]$CheckpointPath
        Status             = [string]$Status
        Verified           = [bool]$Verified
        VerificationStatus = [string]$VerificationStatus
        Expected           = [int]$Expected
        VerifiedCount      = [int]$VerifiedCount
        MissingTargets     = @($MissingTargets | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        VerifiedAt         = [string]$VerifiedAt
    }
    try {
        $existing = @(Get-SRRestoreHistory -Limit 19)
        $all = New-Object System.Collections.Generic.List[object]
        $all.Add($entry)
        foreach ($previous in $existing) {
            if ($null -ne $previous) { $all.Add($previous) }
        }
        $trimmed = @($all.ToArray() | Select-Object -First 20)
        Write-SRJsonAtomic -Path (Get-SRRestoreHistoryPath) -Value $trimmed
        Write-SRLog -Message ("Restore history recorded: {0}, {1} started, {2} failed." -f $entry.Source, $entry.Started, $entry.Failed)
    } catch {
        Write-SRLog -Level WARN -Message ("Could not record restore history: {0}" -f $_.Exception.Message)
    }
    return $entry
}

function Get-SRFolderBytes {
    param([string]$Path)
    $bytes = [int64]0
    try {
        foreach ($file in @(Get-ChildItem -LiteralPath $Path -Recurse -File -Force -ErrorAction SilentlyContinue)) {
            $bytes += [int64]$file.Length
        }
    } catch { }
    return $bytes
}

function Get-SRStorageHealth {
    # Read-only local audit: unreadable snapshots, thumbnail folders whose
    # snapshot is gone, and temporary files left by an interrupted write.
    $snapshotDir = Get-SRSnapshotDirectory
    $root = Get-SRRoot
    $files = @(Get-SRSnapshotFiles)
    $validThumbs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $files) {
        $name = [string]$file.Name
        if ($name.EndsWith('.gz', [System.StringComparison]::OrdinalIgnoreCase)) { $name = $name.Substring(0, $name.Length - 3) }
        if ($name.EndsWith('.json', [System.StringComparison]::OrdinalIgnoreCase)) { $name = $name.Substring(0, $name.Length - 5) }
        if ($name.StartsWith('session-', [System.StringComparison]::OrdinalIgnoreCase)) { $name = $name.Substring(8) }
        [void]$validThumbs.Add($name)
    }

    $unreadable = New-Object System.Collections.Generic.List[object]
    $snapshotBytes = [int64]0
    foreach ($file in $files) {
        $snapshotBytes += [int64]$file.Length
        try {
            [void](Read-SRSnapshotFile -Path $file.FullName)
        } catch {
            $unreadable.Add([pscustomobject]@{ Path = $file.FullName; Name = $file.Name; Bytes = [int64]$file.Length })
        }
    }

    $orphanThumbs = New-Object System.Collections.Generic.List[object]
    $thumbsRoot = Join-Path $snapshotDir 'thumbs'
    if (Test-Path -LiteralPath $thumbsRoot) {
        foreach ($folder in @(Get-ChildItem -LiteralPath $thumbsRoot -Directory -ErrorAction SilentlyContinue)) {
            if (-not $validThumbs.Contains([string]$folder.Name)) {
                $orphanThumbs.Add([pscustomobject]@{ Path = $folder.FullName; Name = $folder.Name; Bytes = (Get-SRFolderBytes -Path $folder.FullName) })
            }
        }
    }

    $tempFiles = New-Object System.Collections.Generic.List[object]
    foreach ($dir in @($snapshotDir, $root, (Join-Path $root 'workspaces'))) {
        if ([string]::IsNullOrWhiteSpace($dir) -or -not (Test-Path -LiteralPath $dir)) { continue }
        foreach ($temp in @(Get-ChildItem -LiteralPath $dir -Filter '*.tmp' -File -Force -ErrorAction SilentlyContinue)) {
            $tempFiles.Add([pscustomobject]@{ Path = $temp.FullName; Name = $temp.Name; Bytes = [int64]$temp.Length })
        }
    }

    $workspaceThumbs = New-Object System.Collections.Generic.List[object]
    $workspaceDir = Join-Path $root 'workspaces'
    if (Test-Path -LiteralPath $workspaceDir) {
        foreach ($folder in @(Get-ChildItem -LiteralPath $workspaceDir -Directory -Filter '*-thumbs' -ErrorAction SilentlyContinue)) {
            $baseName = [string]$folder.Name
            $baseName = $baseName.Substring(0, $baseName.Length - 7)
            if (-not (Test-Path -LiteralPath (Join-Path $workspaceDir ($baseName + '.json')))) {
                $workspaceThumbs.Add([pscustomobject]@{ Path = $folder.FullName; Name = $folder.Name; Bytes = (Get-SRFolderBytes -Path $folder.FullName) })
            }
        }
    }

    $reclaimable = [int64]0
    # @(GenericList) yields the list itself in some PowerShell versions, so
    # enumerate with ToArray() to get the individual items every time.
    foreach ($item in @($unreadable.ToArray())) { $reclaimable += [int64]$item.Bytes }
    foreach ($item in @($orphanThumbs.ToArray())) { $reclaimable += [int64]$item.Bytes }
    foreach ($item in @($tempFiles.ToArray())) { $reclaimable += [int64]$item.Bytes }
    foreach ($item in @($workspaceThumbs.ToArray())) { $reclaimable += [int64]$item.Bytes }

    return [pscustomobject]@{
        GeneratedAt                = (Get-Date).ToString('o')
        SnapshotCount              = [int]$files.Count
        SnapshotBytes              = $snapshotBytes
        UnreadableSnapshots        = $unreadable.ToArray()
        UnreadableCount            = [int]$unreadable.Count
        OrphanedThumbnails         = $orphanThumbs.ToArray()
        OrphanedCount              = [int]$orphanThumbs.Count
        TempFiles                  = $tempFiles.ToArray()
        TempCount                  = [int]$tempFiles.Count
        OrphanedWorkspaceThumbnails = $workspaceThumbs.ToArray()
        WorkspaceThumbnailCount    = [int]$workspaceThumbs.Count
        ReclaimableBytes           = $reclaimable
        Healthy                    = (($unreadable.Count + $orphanThumbs.Count + $tempFiles.Count + $workspaceThumbs.Count) -eq 0)
    }
}

function Get-SRRetentionSettings {
    # One place that turns config into retention arguments. Both the automatic
    # snapshot path and the manual storage cleanup call this, so they cannot
    # drift apart again: the snapshot path previously omitted -Tiered entirely
    # and therefore kept deleting history beyond the recent window while the
    # cleanup button honoured tiers.
    param([object]$Config = $null)
    if ($null -eq $Config) { $Config = Get-SRConfig }

    $keep = 48
    $maxAgeDays = 0
    $tiered = $true
    $hourlyDays = 7
    $dailyDays = 30
    $pinned = @()

    try { $keep = [int]$Config.keepSnapshots } catch { }
    try { $maxAgeDays = [int]$Config.keepSnapshotDays } catch { }
    try {
        $property = $Config.PSObject.Properties['tieredRetention']
        if ($null -ne $property) { $tiered = [bool]$property.Value }
    } catch { }
    try {
        $property = $Config.PSObject.Properties['keepHourlyDays']
        if ($null -ne $property) { $hourlyDays = [int]$property.Value }
    } catch { }
    try {
        $property = $Config.PSObject.Properties['keepDailyDays']
        if ($null -ne $property) { $dailyDays = [int]$property.Value }
    } catch { }
    try { $pinned = @($Config.pinnedSnapshots) } catch { }

    if ($keep -lt 1) { $keep = 1 }

    return [pscustomobject]@{
        Keep        = $keep
        MaxAgeDays  = $maxAgeDays
        Pinned      = $pinned
        Tiered      = $tiered
        HourlyDays  = $hourlyDays
        DailyDays   = $dailyDays
    }
}

function Invoke-SRRetention {
    # Applies retention with the configured policy. Callers get identical
    # behaviour whether the sweep came from a snapshot or from the cleanup
    # button.
    param([object]$Config = $null)
    $settings = Get-SRRetentionSettings -Config $Config
    Remove-OldSRSnapshots -Keep $settings.Keep -MaxAgeDays $settings.MaxAgeDays `
        -Pinned $settings.Pinned -Tiered $settings.Tiered `
        -HourlyDays $settings.HourlyDays -DailyDays $settings.DailyDays
    return $settings
}

function Invoke-SRStorageCleanup {
    # Applies retention, quarantines unreadable snapshots (never silently
    # deletes user data), and removes thumbnails/temp files that can no longer
    # be used by anything.
    $health = Get-SRStorageHealth
    $config = Get-SRConfig
    $beforeFiles = @(Get-SRSnapshotFiles)
    $beforeBytes = [int64]0
    foreach ($file in $beforeFiles) { $beforeBytes += [int64]$file.Length }
    try {
        [void](Invoke-SRRetention -Config $config)
    } catch {
        Write-SRLog -Level WARN -Message ("Retention during cleanup failed: {0}" -f $_.Exception.Message)
    }
    $afterFiles = @(Get-SRSnapshotFiles)
    $afterBytes = [int64]0
    foreach ($file in $afterFiles) { $afterBytes += [int64]$file.Length }
    $retentionRemoved = [Math]::Max(0, $beforeFiles.Count - $afterFiles.Count)
    $bytesFreed = [int64][Math]::Max(0, $beforeBytes - $afterBytes)

    $quarantined = 0
    if ($health.UnreadableCount -gt 0) {
        $quarantineRoot = Join-Path (Get-SRRoot) ('quarantine\' + (Get-Date).ToString('yyyyMMdd-HHmmss', [System.Globalization.CultureInfo]::InvariantCulture))
        try {
            New-Item -ItemType Directory -Path $quarantineRoot -Force | Out-Null
            foreach ($item in @($health.UnreadableSnapshots)) {
                if (-not (Test-Path -LiteralPath $item.Path)) { continue }
                try {
                    Move-Item -LiteralPath $item.Path -Destination (Join-Path $quarantineRoot $item.Name) -Force
                    $quarantined++
                } catch { }
            }
        } catch { }
    }

    $removed = 0
    foreach ($item in @($health.OrphanedThumbnails)) {
        if (Test-Path -LiteralPath $item.Path) {
            try { Remove-Item -LiteralPath $item.Path -Recurse -Force; $removed++; $bytesFreed += [int64]$item.Bytes } catch { }
        }
    }
    foreach ($item in @($health.OrphanedWorkspaceThumbnails)) {
        if (Test-Path -LiteralPath $item.Path) {
            try { Remove-Item -LiteralPath $item.Path -Recurse -Force; $removed++; $bytesFreed += [int64]$item.Bytes } catch { }
        }
    }
    foreach ($item in @($health.TempFiles)) {
        if (Test-Path -LiteralPath $item.Path) {
            try { Remove-Item -LiteralPath $item.Path -Force; $removed++; $bytesFreed += [int64]$item.Bytes } catch { }
        }
    }

    $result = [pscustomobject]@{
        RemovedCount       = [int]$removed
        QuarantinedCount   = [int]$quarantined
        RetentionRemoved   = [int]$retentionRemoved
        BytesFreed         = [int64]$bytesFreed
        Health             = Get-SRStorageHealth
    }
    Write-SRLog -Message ("Storage cleanup: {0} removed, {1} quarantined, {2} old snapshot(s) retired, {3} bytes freed." -f $result.RemovedCount, $result.QuarantinedCount, $result.RetentionRemoved, $result.BytesFreed)
    return $result
}

function Get-SRHostExecutable {
    $candidates = @()
    if ($env:SESSIONRECOVERY_HOST_EXE) { $candidates += $env:SESSIONRECOVERY_HOST_EXE }
    $candidates += (Join-Path $PSScriptRoot 'SessionRecovery.exe')
    $candidates += (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\SessionRecovery.exe')
    $candidates += (Join-Path $env:LOCALAPPDATA 'SessionRecovery\app\SessionRecovery.exe')
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace([string]$candidate) -and (Test-Path -LiteralPath $candidate)) { return [string]$candidate }
    }
    return $null
}

function Start-SRUndoLastRestore {
    # Reopens the desktop captured immediately before the newest restore. The
    # headless restore is itself recorded, so the undo can be undone again.
    # -CheckpointPath lets Restore history undo an older entry when its safety
    # snapshot still exists.
    param([string]$CheckpointPath = '')
    if (-not [string]::IsNullOrWhiteSpace($CheckpointPath)) {
        if (-not (Test-Path -LiteralPath $CheckpointPath)) { throw 'That safety snapshot is no longer available.' }
        $checkpoint = [pscustomobject]@{
            Path         = $CheckpointPath
            SnapshotName = Split-Path -Leaf $CheckpointPath
            At           = (Get-Date).ToString('o')
            Source       = 'history'
        }
    } else {
        $checkpoint = Get-SRRestoreCheckpoint
    }
    if ($null -eq $checkpoint) { throw 'No safety snapshot is available yet.' }
    $hostExe = Get-SRHostExecutable
    if ([string]::IsNullOrWhiteSpace([string]$hostExe)) { throw 'SessionRecovery.exe is missing.' }
    [void](Start-SRDetached -FilePath $hostExe -Arguments @('--restore-manual', '-SnapshotPath', [string]$checkpoint.Path, '-NoUI'))
    return $checkpoint
}

# Event coordination is deliberately free of timers, desktop APIs and wall-clock
# time. The tray owns serialization and supplies Stopwatch.ElapsedMilliseconds.
function New-SREventSnapshotState {
    return [pscustomobject]@{
        Pending = $false; FirstSignal = [long]0; LastSignal = [long]0
        NamePending = $false; NameFirst = [long]0; NameLast = [long]0
        Generation = [long]0; InFlight = $false; LastAttempt = $null
        SessionEnding = $false; SessionEndingAttempted = $false
    }
}

function Reset-SREventSnapshotState {
    param([Parameter(Mandatory = $true)][object]$State, [switch]$CancelSessionEnding)
    $State.Pending = $false
    $State.FirstSignal = [long]0
    $State.LastSignal = [long]0
    $State.NamePending = $false
    $State.NameFirst = [long]0
    $State.NameLast = [long]0
    # Never release an active reservation, or reset the attempt cooldown.
    if ($CancelSessionEnding) {
        $State.SessionEnding = $false
        $State.SessionEndingAttempted = $false
    }
}

function Add-SREventSnapshotSignal {
    param(
        [Parameter(Mandatory = $true)][object]$State,
        [Parameter(Mandatory = $true)][string]$Signal,
        [Parameter(Mandatory = $true)][long]$NowMilliseconds,
        [bool]$Enabled = $true, [bool]$Paused = $false
    )
    if ($Signal -eq 'session-ending-cancelled') {
        Reset-SREventSnapshotState -State $State -CancelSessionEnding
        return
    }
    if (-not $Enabled -or $Paused) {
        Reset-SREventSnapshotState -State $State
        $State.SessionEnding = $false
        return
    }
    if ($Signal -eq 'session-ending') {
        Reset-SREventSnapshotState -State $State
        if (-not $State.SessionEndingAttempted) { $State.SessionEnding = $true }
        return
    }
    if ($State.SessionEnding -or $State.SessionEndingAttempted) { return }
    if ($Signal -eq 'window-name') {
        # A title-only change is weaker than a real window appearing or
        # disappearing. Keep it separate so it cannot reset the short
        # structural debounce, and let Get-SREventSnapshotRequest apply the
        # longer title-only interval.
        if (-not $State.Pending) {
            if (-not $State.NamePending) {
                $State.NameFirst = $NowMilliseconds
                $State.NamePending = $true
            }
            $State.NameLast = $NowMilliseconds
        }
        return
    }
    if (-not $State.Pending) {
        $State.Generation++
        $State.FirstSignal = $NowMilliseconds
        $State.Pending = $true
        # A structural change supersedes pending title noise; the capture that
        # follows includes the current titles anyway.
        $State.NamePending = $false
        $State.NameFirst = [long]0
        $State.NameLast = [long]0
    }
    $State.LastSignal = $NowMilliseconds
}

function Get-SREventSnapshotRequest {
    param(
        [Parameter(Mandatory = $true)][object]$State,
        [Parameter(Mandatory = $true)][long]$NowMilliseconds,
        [bool]$Busy = $false, [bool]$Enabled = $true, [bool]$Paused = $false,
        [long]$NameOnlyFirst = 0, [long]$NameOnlyLast = 0
    )
    if (-not $Enabled -or $Paused) {
        Reset-SREventSnapshotState -State $State
        $State.SessionEnding = $false
        return $null
    }
    if ($Busy -or $State.InFlight) { return $null }
    # Compatibility for callers that drain timestamps once: fold them into the
    # state so the pending title-only signal survives the next poll.
    if ($NameOnlyFirst -gt 0) {
        if (-not $State.NamePending -or $NameOnlyFirst -lt $State.NameFirst) { $State.NameFirst = $NameOnlyFirst }
        if ($NameOnlyLast -gt $State.NameLast) { $State.NameLast = $NameOnlyLast }
        $State.NamePending = $true
    } elseif ($NameOnlyLast -gt 0) {
        if (-not $State.NamePending) { $State.NameFirst = $NameOnlyLast }
        if ($NameOnlyLast -gt $State.NameLast) { $State.NameLast = $NameOnlyLast }
        $State.NamePending = $true
    }
    $shutdown = [bool]$State.SessionEnding
    if (-not $shutdown) {
        if (-not $State.Pending -and -not $State.NamePending) { return $null }
        # A title-only change is usually a browser page or a ticking clock.
        # Keep one debounce like other changes, but require a much longer
        # quiet period and a longer attempt cooldown for this weaker signal.
        $nameOnly = (-not $State.Pending)
        if ($nameOnly) {
            if (($NowMilliseconds - $State.NameLast) -lt 15000 -and
                ($NowMilliseconds - $State.NameFirst) -lt 60000) { return $null }
            if ($null -ne $State.LastAttempt -and ($NowMilliseconds - $State.LastAttempt) -lt 120000) { return $null }
        } else {
            if (($NowMilliseconds - $State.LastSignal) -lt 2000 -and
                ($NowMilliseconds - $State.FirstSignal) -lt 10000) { return $null }
            if ($null -ne $State.LastAttempt -and ($NowMilliseconds - $State.LastAttempt) -lt 30000) { return $null }
        }
    } else {
        $State.SessionEnding = $false
        $State.SessionEndingAttempted = $true
    }
    $State.Pending = $false
    $State.NamePending = $false
    $State.NameFirst = [long]0
    $State.NameLast = [long]0
    $State.LastAttempt = $NowMilliseconds
    $State.InFlight = $true
    return [pscustomobject]@{
        Reason = $(if ($shutdown) { 'session-ending' } else { 'event' })
        Shutdown = $shutdown
        Generation = [long]$State.Generation
    }
}

function Complete-SREventSnapshotRequest {
    param(
        [Parameter(Mandatory = $true)][object]$State,
        [Parameter(Mandatory = $true)][long]$NowMilliseconds
    )
    # Cooldown is measured from the attempt, including skipped/failed saves.
    $State.InFlight = $false
}

function Assert-SRSnapshotBudget {
    param([object]$Clock, [int]$BudgetMilliseconds)
    if ($BudgetMilliseconds -gt 0 -and $Clock.ElapsedMilliseconds -ge $BudgetMilliseconds) {
        throw [System.TimeoutException]::new('Snapshot capture exceeded its cooperative time budget.')
    }
}

function Get-SRSnapshotWindows {
    # A separate collector boundary also lets tests avoid live desktop capture.
    Initialize-SRNativeSessionHelpers
    return [SessionRecovery.WindowEnumerator]::GetVisibleWindows()
}

function New-SRSnapshot {
    param([string]$Reason = '', [ValidateRange(0, 2147483647)][int]$BudgetMilliseconds = 0)
    $captureClock = [System.Diagnostics.Stopwatch]::StartNew()
    $windows = @(Get-SRSnapshotWindows)
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    $processMap = Get-SRProcessMap
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    $config = Get-SRConfig
    $apps = @(Get-SRApplications -Windows $windows -ProcessMap $processMap)
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    $folders = @(Get-SRExplorerFolders -Windows $windows)
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    $browsers = @()
    if ($null -eq $config.PSObject.Properties['captureBrowserTabs'] -or [bool]$config.captureBrowserTabs) {
        $browsers = @(Get-SRBrowsers -Windows $windows -ProcessMap $processMap -Config $config)
    }
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    if ($null -eq $config.PSObject.Properties['captureMediaPlayers'] -or [bool]$config.captureMediaPlayers) {
        # Attaches the playing media file and an estimated position to media
        # player entries (currently VLC).
        Get-SRMediaPlayerMedia -Apps $apps -Config $config
    }
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds

    # Apply the user's capture exclusions before the snapshot is written, so
    # excluded names, folders and URLs never reach the JSON files on disk.

    $excludeApps = @($config.excludeApps)
    if ($excludeApps.Count -gt 0) {
        $apps = @($apps | Where-Object {
            -not (Test-SRPatternMatch -Patterns $excludeApps -Values @([string]$_.name, [string]$_.exe))
        })
        # A browser the user excluded must not keep capturing tabs or window
        # thumbnails through the browser path.
        $browsers = @($browsers | Where-Object {
            -not (Test-SRPatternMatch -Patterns $excludeApps -Values @([string]$_.key, [string]$_.name, [string]$_.exe))
        })
    }

    $excludeFolders = @($config.excludeFolders)
    if ($excludeFolders.Count -gt 0) {
        # Media files inside excluded folders must not reach the snapshot.
        foreach ($app in $apps) {
            $mediaProperty = $app.PSObject.Properties['media']
            if ($null -eq $mediaProperty -or $null -eq $mediaProperty.Value) { continue }
            $mediaFile = [string]$mediaProperty.Value.file
            if (Test-SRPatternMatch -Patterns $excludeFolders -Values @($mediaFile)) {
                $app.PSObject.Properties.Remove('media')
            }
        }
    }

    $excludeFolders = @($config.excludeFolders)
    if ($excludeFolders.Count -gt 0) {
        $folders = @($folders | Where-Object {
            -not (Test-SRPatternMatch -Patterns $excludeFolders -Values @([string]$_))
        })
    }

    $excludeUrls = @($config.excludeUrls)
    if ($excludeUrls.Count -gt 0) {
        foreach ($browser in $browsers) {
            $keptProfiles = New-Object System.Collections.Generic.List[object]
            foreach ($profile in @($browser.profiles)) {
                $before = @($profile.tabs).Count
                $profile.tabs = @($profile.tabs | Where-Object {
                    -not (Test-SRPatternMatch -Patterns $excludeUrls -Values @([string]$_.url))
                })
                # If every tab in a profile was excluded, drop the profile so
                # Smart/native restore cannot silently reopen excluded pages.
                if ($before -gt 0 -and @($profile.tabs).Count -eq 0) { continue }
                $keptProfiles.Add($profile)
            }
            $browser.profiles = $keptProfiles.ToArray()
        }
        $browsers = @($browsers | Where-Object { @($_.profiles).Count -gt 0 })
    }

    $excludeFolders = @($config.excludeFolders)
    if ($excludeFolders.Count -gt 0) {
        $apps = @(Remove-SRExcludedDocuments -Apps $apps -ExcludeFolders $excludeFolders)
    }

    $now = Get-Date
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    $logonTime = Get-SRLogonTime
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    $tabCount = 0
    foreach ($browser in $browsers) {
        foreach ($profile in $browser.profiles) {
            $tabCount += @($profile.tabs).Count
        }
    }

    # Privacy: keep query strings and fragments containing credentials out of
    # the snapshot unless the user turned redaction off. 'redactUrls' keeps its
    # historical true/false meaning (Full strip); 'redactUrlMode' selects the
    # gentler Safe mode that only blanks credential-looking parameters.
    $redactUrls = $true
    try {
        $redactProperty = $config.PSObject.Properties['redactUrls']
        if ($null -ne $redactProperty) { $redactUrls = [bool]$redactProperty.Value }
    } catch { }
    if ($redactUrls) {
        $redactMode = 'Full'
        try {
            $modeProperty = $config.PSObject.Properties['redactUrlMode']
            if ($null -ne $modeProperty -and [string]$modeProperty.Value -match '(?i)^safe$') { $redactMode = 'Safe' }
        } catch { }
        foreach ($browser in $browsers) {
            foreach ($profile in @($browser.profiles)) {
                foreach ($tab in @($profile.tabs)) {
                    $urlProperty = $tab.PSObject.Properties['url']
                    if ($null -ne $urlProperty) { $tab.url = Protect-SRUrl -Url ([string]$urlProperty.Value) -Mode $redactMode }
                }
            }
        }
        foreach ($app in $apps) {
            $argsProperty = $app.PSObject.Properties['args']
            if ($null -eq $argsProperty -or $null -eq $argsProperty.Value) { continue }
            $redactedArgs = New-Object System.Collections.Generic.List[string]
            foreach ($argument in @($argsProperty.Value)) {
                $value = [string]$argument
                if ($value -match '^(?i)https?://') {
                    $redactedArgs.Add((Protect-SRUrl -Url $value -Mode $redactMode))
                } else {
                    $redactedArgs.Add($value)
                }
            }
            $app.args = @($redactedArgs.ToArray())
        }
    }

    $devWorkspaces = @()
    $devCapture = $true
    try {
        $devProperty = $config.PSObject.Properties['captureDevWorkspaces']
        if ($null -ne $devProperty) { $devCapture = [bool]$devProperty.Value }
    } catch { }
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    if ($devCapture) { $devWorkspaces = @(Get-SRDevWorkspaces) }
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds

    # Virtual desktops (best-effort, documented IVirtualDesktopManager): each
    # captured app remembers the desktop its window lived on.
    $restoreDesktops = $true
    try {
        $desktopsProperty = $config.PSObject.Properties['restoreVirtualDesktops']
        if ($null -ne $desktopsProperty) { $restoreDesktops = [bool]$desktopsProperty.Value }
    } catch { }
    if ($restoreDesktops -and (Get-SRVirtualDesktopHelper)) {
        foreach ($app in $apps) {
            Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
            $matchName = ([string]$app.name).ToLowerInvariant()
            $best = $null
            foreach ($window in $windows) {
                if (([string]$window.ProcessName).ToLowerInvariant() -ne $matchName) { continue }
                if ([bool]$window.Minimized) { continue }
                $best = $window
                break
            }
            if ($null -eq $best) {
                foreach ($window in $windows) {
                    if (([string]$window.ProcessName).ToLowerInvariant() -eq $matchName) { $best = $window; break }
                }
            }
            if ($null -ne $best) {
                $desktopId = Get-SRWindowDesktopId -WindowHandle ([IntPtr][int64]$best.Handle)
                if (-not [string]::IsNullOrWhiteSpace($desktopId)) {
                    $app | Add-Member -NotePropertyName desktopId -NotePropertyValue $desktopId -Force
                }
            }
        }
    }

    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    # Remote sessions: open PuTTY sessions and Remote Desktop targets.
    $remote = @(Get-SRRemoteSessions -Windows $windows)
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds

    # Monitor layout at capture time, so restore can map windows from
    # monitors that no longer exist instead of only clamping them.
    $monitors = @(Get-SRMonitors)
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    # Machine facts (OS build, DPI scale, display sizes) so a restore opened on
    # another PC can say what differs. Best effort: never fail a snapshot.
    $systemProfile = $null
    try { $systemProfile = Get-SRSystemProfile } catch { }
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds

    # Kept for the thumbnail pass in Save-SRSnapshot; never serialized.
    $script:SRLastWindows = $windows

    $snapshot = [pscustomobject]@{
        schemaVersion = 1
        provenance    = [pscustomobject]@{
            format         = 1
            installationId = (Get-SRInstallationId)
        }
        capturedAt    = $now.ToString('o')
        capturedAtUtc = $now.ToUniversalTime().ToString('o')
        logonTime     = $logonTime.ToString('o')
        user          = [string]$env:USERNAME
        domain        = [string]$env:USERDOMAIN
        machine       = [string]$env:COMPUTERNAME
        sessionId     = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
        apps          = $apps
        explorer      = $folders
        browsers      = $browsers
        devWorkspaces = $devWorkspaces
        remote        = $remote
        monitors      = $monitors
        system        = $systemProfile
        stats         = [pscustomobject]@{
            windows  = $windows.Count
            apps     = $apps.Count
            folders  = $folders.Count
            browsers = $browsers.Count
            tabs     = $tabCount
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($Reason)) {
        $snapshot | Add-Member -NotePropertyName reason -NotePropertyValue ([string]$Reason).Trim().ToLowerInvariant() -Force
    }
    $snapshot | Add-Member -NotePropertyName stateHash -NotePropertyValue (Get-SRSnapshotStateHash -Snapshot $snapshot) -Force
    Assert-SRSnapshotBudget -Clock $captureClock -BudgetMilliseconds $BudgetMilliseconds
    return $snapshot
}

function Get-SRTieredRetention {
    # Decides which snapshot names survive retention, in tiers. Pure: takes
    # file-like records (Name + LastWriteTime) and returns a keep-set, so the
    # policy is unit-testable without a filesystem.
    #
    # A flat keep-count is the weakest link in the pipeline: 48 files at a
    # 3-minute interval cover only ~2.4 hours, so a crash the morning after a
    # late night has nothing to restore. Tiering keeps the same recent depth
    # and then thins history instead of deleting it:
    #
    #   recent   newest KeepRecent files, untouched (the crash window)
    #   hourly   newest snapshot per clock hour for the last HourlyDays days
    #   daily    newest snapshot per calendar day for the last DailyDays days
    #
    # Files older than every tier are removed. Pinned snapshots never reach
    # this function - the caller holds them out.
    param(
        [object[]]$Files = @(),
        [int]$KeepRecent = 48,
        [int]$HourlyDays = 7,
        [int]$DailyDays = 30,
        [datetime]$Now = (Get-Date)
    )
    $keep = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $ordered = @(@($Files) | Where-Object { $null -ne $_ } | Sort-Object -Property LastWriteTime -Descending)
    if (@($ordered).Count -eq 0) { return [pscustomobject]@{ Keep = $keep } }

    # Tier 1: the recent window, by count so a burst of activity never
    # shrinks the crash window below the configured depth.
    $recentCount = [Math]::Max(1, $KeepRecent)
    for ($i = 0; $i -lt @($ordered).Count -and $i -lt $recentCount; $i++) {
        [void]$keep.Add([string]$ordered[$i].Name)
    }

    $older = @($ordered | Select-Object -Skip $recentCount)
    if ($older.Count -eq 0) { return [pscustomobject]@{ Keep = $keep } }

    # Tier 2: hourly. Newest snapshot per clock-hour inside the window. The
    # hours the recent window already represents are seeded so the tier never
    # adds a second representative for an hour the recent set covers.
    $hourlyCut = if ($HourlyDays -gt 0) { $Now.AddDays(-1 * $HourlyDays) } else { $null }
    $dailyCut = if ($DailyDays -gt 0) { $Now.AddDays(-1 * $DailyDays) } else { $null }

    $remaining = New-Object System.Collections.Generic.List[object]
    if ($null -ne $hourlyCut) {
        $seenHours = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($file in $ordered) {
            if (-not $keep.Contains([string]$file.Name)) { continue }
            [void]$seenHours.Add($file.LastWriteTime.ToString('yyyyMMdd-HH', [System.Globalization.CultureInfo]::InvariantCulture))
        }
        foreach ($file in $ordered) {
            if ($keep.Contains([string]$file.Name)) { continue }
            if ($file.LastWriteTime -lt $hourlyCut) { $remaining.Add($file); continue }
            $hourKey = $file.LastWriteTime.ToString('yyyyMMdd-HH', [System.Globalization.CultureInfo]::InvariantCulture)
            if ($seenHours.Add($hourKey)) { [void]$keep.Add([string]$file.Name) }
        }
    } else {
        foreach ($file in $ordered) { if (-not $keep.Contains([string]$file.Name)) { $remaining.Add($file) } }
    }

    # Tier 3: daily. Newest snapshot per calendar day inside the window.
    if ($null -ne $dailyCut -and $remaining.Count -gt 0) {
        $seenDays = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($file in @($remaining.ToArray() | Sort-Object -Property LastWriteTime -Descending)) {
            if ($file.LastWriteTime -lt $dailyCut) { continue }
            $dayKey = $file.LastWriteTime.ToString('yyyyMMdd', [System.Globalization.CultureInfo]::InvariantCulture)
            if ($seenDays.Add($dayKey)) { [void]$keep.Add([string]$file.Name) }
        }
    }

    return [pscustomobject]@{ Keep = $keep }
}

function Remove-OldSRSnapshots {
    param(
        [int]$Keep = 48,
        [int]$MaxAgeDays = 0,
        [string[]]$Pinned = @(),
        # Tiered retention keeps hourly and daily representatives beyond the
        # recent window instead of deleting everything older than it.
        [bool]$Tiered = $false,
        [int]$HourlyDays = 7,
        [int]$DailyDays = 30
    )
    if ($Keep -lt 1) { $Keep = 1 }

    # Pinned snapshots are never deleted by retention, and they do not
    # consume the keep-count budget.
    $pinnedNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in @($Pinned)) {
        if (-not [string]::IsNullOrWhiteSpace([string]$name)) { [void]$pinnedNames.Add([string]$name) }
    }

    $files = @(Get-ChildItem -LiteralPath $script:SRSnapshotDir -Filter 'session-*.json*' -File -ErrorAction SilentlyContinue |
        Sort-Object -Property LastWriteTime -Descending)

    if ($MaxAgeDays -gt 0) {
        $cutoff = (Get-Date).AddDays(-1 * [Math]::Abs($MaxAgeDays))
        foreach ($file in $files) {
            if ($pinnedNames.Contains($file.Name)) { continue }
            if ($file.LastWriteTime -lt $cutoff) {
                Remove-SRSnapshotAndThumbnails -File $file
            }
        }
        $files = @(Get-ChildItem -LiteralPath $script:SRSnapshotDir -Filter 'session-*.json*' -File -ErrorAction SilentlyContinue |
            Sort-Object -Property LastWriteTime -Descending)
    }

    $removable = @($files | Where-Object { -not $pinnedNames.Contains($_.Name) })

    if ($Tiered) {
        $plan = Get-SRTieredRetention -Files $removable -KeepRecent $Keep -HourlyDays $HourlyDays -DailyDays $DailyDays
        foreach ($file in $removable) {
            if (-not $plan.Keep.Contains($file.Name)) {
                Remove-SRSnapshotAndThumbnails -File $file
            }
        }
        return
    }

    if ($removable.Count -le $Keep) { return }
    foreach ($file in $removable[$Keep..($removable.Count - 1)]) {
        Remove-SRSnapshotAndThumbnails -File $file
    }
}

function Remove-SRSnapshotAndThumbnails {
    # Deletes a snapshot file and its thumbnail folder together. Without this,
    # retention emptied the JSON directory while the thumbs tree kept growing.
    param([Parameter(Mandatory = $true)]$File)
    try {
        Remove-Item -LiteralPath $File.FullName -Force -ErrorAction Stop
    } catch { }
    try {
        $thumbName = [System.IO.Path]::GetFileName($File.Name) -replace '^session-', ''
        $thumbName = $thumbName -replace '\.json(\.gz)?$', ''
        if (-not [string]::IsNullOrWhiteSpace($thumbName)) {
            Remove-SRThumbnails -SnapshotName $thumbName
        }
    } catch { }
}

function Get-SRIdleSeconds {
    # Minutes since the last keyboard/mouse input, via GetLastInputInfo.
    try {
        if ($null -eq $script:SRGetIdleSeconds) {
            $source = @'
using System;
using System.Runtime.InteropServices;
public static class SRIdleInput {
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    public static double GetIdleSeconds() {
        LASTINPUTINFO info = new LASTINPUTINFO();
        info.cbSize = (uint)Marshal.SizeOf(info);
        if (!GetLastInputInfo(ref info)) { return -1; }
        uint tick = (uint)Environment.TickCount;
        uint elapsed = tick - info.dwTime;
        return elapsed / 1000.0;
    }
}
'@
            Add-Type -TypeDefinition $source -ErrorAction Stop
        }
        return [SRIdleInput]::GetIdleSeconds()
    } catch { return -1 }
}
$script:SRGetIdleSeconds = $null

function Test-SRFullscreenActive {
    # True when the foreground window covers a full screen (games, video).
    try {
        if ($null -eq $script:SRScreens) {
            Add-Type -AssemblyName System.Windows.Forms
            $script:SRScreens = @([System.Windows.Forms.Screen]::AllScreens)
        }
        $source = @'
using System;
using System.Runtime.InteropServices;
public static class SRForeground {
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    public static bool IsFullscreen(int screenWidth, int screenHeight) {
        IntPtr handle = GetForegroundWindow();
        if (handle == IntPtr.Zero) { return false; }
        // Skip maximized desktop windows: they are common and harmless.
        const int GWL_STYLE = -16;
        const int WS_CAPTION = 0x00C00000;
        int style = GetWindowLong(handle, GWL_STYLE);
        if ((style & WS_CAPTION) != 0) { return false; }
        RECT rect;
        if (!GetWindowRect(handle, out rect)) { return false; }
        return (rect.Right - rect.Left) >= screenWidth && (rect.Bottom - rect.Top) >= screenHeight;
    }
}
'@
        if ($null -eq $script:SRForegroundChecked) {
            Add-Type -TypeDefinition $source -ErrorAction Stop
            $script:SRForegroundChecked = $true
        }
        foreach ($screen in $script:SRScreens) {
            $bounds = $screen.Bounds
            if ([SRForeground]::IsFullscreen($bounds.Width, $bounds.Height)) { return $true }
        }
        return $false
    } catch { return $false }
}
$script:SRScreens = $null
$script:SRForegroundChecked = $null

function Test-SRLowBattery {
    # Pure decision core for the battery guard, so the policy is testable
    # without a battery. Only a machine that is clearly on battery, with a
    # readable charge at or below the threshold, counts as low. An unknown
    # reading (desktops, some VMs) never pauses anything.
    param(
        [bool]$OnBattery,
        [int]$BatteryPercent,
        [int]$ThresholdPercent
    )
    if (-not $OnBattery) { return $false }
    if ($ThresholdPercent -le 0) { return $false }
    if ($BatteryPercent -lt 0 -or $BatteryPercent -gt 100) { return $false }
    return ($BatteryPercent -le $ThresholdPercent)
}

function Test-SRLowDiskSpace {
    # Pure decision core for the disk guard. A minimum of 0 (or below) turns
    # the guard off; an unknown reading (-1) never pauses anything.
    param(
        [int64]$FreeSpaceMB,
        [int]$MinimumMB
    )
    if ($MinimumMB -le 0) { return $false }
    if ($FreeSpaceMB -lt 0) { return $false }
    return ($FreeSpaceMB -lt $MinimumMB)
}

function Get-SRFreeDiskSpaceMB {
    # Free space, in megabytes, on the drive that holds the snapshots.
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        $full = [System.IO.Path]::GetFullPath($Path)
        $root = [System.IO.Path]::GetPathRoot($full)
        if ([string]::IsNullOrWhiteSpace($root)) { return $null }
        $drive = New-Object System.IO.DriveInfo($root)
        if (-not $drive.IsReady) { return $null }
        return [int64]($drive.AvailableFreeSpace / 1MB)
    } catch {
        return $null
    }
}

function Test-SRAutoSnapshotBlocked {
    # Resource guards for automatic snapshots, in the same spirit as the idle
    # and fullscreen pauses: protect the machine rather than capture over it.
    # Manual captures (tray, hotkey) run regardless.
    #
    #   Low battery: on battery power at or below lowBatteryPercent, stop
    #                writing until the machine is plugged in. A crash on a
    #                dying battery is still covered by the suspend checkpoint.
    #   Low disk:    less than minFreeDiskSpaceMB free on the snapshot drive,
    #                so capture can never be the thing that fills the disk.
    # Returns '' when nothing blocks, otherwise a human-readable reason.
    param([Parameter(Mandatory = $true)][object]$Config)

    # Battery guard.
    $pauseOnBattery = $true
    try {
        $property = $Config.PSObject.Properties['pauseOnLowBattery']
        if ($null -ne $property) { $pauseOnBattery = [bool]$property.Value }
    } catch { }
    if ($pauseOnBattery) {
        $threshold = 20
        try {
            $property = $Config.PSObject.Properties['lowBatteryPercent']
            if ($null -ne $property) { $threshold = [int]$property.Value }
        } catch { }
        $status = $null
        try {
            Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
            $status = [System.Windows.Forms.SystemInformation]::PowerStatus
        } catch { }
        if ($null -ne $status) {
            $onBattery = ($status.PowerLineStatus -eq [System.Windows.Forms.PowerLineStatus]::Offline)
            $charge = [int]$status.BatteryChargeStatus
            # 128 = NoSystemBattery, 255 = Unknown. Neither is "on battery".
            $hasBattery = (($charge -band 128) -eq 0) -and ($charge -ne 255)
            $percent = -1
            try {
                $fraction = [double]$status.BatteryLifePercent
                if ($fraction -ge 0 -and $fraction -le 1) { $percent = [int][Math]::Round($fraction * 100) }
            } catch { }
            if ($onBattery -and $hasBattery -and (Test-SRLowBattery -OnBattery $onBattery -BatteryPercent $percent -ThresholdPercent $threshold)) {
                return ('battery is low ({0}%)' -f $percent)
            }
        }
    }

    # Disk guard.
    $minimumMB = 200
    try {
        $property = $Config.PSObject.Properties['minFreeDiskSpaceMB']
        if ($null -ne $property) { $minimumMB = [int]$property.Value }
    } catch { }
    if ($minimumMB -gt 0) {
        $freeMB = Get-SRFreeDiskSpaceMB -Path $script:SRSnapshotDir
        if ($null -ne $freeMB -and (Test-SRLowDiskSpace -FreeSpaceMB $freeMB -MinimumMB $minimumMB)) {
            return ('the snapshot drive is low on space ({0:N0} MB free)' -f $freeMB)
        }
    }

    return ''
}

function Save-SRSnapshot {
    param(
        [switch]$Force,
        [string]$Reason = '',
        [switch]$Shutdown
    )
    # A final checkpoint has no retry window or optional post-save work.
    if ($Shutdown) {
        $Force = $true
        if ([string]::IsNullOrWhiteSpace($Reason)) { $Reason = 'session-ending' }
    }
    $config = Get-SRConfig
    if (-not (Test-Path -LiteralPath $script:SRSnapshotDir)) {
        New-Item -ItemType Directory -Path $script:SRSnapshotDir -Force | Out-Null
    }

    # Pause must mean pause for every automatic driver, including the
    # scheduled task, which runs in its own process. A forced manual capture
    # is an explicit request and still runs; a paused user gets no shutdown
    # snapshot either.
    $pause = Get-SRSnapshotPause
    if ($pause.Paused -and ($Shutdown -or -not $Force)) {
        Write-SRLog -Level DEBUG -Message 'Skipped snapshot: snapshots are paused.'
        return $null
    }

    # Smart capture: skip pointless or intrusive snapshots. Manual captures
    # (from the tray or the hotkey) always run.
    if (-not $Force) {
        $idleMinutes = 0
        try { $idleMinutes = [int]$config.pauseWhenIdleMinutes } catch { $idleMinutes = 0 }
        if ($idleMinutes -gt 0) {
            $idle = Get-SRIdleSeconds
            if ($idle -ge 0 -and $idle -ge ($idleMinutes * 60)) {
                Write-SRLog -Level DEBUG -Message ("Skipped snapshot: idle for {0:N0} minutes." -f ($idle / 60))
                return $null
            }
        }
        $pauseFullscreen = $true
        try { $pauseFullscreen = [bool]$config.pauseOnFullscreen } catch { }
        if ($pauseFullscreen -and (Test-SRFullscreenActive)) {
            Write-SRLog -Level DEBUG -Message 'Skipped snapshot: a fullscreen app is in front.'
            return $null
        }
        $resourceReason = Test-SRAutoSnapshotBlocked -Config $config
        if (-not [string]::IsNullOrEmpty($resourceReason)) {
            Write-SRLog -Level DEBUG -Message ('Skipped snapshot: {0}.' -f $resourceReason)
            return $null
        }
    }

    $lockPath = Join-Path $script:SRSnapshotDir '.save.lock'
    $lock = $null
    $lockAttempts = 10
    if ($Shutdown) { $lockAttempts = 1 }
    for ($attempt = 0; $attempt -lt $lockAttempts; $attempt++) {
        try {
            $lock = [System.IO.File]::Open($lockPath, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
            break
        } catch {
            if (-not $Shutdown) { Start-Sleep -Milliseconds 150 }
        }
    }
    if ($null -eq $lock) {
        Write-SRLog -Level WARN -Message 'Skipped snapshot because another snapshot is still running.'
        return $null
    }

    try {
        if ($Shutdown) { Start-SRShutdownAttempt }
        if ($Shutdown) {
            $snapshot = New-SRSnapshot -Reason $Reason -BudgetMilliseconds 2000
        } else {
            $snapshot = New-SRSnapshot -Reason $Reason
        }
        $captured = [DateTimeOffset]::Parse([string]$snapshot.capturedAt, [System.Globalization.CultureInfo]::InvariantCulture)

        # Change detection: when nothing relevant changed since the newest
        # snapshot, skip writing a new file. Manual captures always write.
        if (-not $Force) {
            try {
                $newest = @(Get-SRSnapshotFiles)
                if ($newest.Count -gt 0) {
                    $previous = Read-SRSnapshotFile -Path $newest[0].FullName
                    $previousHash = [string]$previous.stateHash
                    if (-not [string]::IsNullOrWhiteSpace($previousHash) -and $previousHash -eq [string]$snapshot.stateHash) {
                        Write-SRLog -Level DEBUG -Message 'Skipped snapshot: nothing changed since the last one.'
                        return $null
                    }
                }
            } catch { }
        }

        $compress = $false
        try {
            $compressProperty = $config.PSObject.Properties['compressSnapshots']
            if ($null -ne $compressProperty) { $compress = [bool]$compressProperty.Value }
        } catch { }

        # Thumbnails are opt-in: nothing is rendered unless the user asked,
        # and only entries that survived the exclusion rules get a picture.
        $captureThumbs = $false
        try {
            $thumbsProperty = $config.PSObject.Properties['captureThumbnails']
            if ($null -ne $thumbsProperty) { $captureThumbs = [bool]$thumbsProperty.Value }
        } catch { }
        if ($captureThumbs -and -not $Shutdown) {
            try {
                $thumbName = $captured.ToString('yyyyMMdd-HHmmss-fff', [System.Globalization.CultureInfo]::InvariantCulture)
                [void](New-SRThumbnailSet -Snapshot $snapshot -Windows @($script:SRLastWindows) -Name $thumbName)
            } catch { Write-SRLog -Level DEBUG -Message ("Thumbnails failed: {0}" -f $_.Exception.Message) }
        }

        $encrypt = $false
        try {
            $encryptProperty = $config.PSObject.Properties['encryptSnapshots']
            if ($null -ne $encryptProperty) { $encrypt = [bool]$encryptProperty.Value }
        } catch { }

        $fileName = 'session-{0}.json{1}' -f $captured.ToString('yyyyMMdd-HHmmss-fff', [System.Globalization.CultureInfo]::InvariantCulture), $(if ($compress -and -not $encrypt) { '.gz' } else { '' })
        $path = Join-Path $script:SRSnapshotDir $fileName
        $json = $snapshot | ConvertTo-Json -Depth 12
        # Payload pipeline: JSON text -> (optional gzip) -> (optional DPAPI).
        # Encryption wraps compression because encrypted bytes do not compress.
        $payload = [System.Text.Encoding]::UTF8.GetBytes($json)
        if ($compress) {
            $plainStream = New-Object System.IO.MemoryStream (,$payload)
            $packed = New-Object System.IO.MemoryStream
            $gzipPlain = $null
            try {
                $gzipPlain = New-Object System.IO.Compression.GZipStream($packed, [System.IO.Compression.CompressionLevel]::Optimal, $true)
                $plainStream.CopyTo($gzipPlain)
            } finally {
                if ($null -ne $gzipPlain) { $gzipPlain.Dispose() }
                $plainStream.Dispose()
            }
            $payload = $packed.ToArray()
            $packed.Dispose()
        }
        if ($encrypt) {
            $payload = Protect-SRSnapshotBytes -Bytes $payload
        }
        # Write a hidden temp file first: a suspend or power cut during the
        # write must never leave a half-written snapshot under a real name.
        $tempPath = Join-Path $script:SRSnapshotDir ('.' + $fileName + '.tmp')
        try {
            [System.IO.File]::WriteAllBytes($tempPath, $payload)
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
            [System.IO.File]::Move($tempPath, $path)
        } catch {
            try { Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue } catch { }
            throw
        }
        # Read-back verification: a truncated or unreadable file must be visible
        # in the log instead of silently becoming the newest snapshot. Shutdown
        # captures skip it: Windows may terminate the worker at any moment, and
        # the marker must be completed before anything optional runs.
        if (-not $Shutdown) {
            try {
                $readBack = Get-SRSnapshotVerification -Path $path
                if ([string]$readBack.Status -ne 'verified') {
                    $reason = (@($readBack.Issues) | ForEach-Object { $_.Code + ': ' + $_.Detail }) -join '; '
                    $level = if ([string]$readBack.Status -eq 'corrupt') { 'ERROR' } else { 'WARN' }
                    Write-SRLog -Level $level -Message ("Snapshot read-back verification {0}: {1} ({2})" -f $readBack.Status, $path, $reason)
                }
            } catch {
                Write-SRLog -Level WARN -Message ("Snapshot read-back verification could not run: {0}" -f $_.Exception.Message)
            }
        }
        # Same policy as the cleanup button. Passing the settings here is what
        # actually builds hourly and daily history; before this the automatic
        # path silently used flat count-only retention and deleted it.
        # Retention is post-save housekeeping: if it fails, the snapshot is
        # already safely on disk and must not be reported as a failed capture.
        if (-not $Shutdown) {
            try { [void](Invoke-SRRetention -Config $config) }
            catch { Write-SRLog -Level WARN -Message ("Snapshot saved, but retention failed: {0}" -f $_.Exception.Message) }
        }
        if ($Shutdown) { Complete-SRShutdownAttempt -Path $path }
        Write-SRLog -Message ("Snapshot saved: {0} ({1} apps, {2} folders, {3} browsers, {4} tabs)" -f $path, $snapshot.stats.apps, $snapshot.stats.folders, $snapshot.stats.browsers, $snapshot.stats.tabs)
        try {
            $exportFolder = [string]$config.autoExportFolder
            if (-not $Shutdown -and -not [string]::IsNullOrWhiteSpace($exportFolder)) {
                # Auto-backup: keep the newest snapshots as plain JSON copies
                # so OneDrive/Dropbox-style folders can carry them elsewhere.
                if (-not (Test-Path -LiteralPath $exportFolder)) {
                    New-Item -ItemType Directory -Path $exportFolder -Force | Out-Null
                }
                Copy-Item -LiteralPath $path -Destination (Join-Path $exportFolder (Split-Path -Leaf $path)) -Force
                $exports = @(Get-ChildItem -LiteralPath $exportFolder -Filter 'session-*.json*' -File -ErrorAction SilentlyContinue |
                    Sort-Object -Property LastWriteTime -Descending)
                if ($exports.Count -gt 10) {
                    foreach ($old in ($exports | Select-Object -Skip 10)) {
                        try { Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue } catch { }
                    }
                }
            }
        } catch {
            Write-SRLog -Level WARN -Message ("Auto-backup export failed: {0}" -f $_.Exception.Message)
        }
        return $path
    } catch {
        Write-SRLog -Level ERROR -Message "Snapshot failed: $($_.Exception.Message)"
        throw
    } finally {
        $lock.Dispose()
        try { Remove-Item -LiteralPath $lockPath -Force -ErrorAction SilentlyContinue } catch { }
    }
}

# ---------------------------------------------------------------------------
# Hibernate checkpoint
# ---------------------------------------------------------------------------

function Test-SRHibernateGuardEnabled {
    # The guard is opt-out: older config files do not have the property yet,
    # so a missing value means "on".
    try {
        $config = Get-SRConfig
        $property = $config.PSObject.Properties['hibernateGuard']
        if ($null -ne $property) { return [bool]$property.Value }
    } catch { }
    return $true
}

function Invoke-SRHibernateSuspend {
    # Isolated so the hibernation command can be replaced in tests without
    # ever suspending the machine running them.
    $shutdown = Join-Path $env:SystemRoot 'System32\shutdown.exe'
    if (-not (Test-Path -LiteralPath $shutdown)) { $shutdown = 'shutdown.exe' }
    $process = $null
    try {
        $process = Start-Process -FilePath $shutdown -ArgumentList '/h' -WindowStyle Hidden -PassThru -Wait -ErrorAction Stop
    } catch {
        throw ("Windows could not start the hibernate command: {0}" -f $_.Exception.Message)
    }
    if ($null -ne $process -and $process.ExitCode -ne 0) {
        throw ("Windows rejected the hibernate request (exit code {0}). Hibernation may be disabled in Power Options." -f $process.ExitCode)
    }
}

function Save-SRHibernateSnapshot {
    [CmdletBinding()]
    param([switch]$Force)

    # Automatic suspend handlers respect the setting; explicit user actions
    # pass -Force because they asked for a checkpoint.
    if (-not $Force -and -not (Test-SRHibernateGuardEnabled)) {
        Write-SRLog -Level DEBUG -Message 'Hibernate checkpoint skipped: hibernateGuard is off.'
        return $null
    }

    $path = Save-SRSnapshot -Force -Reason 'hibernate'
    if ([string]::IsNullOrWhiteSpace([string]$path)) {
        Write-SRLog -Level WARN -Message 'Hibernate checkpoint was not saved because another snapshot is running.'
        return $null
    }

    $config = Get-SRConfig
    $keep = 3
    try {
        $keepProperty = $config.PSObject.Properties['keepHibernateCheckpoints']
        if ($null -ne $keepProperty) { $keep = [int]$keepProperty.Value }
    } catch { $keep = 3 }
    if ($keep -lt 1) { $keep = 1 }
    if ($keep -gt 50) { $keep = 50 }

    $name = Split-Path -Leaf $path
    $pins = @($config.pinnedSnapshots | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
    if ($pins -notcontains $name) { $pins = @($pins + $name) }

    # Checkpoints are identified by their snapshot reason, never by the pin
    # list, so a user-pinned normal snapshot is never unpinned by this trim.
    $checkpoints = New-Object System.Collections.Generic.List[string]
    foreach ($file in @(Get-SRSnapshotFiles)) {
        try {
            $candidate = Read-SRSnapshotFile -Path $file.FullName
            $reasonProperty = $candidate.PSObject.Properties['reason']
            if ($null -ne $reasonProperty -and [string]$reasonProperty.Value -eq 'hibernate') {
                $checkpoints.Add($file.Name)
            }
        } catch { }
    }

    $expired = @($checkpoints | Select-Object -Skip $keep)
    if ($expired.Count -gt 0) {
        $pins = @($pins | Where-Object { $expired -notcontains [string]$_ })
    }

    $config.pinnedSnapshots = @($pins)
    Save-SRConfig -Config $config
    Write-SRLog -Message ("Hibernate checkpoint saved: {0} (keeping {1})" -f $path, $keep)
    return $path
}

function Invoke-SRHibernate {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param()

    if (-not $PSCmdlet.ShouldProcess('this PC', 'Save a recovery checkpoint, then hibernate')) {
        return $null
    }

    $path = $null
    try {
        $path = Save-SRHibernateSnapshot -Force
    } catch {
        throw ("Hibernation cancelled; the checkpoint could not be saved: {0}" -f $_.Exception.Message)
    }
    if ([string]::IsNullOrWhiteSpace([string]$path)) {
        throw 'Hibernation cancelled; the checkpoint could not be saved.'
    }

    Write-SRLog -Message ("Hibernate requested after checkpoint: {0}" -f $path)
    Invoke-SRHibernateSuspend
    return $path
}

function Get-SRSnapshots {
    if (-not (Test-Path -LiteralPath $script:SRSnapshotDir)) { return @() }
    $snapshots = New-Object System.Collections.Generic.List[object]
    $files = @(Get-SRSnapshotFiles)
    foreach ($file in $files) {
        try {
            $snapshot = Read-SRSnapshotFile -Path $file.FullName
            $captured = [DateTimeOffset]::Parse([string]$snapshot.capturedAt, [System.Globalization.CultureInfo]::InvariantCulture)
            $snapshots.Add([pscustomobject]@{
                Path       = $file.FullName
                CapturedAt = $captured.LocalDateTime
                SizeBytes  = $file.Length
                Snapshot   = $snapshot
            })
        } catch {
            Write-SRLog -Level WARN -Message "Ignoring unreadable snapshot $($file.FullName): $($_.Exception.Message)"
        }
    }
    # LastWriteTime is only the storage order. Imports and copied files get a
    # fresh write time while keeping their original capturedAt, so the logon
    # prompt and timeline must sort by the moment the desktop was captured.
    return @($snapshots.ToArray() | Sort-Object -Property CapturedAt -Descending)
}

function Get-SRLatestSnapshotBeforeLogon {
    param(
        [DateTime]$LogonTime = (Get-SRLogonTime),
        [int]$MaxAgeHours = 72
    )
    $cutoff = (Get-Date).AddHours(-1 * [Math]::Abs($MaxAgeHours))
    foreach ($entry in @(Get-SRSnapshots)) {
        if ($entry.CapturedAt -ge $LogonTime.AddSeconds(-2)) { continue }
        if ($entry.CapturedAt -lt $cutoff) { continue }
        return $entry
    }
    return $null
}

function Test-SRSnapshotHasContent {
    param([Parameter(Mandatory = $true)]$Snapshot)
    if ($null -eq $Snapshot) { return $false }
    if (@($Snapshot.apps).Count -gt 0) { return $true }
    if (@($Snapshot.explorer).Count -gt 0) { return $true }
    foreach ($browser in @($Snapshot.browsers)) {
        if (@($browser.windows).Count -gt 0) { return $true }
        foreach ($profile in @($browser.profiles)) {
            if (@($profile.tabs).Count -gt 0) { return $true }
        }
    }
    return $false
}

# ---------------------------------------------------------------------------
# Crash detection
# ---------------------------------------------------------------------------

function Test-SRUnexpectedShutdown {
    try {
        $since = (Get-Date).AddDays(-7)
        $crashEvents = New-Object System.Collections.Generic.List[object]
        $crashFilters = @(
            @{ LogName = 'System'; Id = 41; StartTime = $since; ProviderName = 'Microsoft-Windows-Kernel-Power' },
            @{ LogName = 'System'; Id = 6008; StartTime = $since },
            @{ LogName = 'System'; Id = 1001; StartTime = $since; ProviderName = 'Microsoft-Windows-WER-SystemErrorReporting' }
        )
        foreach ($filter in $crashFilters) {
            foreach ($event in @(Get-WinEvent -FilterHashtable $filter -ErrorAction SilentlyContinue)) {
                $crashEvents.Add($event)
            }
        }
        $cleanEvents = @(Get-WinEvent -FilterHashtable @{
            LogName = 'System'
            Id = 1074, 6006
            StartTime = $since
        } -ErrorAction SilentlyContinue)

        $lastCrash = $crashEvents | Sort-Object -Property TimeCreated -Descending | Select-Object -First 1
        $lastClean = $cleanEvents | Sort-Object -Property TimeCreated -Descending | Select-Object -First 1

        if ($null -eq $lastCrash) { return $false }
        if ($null -eq $lastClean) { return $true }
        return ($lastCrash.TimeCreated -gt $lastClean.TimeCreated)
    } catch {
        Write-SRLog -Level WARN -Message "Could not read shutdown events: $($_.Exception.Message)"
        return $null
    }
}

# ---------------------------------------------------------------------------
# Restore
# ---------------------------------------------------------------------------

function Test-SRExeRunning {
    param([Parameter(Mandatory = $true)][string]$ExePath)
    try {
        # Reading Process.Path for every process can block for seconds on
        # protected processes. Filter by process name first; the expensive
        # path check then runs only for the few matching instances.
        $leaf = [System.IO.Path]::GetFileNameWithoutExtension($ExePath)
        if ([string]::IsNullOrWhiteSpace($leaf)) { return $false }
        foreach ($process in @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
            try { $_.ProcessName -ieq $leaf } catch { $false }
        })) {
            try {
                if ($process.Path -and ($process.Path -ieq $ExePath)) { return $true }
            } catch { }
        }
        return $false
    } catch {
        return $false
    }
}

function Merge-SRTabLists {
    param(
        [object[]]$Preferred = @(),
        [object[]]$Fallback = @()
    )
    $result = New-Object System.Collections.Generic.List[object]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($tab in @($Preferred) + @($Fallback)) {
        if ($null -eq $tab) { continue }
        $url = [string]$tab.url
        if (-not (Test-SRRestorableUrl -Url $url)) { continue }
        if ($seen.Add($url)) {
            $result.Add([pscustomobject]@{
                url    = $url
                title  = [string]$tab.title
                pinned = [bool]$tab.pinned
            })
        }
    }
    return $result.ToArray()
}

function Group-SRTabsByWindow {
    param([object[]]$Tabs = @())
    $groups = New-Object System.Collections.Generic.List[object]
    $byWindow = @{}
    foreach ($tab in @($Tabs)) {
        if ($null -eq $tab) { continue }
        $windowId = 0
        try { $windowId = [int]$tab.windowId } catch { $windowId = 0 }
        if (-not $byWindow.ContainsKey($windowId)) {
            $list = New-Object System.Collections.Generic.List[object]
            $byWindow[$windowId] = $list
            $groups.Add($list)
        }
        $byWindow[$windowId].Add($tab)
    }
    return $groups.ToArray()
}

function Get-SRBrowserProfileState {
    param(
        [Parameter(Mandatory = $true)]$Browser,
        # Restore must reopen the tabs captured in the snapshot. The browser's
        # own live session describes the desktop at restore time, so a tab the
        # user just closed would silently come back and every tab opened since
        # the snapshot would be counted as captured. It is only consulted when
        # the snapshot itself holds no tabs.
        [switch]$PreferLiveTabs
    )

    $profiles = New-Object System.Collections.Generic.List[object]
    $profileList = New-Object System.Collections.Generic.List[object]
    foreach ($entry in @($Browser.profiles)) { $profileList.Add($entry) }
    foreach ($profile in $profileList.ToArray()) {
        $current = $null
        # Snapshot fields are read defensively: snapshots written by older
        # releases can miss any of these, and StrictMode turns a bare read
        # into an error that would abort the whole browser restore.
        $profilePath = $null
        $field = $profile.PSObject.Properties['path']
        if ($null -ne $field) { $profilePath = [string]$field.Value }
        $restoreOnStartup = $null
        $field = $profile.PSObject.Properties['restoreOnStartup']
        if ($null -ne $field) { try { $restoreOnStartup = [int]$field.Value } catch { $restoreOnStartup = $null } }
        if ($PreferLiveTabs -and $profilePath -and (Test-Path -LiteralPath $profilePath)) {
            if ($Browser.kind -eq 'chromium') {
                $current = Get-SRChromiumTabs -ProfileDirectory $profilePath
            } elseif ($Browser.kind -eq 'firefox') {
                $current = Get-SRFirefoxTabs -ProfileDirectory $profilePath
            }
        }
        if ($Browser.kind -eq 'chromium' -and $profilePath -and (Test-Path -LiteralPath $profilePath)) {
            $preference = Get-SRChromiumRestoreOnStartup -ProfileDirectory $profilePath
            if ($null -ne $preference) { $restoreOnStartup = $preference }
        } elseif ($Browser.kind -eq 'firefox' -and $profilePath -and (Test-Path -LiteralPath $profilePath)) {
            $preference = Get-SRFirefoxRestoreOnStartup -ProfileDirectory $profilePath
            if ($null -ne $preference) { $restoreOnStartup = $preference }
        }

        $snapshotTabs = New-Object System.Collections.Generic.List[object]
        foreach ($tab in @($profile.tabs)) { $snapshotTabs.Add($tab) }

        $tabs = $snapshotTabs.ToArray()
        $tabsSource = $null
        $field = $profile.PSObject.Properties['tabsSource']
        if ($null -ne $field) { $tabsSource = [string]$field.Value }
        if ($null -ne $current) {
            $liveTabs = New-Object System.Collections.Generic.List[object]
            foreach ($tab in @($current.tabs)) { $liveTabs.Add($tab) }
            if ($liveTabs.Count -gt 0) {
                $tabs = $liveTabs.ToArray()
                $tabsSource = $current.source
            }
        }

        $profiles.Add([pscustomobject]@{
            directory        = [string]$profile.directory
            displayName      = [string]$profile.displayName
            path             = [string]$profilePath
            restoreOnStartup = $restoreOnStartup
            tabs             = $tabs
            tabsSource       = $tabsSource
            snapshotTabs     = $snapshotTabs.ToArray()
        })
    }
    return $profiles.ToArray()
}

function Restore-SRBrowser {
    param(
        [Parameter(Mandatory = $true)]$Browser,
        [ValidateSet('Smart', 'Captured', 'Native', 'None')][string]$TabMode = 'Smart',
        [switch]$Force
    )
    $results = New-Object System.Collections.Generic.List[object]
    if ($TabMode -eq 'None') { return $results.ToArray() }

    $dedupeTabs = $true
    try {
        $dedupeProperty = (Get-SRConfig).PSObject.Properties['deduplicateTabs']
        if ($null -ne $dedupeProperty) { $dedupeTabs = [bool]$dedupeProperty.Value }
    } catch { }

    $exe = [string]$Browser.exe
    if ([string]::IsNullOrWhiteSpace($exe) -or -not (Test-Path -LiteralPath $exe)) {
        $results.Add([pscustomobject]@{ Started = $false; Message = "Browser executable not found: $($Browser.name)" })
        return $results.ToArray()
    }

    $isRunning = Test-SRExeRunning -ExePath $exe
    # Snapshot tabs are the source of truth for a restore. If the browser is
    # still running, its live session only describes the desktop as it is now:
    # tabs the user closed after the snapshot are gone from it and tabs opened
    # since would be counted as restored. Read the live session only when the
    # snapshot itself has no tabs, so the snapshot is never silently replaced
    # by the current window.
    $capturedCount = 0
    foreach ($profile in @($Browser.profiles)) { $capturedCount += @($profile.tabs).Count }
    $profiles = @(Get-SRBrowserProfileState -Browser $Browser -PreferLiveTabs:($capturedCount -eq 0))

    # When the browser is already up, its live session is the "already open"
    # list. That is the crash case: the browser restores its own tabs on
    # launch, then Session Recovery reopens the same set on top and every page
    # appears twice. Only the tabs that are genuinely missing get reopened.
    $liveTabs = New-Object System.Collections.Generic.List[object]
    if ($isRunning) {
        foreach ($profile in @($Browser.profiles)) {
            if (-not $profile.path -or -not (Test-Path -LiteralPath $profile.path)) { continue }
            $live = $null
            try {
                if ($Browser.kind -eq 'chromium') {
                    $live = Get-SRChromiumSessionTabs -ProfileDirectory $profile.path
                } elseif ($Browser.kind -eq 'firefox') {
                    $live = Get-SRFirefoxTabs -ProfileDirectory $profile.path
                }
            } catch {
                Write-SRLog -Level DEBUG -Message ("Could not read the live session for {0}: {1}" -f $profile.path, $_.Exception.Message)
            }
            if ($null -eq $live) { continue }
            foreach ($tab in @($live.tabs)) { $liveTabs.Add($tab) }
        }
    }
    $liveTabsRead = ($liveTabs.Count -gt 0)

    if ($Browser.kind -eq 'firefox') {
        $profile = $profiles | Select-Object -First 1
        $tabs = @()
        if ($null -ne $profile) { $tabs = @($profile.tabs) }

        $preference = $null
        if ($null -ne $profile) { $preference = $profile.restoreOnStartup }
        $nativePreferred = ($preference -eq 3)

        # Tabs already on screen are never reopened.
        if ($liveTabsRead) { $tabs = @(Select-SRMissingTabs -Captured $tabs -Live $liveTabs.ToArray()) }
        # The capture keeps every copy of a tab on purpose, but restoring three
        # copies of the same page helps no one. One per URL, unless disabled.
        if ($dedupeTabs) { $tabs = @(Select-SRMissingTabs -Captured $tabs -Live @()) }
        if ($isRunning -and $liveTabsRead -and $tabs.Count -eq 0) {
            $results.Add([pscustomobject]@{ Started = $false; Message = 'Firefox: every captured tab is already open.' })
            return $results.ToArray()
        }

        $action = $TabMode
        if ($action -eq 'Smart') {
            # Captured tabs stay the source of truth in Smart mode: the browser's
            # own restore would reopen its latest session, which is not
            # necessarily the snapshot the user picked.
            if ($tabs.Count -gt 0) { $action = 'Captured' }
            else { $action = 'Native' }
        } elseif ($action -eq 'Captured' -and $tabs.Count -eq 0) {
            $action = 'Native'
        }

        if ($action -eq 'Native') {
            if ($isRunning) {
                $results.Add([pscustomobject]@{ Started = $false; Message = "Firefox is already running; skipped native session restore." })
                return $results.ToArray()
            }
            try {
                $args = if ($nativePreferred) { @() } else { @('-restore') }
                [void](Start-SRDetached -FilePath $exe -Arguments $args)
                $results.Add([pscustomobject]@{ Started = $true; Message = 'Firefox: asked to restore the previous session.' })
            } catch {
                $results.Add([pscustomobject]@{ Started = $false; Message = "Firefox restore failed: $($_.Exception.Message)" })
            }
            return $results.ToArray()
        }

        # Captured tabs: keep each captured browser window together.
        $opened = 0
        $windowCount = 0
        foreach ($group in @(Group-SRTabsByWindow -Tabs $tabs)) {
            $first = $true
            $windowCount++
            foreach ($tab in $group) {
                if (-not (Test-SRRestorableUrl -Url $tab.url)) { continue }
                try {
                    if ($first) {
                        [void](Start-SRDetached -FilePath $exe -Arguments @('-new-window', $tab.url))
                        $first = $false
                        Start-Sleep -Milliseconds 600
                    } else {
                        [void](Start-SRDetached -FilePath $exe -Arguments @('-new-tab', $tab.url))
                        Start-Sleep -Milliseconds 120
                    }
                    $opened++
                } catch {
                    Write-SRLog -Level WARN -Message "Could not reopen Firefox tab $($tab.url): $($_.Exception.Message)"
                }
            }
        }
        if ($opened -eq 0) {
            try {
                [void](Start-SRDetached -FilePath $exe)
                $results.Add([pscustomobject]@{ Started = $true; Message = 'Firefox: started with no recoverable URLs.' })
            } catch {
                $results.Add([pscustomobject]@{ Started = $false; Message = "Firefox start failed: $($_.Exception.Message)" })
            }
        } else {
            $results.Add([pscustomobject]@{ Started = $true; Message = "Firefox: reopened $opened captured tab(s) in $windowCount window(s)." })
        }
        return $results.ToArray()
    }

    # Chromium-family browsers. Restore each profile separately so multiple
    # profiles and their tab lists stay together.
    $multipleProfiles = ($profiles.Count -gt 1)
    foreach ($profile in $profiles) {
        $tabs = @($profile.tabs | Where-Object { Test-SRRestorableUrl -Url $_.url })
        $nativePreferred = ($profile.restoreOnStartup -eq 1)

        # Tabs the browser already shows are never reopened. Without this a
        # crash restore doubles every tab: Chromium restores its own session on
        # launch, then this loop put the same URLs on top again.
        if ($liveTabsRead) { $tabs = @(Select-SRMissingTabs -Captured $tabs -Live $liveTabs.ToArray()) }
        # The capture keeps every copy of a tab on purpose, but restoring three
        # copies of the same page helps no one. One per URL, unless disabled.
        if ($dedupeTabs) { $tabs = @(Select-SRMissingTabs -Captured $tabs -Live @()) }

        if ($isRunning -and $liveTabsRead -and $tabs.Count -eq 0) {
            $results.Add([pscustomobject]@{ Started = $false; Message = ("{0}: every captured tab is already open in profile '{1}'." -f $Browser.name, $profile.displayName) })
            continue
        }

        $action = $TabMode
        if ($action -eq 'Smart') {
            # Captured tabs stay the source of truth in Smart mode: the
            # browser's own restore would reopen its latest session, which is
            # not necessarily the snapshot the user picked. Duplicates are
            # handled by the diff above instead of by switching modes.
            if ($tabs.Count -gt 0) { $action = 'Captured' }
            else { $action = 'Native' }
        } elseif ($action -eq 'Captured' -and $tabs.Count -eq 0) {
            $action = 'Native'
        }

        if ($action -eq 'Native') {
            if ($isRunning -and -not $Force) {
                $results.Add([pscustomobject]@{ Started = $false; Message = "$($Browser.name) is already running; skipped native restore for profile '$($profile.displayName)'." })
                continue
            }
            $args = New-Object System.Collections.Generic.List[string]
            if ($multipleProfiles -or $profile.directory -ne 'Default') {
                $args.Add(('--profile-directory={0}' -f $profile.directory))
            }
            if (-not $nativePreferred) { $args.Add('--restore-last-session') }
            try {
                [void](Start-SRDetached -FilePath $exe -Arguments $args.ToArray())
                $results.Add([pscustomobject]@{ Started = $true; Message = "$($Browser.name): asked to restore profile '$($profile.displayName)'." })
            } catch {
                $results.Add([pscustomobject]@{ Started = $false; Message = "$($Browser.name) restore failed: $($_.Exception.Message)" })
            }
            continue
        }

        # Captured tabs. Keep each captured browser window together, then
        # chunk long windows so the command line stays below the Windows limit.
        $profileArgs = @()
        if ($multipleProfiles -or $profile.directory -ne 'Default') {
            $profileArgs = @(('--profile-directory={0}' -f $profile.directory))
        }

        $opened = 0
        $windowCount = 0
        foreach ($group in @(Group-SRTabsByWindow -Tabs $tabs)) {
            $chunk = New-Object System.Collections.Generic.List[string]
            $chunkLength = 0
            $chunks = New-Object System.Collections.Generic.List[object]
            foreach ($tab in $group) {
                $url = [string]$tab.url
                if ([string]::IsNullOrWhiteSpace($url)) { continue }
                if ($url.Length -gt 8000) { continue }
                if ($chunk.Count -ge 40 -or ($chunkLength + $url.Length + 4) -gt 12000) {
                    $chunks.Add($chunk.ToArray())
                    $chunk.Clear()
                    $chunkLength = 0
                }
                $chunk.Add($url)
                $chunkLength += $url.Length + 4
            }
            if ($chunk.Count -gt 0) { $chunks.Add($chunk.ToArray()) }

            foreach ($urls in $chunks) {
                $args = New-Object System.Collections.Generic.List[string]
                foreach ($argument in $profileArgs) { $args.Add($argument) }
                $args.Add('--new-window')
                foreach ($url in $urls) { $args.Add($url) }
                try {
                    [void](Start-SRDetached -FilePath $exe -Arguments $args.ToArray())
                    $opened += $urls.Count
                    $windowCount++
                    Start-Sleep -Milliseconds 250
                } catch {
                    Write-SRLog -Level WARN -Message "Could not reopen tabs in $($Browser.name): $($_.Exception.Message)"
                }
            }
        }
        if ($opened -gt 0) {
            $results.Add([pscustomobject]@{ Started = $true; Message = "$($Browser.name): reopened $opened captured tab(s) in $windowCount window(s) for profile '$($profile.displayName)'." })
        } else {
            $results.Add([pscustomobject]@{ Started = $false; Message = "$($Browser.name): could not reopen captured tabs." })
        }
    }

    return $results.ToArray()
}

function Wait-SRRestoreVerification {
    # Confirms that the processes a restore asked Windows to start are really
    # present. Folders, tabs and documents are reported as launched by their
    # own results; this function only claims process presence.
    param(
        [Parameter(Mandatory = $true)]$Plan,
        [object[]]$Results = @(),
        [int]$TimeoutSeconds = 12,
        [scriptblock]$RunningCheck = $null,
        [scriptblock]$Progress = $null
    )
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $appMap = @{}
    foreach ($app in @($Plan.apps)) {
        if ($null -eq $app) { continue }
        $name = [string]$app.name
        if ([string]::IsNullOrWhiteSpace($name)) { $name = Split-Path -Leaf ([string]$app.exe) }
        $appMap[$name.ToLowerInvariant()] = $app
    }
    $browserMap = @{}
    foreach ($browser in @($Plan.browsers)) {
        if ($null -eq $browser) { continue }
        $browserMap[([string]$browser.name).ToLowerInvariant()] = $browser
    }

    $targets = New-Object System.Collections.Generic.List[object]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($result in @($Results)) {
        if ($null -eq $result) { continue }
        $disposition = ''
        $property = $result.PSObject.Properties['Disposition']
        if ($null -ne $property) { $disposition = [string]$property.Value }
        $target = ''
        try { $target = [string]$result.Target } catch { }
        $exe = ''
        $key = $target.ToLowerInvariant()
        if ($appMap.ContainsKey($key)) { $exe = [string]$appMap[$key].exe }
        elseif ($browserMap.ContainsKey($key)) { $exe = [string]$browserMap[$key].exe }
        if ([string]::IsNullOrWhiteSpace($disposition)) {
            if ([bool]$result.Started) {
                $disposition = 'started'
            } elseif (-not [string]::IsNullOrWhiteSpace($exe) -and (Test-SRExeRunning -ExePath $exe)) {
                $disposition = 'already-running'
            } else {
                $disposition = 'skipped'
            }
        }
        if ($disposition -ne 'started' -and $disposition -ne 'already-running') { continue }
        if ([string]::IsNullOrWhiteSpace($exe)) { continue }
        if (-not $seen.Add($exe)) { continue }
        $targets.Add([pscustomobject]@{ Name = $target; Exe = $exe })
    }

    $expected = $targets.Count
    if ($expected -eq 0) {
        return [pscustomobject]@{
            Expected = 0
            Verified = 0
            Missing = @()
            VerifiedAt = (Get-Date).ToString('o')
            DurationMs = [int]$clock.ElapsedMilliseconds
            Status = 'no-targets'
        }
    }

    $verified = 0
    $missing = @()
    $checkFailed = $false
    $deadline = (Get-Date).AddSeconds([Math]::Max(0, $TimeoutSeconds))
    while ($true) {
        $verified = 0
        $missingList = New-Object System.Collections.Generic.List[string]
        foreach ($target in $targets) {
            $present = $false
            try {
                if ($null -ne $RunningCheck) { $present = [bool](& $RunningCheck $target.Exe) }
                else { $present = [bool](Test-SRExeRunning -ExePath $target.Exe) }
            } catch {
                $checkFailed = $true
                break
            }
            if ($present) { $verified++ } else { $missingList.Add([string]$target.Name) }
        }
        $missing = $missingList.ToArray()
        if ($checkFailed) { break }
        if ($verified -ge $expected) { break }
        if ((Get-Date) -ge $deadline) { break }
        if ($null -ne $Progress) {
            try { & $Progress $verified $expected } catch { }
        }
        Start-Sleep -Seconds 1
    }

    $status = if ($checkFailed) { 'unverified' } elseif ($verified -ge $expected) { 'verified' } else { 'partial' }
    return [pscustomobject]@{
        Expected = [int]$expected
        Verified = [int]$verified
        Missing = @($missing)
        VerifiedAt = (Get-Date).ToString('o')
        DurationMs = [int]$clock.ElapsedMilliseconds
        Status = $status
    }
}

function Invoke-SRRestore {
    param(
        [Parameter(Mandatory = $true)]$Plan,
        [switch]$Force,
        [scriptblock]$Progress
    )

    $results = New-Object System.Collections.Generic.List[object]

    $config = Get-SRConfig

    # Launch ordering: apps listed in launchOrder start first, in that order,
    # so a VPN or database is up before the apps that need it. Per-app waits
    # (launchWaits: app -> process name) block until that process appears.
    $launchOrder = @()
    try { $launchOrder = @($config.launchOrder) } catch { }
    $appDelays = @{}
    try {
        $delaysProperty = $config.PSObject.Properties['appLaunchDelays']
        if ($null -ne $delaysProperty) {
            foreach ($property in $delaysProperty.Value.PSObject.Properties) { $appDelays[$property.Name] = $property.Value }
        }
    } catch { }
    $appWaits = @{}
    try {
        $waitsProperty = $config.PSObject.Properties['launchWaits']
        if ($null -ne $waitsProperty) {
            foreach ($property in $waitsProperty.Value.PSObject.Properties) { $appWaits[$property.Name] = $property.Value }
        }
    } catch { }

    $orderedApps = @(Get-SRLaunchOrder -Apps @($Plan.apps) -LaunchOrder $launchOrder)

    $total = 0
    foreach ($app in @($orderedApps)) { $total++ }
    foreach ($folder in @($Plan.explorer)) { if (-not [string]::IsNullOrWhiteSpace([string]$folder)) { $total++ } }
    foreach ($browser in @($Plan.browsers)) { if ($null -ne $browser) { $total++ } }
    $index = 0

    foreach ($app in @($orderedApps)) {
        if ($null -eq $app) { continue }
        $index++
        if ($null -ne $Progress) {
            try { & $Progress $index $total ([string]$app.name) } catch { }
        }
        $appKey = ([string]$app.name).ToLowerInvariant()
        if ($appWaits.ContainsKey($appKey)) {
            # Config values are user input: a bad number must cost this app
            # its wait, not abort the restore half way through the launch
            # order. The wait is capped the same way appLaunchDelays is.
            $waitMinutes = 0
            $rawWait = [string]$appWaits[$appKey]
            if ($rawWait -match '^(.+?)\s+after\s+(.+)$') {
                $rawWait = $Matches[1]
                try { $waitMinutes = [int]$Matches[2] } catch { $waitMinutes = 0 }
            }
            $waitFor = ([string]$rawWait).Trim()
            if (-not [string]::IsNullOrWhiteSpace($waitFor) -and -not (Get-Process -Name $waitFor -ErrorAction SilentlyContinue)) {
                $deadline = (Get-Date).AddMinutes([Math]::Min(15, [Math]::Max(1, $waitMinutes)))
                while ((Get-Date) -lt $deadline -and -not (Get-Process -Name $waitFor -ErrorAction SilentlyContinue)) {
                    Start-Sleep -Milliseconds 1500
                    # The interactive restore window pumps its message loop
                    # from this callback; without the pulse the window sits
                    # frozen ("Not Responding") for the whole wait.
                    if ($null -ne $Progress) {
                        try { & $Progress $index $total ([string]$app.name) } catch { }
                    }
                }
            }
        }
        if ($appDelays.ContainsKey($appKey)) {
            $delaySeconds = 0
            try { $delaySeconds = [int]$appDelays[$appKey] } catch { }
            if ($delaySeconds -gt 0) {
                $remaining = [Math]::Min(120, $delaySeconds)
                while ($remaining -gt 0) {
                    Start-Sleep -Seconds ([Math]::Min(1, $remaining))
                    $remaining--
                    if ($null -ne $Progress) {
                        try { & $Progress $index $total ([string]$app.name) } catch { }
                    }
                }
            }
        }
        $appResult = Start-SRApplication -App $app -Force:$Force -SnapshotMonitors $Plan.monitors
        $appResult | Add-Member -NotePropertyName Target -NotePropertyValue ([string]$app.name) -Force
        $results.Add($appResult)
    }

    foreach ($folder in @($Plan.explorer)) {
        if ([string]::IsNullOrWhiteSpace([string]$folder)) { continue }
        $index++
        if ($null -ne $Progress) {
            try { & $Progress $index $total ([string]$folder) } catch { }
        }
        $folderResult = Open-SRFolder -Path ([string]$folder)
        $folderResult | Add-Member -NotePropertyName Target -NotePropertyValue ([string]$folder) -Force
        $results.Add($folderResult)
    }

    $tabMode = 'Smart'
    if ($Plan.tabMode) { $tabMode = [string]$Plan.tabMode }
    foreach ($browser in @($Plan.browsers)) {
        if ($null -eq $browser) { continue }
        $index++
        if ($null -ne $Progress) {
            try { & $Progress $index $total ([string]$browser.name) } catch { }
        }
        foreach ($result in @(Restore-SRBrowser -Browser $browser -TabMode $tabMode -Force:$Force)) {
            if ($null -eq $result.PSObject.Properties['Disposition']) {
                $browserExe = [string]$browser.exe
                $browserDisposition = if ([bool]$result.Started) { 'started' } elseif (-not [string]::IsNullOrWhiteSpace($browserExe) -and (Test-SRExeRunning -ExePath $browserExe)) { 'already-running' } else { 'skipped' }
                $result | Add-Member -NotePropertyName Disposition -NotePropertyValue $browserDisposition -Force
            }
            $result | Add-Member -NotePropertyName Target -NotePropertyValue ([string]$browser.name) -Force
            $results.Add($result)
        }
    }

    # Windows Terminal: rebuild the captured tabs in one window instead of
    # opening each folder separately. Tab order, title and profile are kept,
    # and the first tab creates the window while the rest join it.
    $terminalWorkspaces = @($Plan.dev | Where-Object { $null -ne $_ -and [string]$_.kind -eq 'terminal' })
    if ($terminalWorkspaces.Count -gt 0) {
        $wtExe = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\wt.exe'
        $index++
        if ($null -ne $Progress) {
            try { & $Progress $index $total 'Windows Terminal' } catch { }
        }
        if (-not (Test-Path -LiteralPath $wtExe)) {
            $results.Add([pscustomobject]@{
                Target      = 'Windows Terminal'
                Started     = $false
                Message     = 'Windows Terminal is not installed; its tabs were skipped.'
                Disposition = 'no-process'
            })
        } else {
            # All tabs go into one wt invocation per chunk; see
            # Get-SRTerminalCommandLines.
            $allTabs = New-Object System.Collections.Generic.List[object]
            foreach ($workspace in $terminalWorkspaces) {
                $tabList = @()
                try { $tabList = @($workspace.tabs) } catch { $tabList = @() }
                # Older snapshots hold only folders; treat each as a tab.
                if ($tabList.Count -eq 0) {
                    $tabList = @(@($workspace.folders) | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } |
                        ForEach-Object { [pscustomobject]@{ title = ''; profile = ''; cwd = [string]$_ } })
                }
                foreach ($tab in $tabList) {
                    if ($null -eq $tab) { continue }
                    # A stale folder must not prevent the profile/title from
                    # reopening. Validate here, not in the pure builder, and
                    # copy the tab so the captured snapshot stays unchanged.
                    $restoreTab = [pscustomobject]@{
                        profile = [string]$tab.profile
                        title   = [string]$tab.title
                        cwd     = [string]$tab.cwd
                    }
                    if (-not [string]::IsNullOrWhiteSpace($restoreTab.cwd) -and
                        -not (Test-Path -LiteralPath $restoreTab.cwd -PathType Container)) {
                        $restoreTab.cwd = ''
                    }
                    $allTabs.Add($restoreTab)
                }
            }

            $chunkLimit = 20
            $commandLines = @(Get-SRTerminalCommandLines -Tabs $allTabs.ToArray() -ChunkSize $chunkLimit)
            $openedChunks = 0
            foreach ($commandLine in $commandLines) {
                try {
                    Start-Process -FilePath $wtExe -ArgumentList $commandLine
                    $openedChunks++
                    Start-Sleep -Milliseconds 400
                } catch {
                    Write-SRLog -Level WARN -Message ('Could not open part of the terminal session: {0}' -f $_.Exception.Message)
                    break
                }
            }
            # Report tabs, not chunks, and never discard what already opened
            # because a later chunk failed.
            $openedTabs = if ($openedChunks -ge $commandLines.Count) {
                $allTabs.Count
            } else {
                [Math]::Min($allTabs.Count, $openedChunks * $chunkLimit)
            }
            $results.Add([pscustomobject]@{
                Target      = 'Windows Terminal'
                Started     = ($openedTabs -gt 0)
                Message     = if ($openedTabs -gt 0) { ('Opened {0} terminal tab(s) in their folders' -f $openedTabs) } else { 'No terminal tabs could be reopened.' }
                Disposition = 'no-process'
            })
        }
    }
    # Dev workspaces: reopen the folders the editors had open. Editors are
    # launched through their CLI launcher when it exists; otherwise the
    # folder opens in Explorer so nothing is silently dropped.
    foreach ($workspace in @($Plan.dev)) {
        if ($null -eq $workspace) { continue }
        $tool = [string]$workspace.tool
        $kind = [string]$workspace.kind
        $launcher = $null
        if ($kind -eq 'vscode') {
            $launcherCandidates = @()
            if ($tool -eq 'Cursor') {
                $launcherCandidates = @(
                    (Join-Path $env:LOCALAPPDATA 'Programs\cursor\resources\app\bin\cursor.cmd'),
                    (Join-Path $env:LOCALAPPDATA 'Programs\Cursor\Cursor.exe')
                )
            } else {
                $launcherCandidates = @(
                    (Join-Path $env:LOCALAPPDATA 'Programs\Microsoft VS Code\bin\code.cmd'),
                    (Join-Path $env:ProgramFiles 'Microsoft VS Code\bin\code.cmd')
                )
                if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
                    $launcherCandidates += (Join-Path ${env:ProgramFiles(x86)} 'Microsoft VS Code\bin\code.cmd')
                }
            }
            foreach ($candidate in $launcherCandidates) {
                if (Test-Path -LiteralPath $candidate) { $launcher = $candidate; break }
            }
        } elseif ($kind -eq 'terminal') {
            $wtExe = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\wt.exe'
            if (Test-Path -LiteralPath $wtExe) { $launcher = $wtExe }
        } elseif ($kind -eq 'jetbrains') {
            $launcher = Get-SRJetBrainsLauncher -Product $tool
        }
        if ($kind -eq 'terminal') { continue }
        foreach ($folder in @($workspace.folders)) {
            if ([string]::IsNullOrWhiteSpace([string]$folder) -or -not (Test-Path -LiteralPath $folder)) { continue }
            $index++
            if ($null -ne $Progress) {
                try { & $Progress $index $total ($tool + ': ' + $folder) } catch { }
            }
            $started = $false
            $message = ''
            try {
                if ($null -ne $launcher -and $kind -eq 'vscode') {
                    Start-Process -FilePath 'cmd.exe' -ArgumentList ('/c ""{0}" "{1}""' -f $launcher, ([string]$folder)) -WindowStyle Hidden
                    $started = $true
                    $message = 'Reopened in ' + $tool
                } elseif ($null -ne $launcher -and $kind -eq 'terminal') {
                    Start-Process -FilePath $launcher -ArgumentList ('-d "{0}"' -f [string]$folder)
                    $started = $true
                    $message = 'Windows Terminal opened here'
                } elseif ($null -ne $launcher -and $kind -eq 'jetbrains') {
                    Start-Process -FilePath $launcher -ArgumentList ('"{0}"' -f [string]$folder)
                    $started = $true
                    $message = 'Reopened in ' + $tool
                } else {
                    Start-Process -FilePath 'explorer.exe' -ArgumentList ('"{0}"' -f [string]$folder)
                    $started = $true
                    $message = 'Folder opened in Explorer'
                }
            } catch {
                $message = 'Could not reopen: ' + $_.Exception.Message
            }
            $results.Add([pscustomobject]@{
                Target  = ($folder)
                Started = $started
                Message = $message
            })
        }
    }

    # Remote sessions: reopen the PuTTY sessions and Remote Desktop windows
    # that were captured, reconnecting straight to the same targets.
    foreach ($session in @($Plan.remote)) {
        if ($null -eq $session) { continue }
        $index++
        $target = ''
        $started = $false
        $message = ''
        try {
            if ([string]$session.kind -eq 'putty') {
                $target = 'PuTTY: ' + [string]$session.session
                $puttyExe = Get-SRAppPath -ExeName 'putty.exe'
                if ([string]::IsNullOrWhiteSpace([string]$puttyExe)) {
                    foreach ($candidate in @(
                        (Join-Path $env:ProgramFiles 'PuTTY\putty.exe'),
                        (Join-Path ${env:ProgramFiles(x86)} 'PuTTY\putty.exe')
                    )) {
                        if (Test-Path -LiteralPath $candidate) { $puttyExe = $candidate; break }
                    }
                }
                if (-not [string]::IsNullOrWhiteSpace([string]$puttyExe)) {
                    [void](Start-SRDetached -FilePath ([string]$puttyExe) -Arguments @('-load', [string]$session.session))
                    $started = $true
                    $message = 'PuTTY session reopened'
                } else {
                    $message = 'PuTTY was not found on this PC'
                }
            } elseif ([string]$session.kind -eq 'rdp') {
                $rdpTarget = [string]$session.target
                $target = 'Remote Desktop: ' + $rdpTarget
                $rdpFile = Resolve-SRRdpFile -Target $rdpTarget
                $mstsc = Join-Path $env:SystemRoot 'System32\mstsc.exe'
                if (-not (Test-Path -LiteralPath $mstsc)) {
                    $message = 'Remote Desktop client was not found'
                } elseif ($rdpFile) {
                    [void](Start-SRDetached -FilePath $mstsc -Arguments @($rdpFile))
                    $started = $true
                    $message = 'Reconnected with ' + (Split-Path -Leaf $rdpFile)
                } else {
                    [void](Start-SRDetached -FilePath $mstsc -Arguments @(('/v:{0}' -f $rdpTarget)))
                    $started = $true
                    $message = 'Reconnected to ' + $rdpTarget
                }
            }
        } catch {
            $message = 'Could not reopen: ' + $_.Exception.Message
        }
        $results.Add([pscustomobject]@{
            Target  = $target
            Started = $started
            Message = $message
        })
    }

    return $results.ToArray()
}

function New-SRRestorePlan {
    param(
        [Parameter(Mandatory = $true)]$Snapshot,
        [string[]]$AppKeys,
        [string[]]$Folders,
        [string[]]$BrowserKeys,
        [ValidateSet('Smart', 'Captured', 'Native', 'None')][string]$TabMode = 'Smart',
        [switch]$All
    )

    $apps = New-Object System.Collections.Generic.List[object]
    foreach ($app in @($Snapshot.apps)) {
        if ($null -eq $app) { continue }
        if ($All -or $null -eq $AppKeys -or ($AppKeys -contains ([string]$app.exe))) {
            $apps.Add($app)
        }
    }

    $explorer = New-Object System.Collections.Generic.List[string]
    foreach ($folder in @($Snapshot.explorer)) {
        if ($null -eq $folder) { continue }
        if ($All -or $null -eq $Folders -or ($Folders -contains [string]$folder)) {
            $explorer.Add([string]$folder)
        }
    }

    $browsers = New-Object System.Collections.Generic.List[object]
    foreach ($browser in @($Snapshot.browsers)) {
        if ($null -eq $browser) { continue }
        if ($All -or $null -eq $BrowserKeys -or ($BrowserKeys -contains ([string]$browser.key))) {
            $browsers.Add($browser)
        }
    }

    # Dev workspaces, monitor layout and remote sessions travel with the plan
    # so both the interactive window and -NoUI restores behave identically.
    $dev = @()
    try { $dev = @($Snapshot.devWorkspaces) } catch { }
    $monitors = $null
    try { $monitors = @($Snapshot.monitors) } catch { }
    $remote = @()
    try { $remote = @($Snapshot.remote) } catch { }

    return [pscustomobject]@{
        apps      = $apps.ToArray()
        explorer  = $explorer.ToArray()
        browsers  = $browsers.ToArray()
        tabMode   = $TabMode
        dev       = $dev
        monitors  = $monitors
        remote    = $remote
    }
}

function Get-SRSnapshotByPath {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "Snapshot not found: $Path" }
    $snapshot = Read-SRSnapshotFile -Path $Path
    return $snapshot
}

# ---------------------------------------------------------------------------
# Snapshot pinning, import and export
# ---------------------------------------------------------------------------

function Test-SRSnapshotPinned {
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        $config = Get-SRConfig
        $name = Split-Path -Leaf $Path
        return (@($config.pinnedSnapshots) -contains $name)
    } catch {
        return $false
    }
}

function Set-SRSnapshotPinned {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][bool]$Pinned
    )
    $config = Get-SRConfig
    $current = @($config.pinnedSnapshots | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
    $name = Split-Path -Leaf $Path
    if ($Pinned) {
        if ($current -notcontains $name) { $current = @($current + $name) }
    } else {
        $current = @($current | Where-Object { [string]$_ -ne $name })
    }
    $config.pinnedSnapshots = @($current)
    Save-SRConfig -Config $config
    return $config
}

function Get-SRSnapshotNote {
    param([Parameter(Mandatory = $true)][string]$Path)
    $name = Split-Path -Leaf $Path
    if ([string]::IsNullOrWhiteSpace($name)) { return '' }
    $config = Get-SRConfig
    $notes = ConvertTo-SRNoteTable -Value $config.snapshotNotes
    if ($notes.ContainsKey($name)) { return [string]$notes[$name] }
    return ''
}

function Set-SRSnapshotNote {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [AllowEmptyString()][string]$Note = ''
    )
    $name = Split-Path -Leaf $Path
    if ([string]::IsNullOrWhiteSpace($name) -or $name -ne [System.IO.Path]::GetFileName($name)) {
        throw 'The snapshot path is not valid.'
    }
    $config = Get-SRConfig
    $notes = ConvertTo-SRNoteTable -Value $config.snapshotNotes
    $clean = [regex]::Replace([string]$Note, '[\x00-\x08\x0B\x0C\x0E-\x1F]', '').Trim()
    if ($clean.Length -gt 500) { $clean = $clean.Substring(0, 500).Trim() }
    if ([string]::IsNullOrWhiteSpace($clean)) {
        if ($notes.ContainsKey($name)) { $notes.Remove($name) }
        $clean = ''
    } else {
        $notes[$name] = $clean
    }
    $config.snapshotNotes = $notes
    Save-SRConfig -Config $config
    return $clean
}

function Export-SRSnapshotFile {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Destination
    )
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Snapshot not found: $Path" }
    $destinationFolder = Split-Path -Parent $Destination
    if (-not [string]::IsNullOrWhiteSpace($destinationFolder) -and -not (Test-Path -LiteralPath $destinationFolder)) {
        New-Item -ItemType Directory -Path $destinationFolder -Force | Out-Null
    }
    Copy-Item -LiteralPath $Path -Destination $Destination -Force -ErrorAction Stop
    return $Destination
}

function Import-SRSnapshotFile {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Snapshot file not found: $Path" }

    $source = Get-Item -LiteralPath $Path -ErrorAction Stop
    if ($source.Length -gt 32MB) {
        throw 'The snapshot file is too large to import (32 MB maximum).'
    }

    # Validate before copying so a random JSON file cannot enter the timeline.
    $snapshot = $null
    try {
        $snapshot = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop | ConvertFrom-Json
    } catch {
        throw "The file is not a valid snapshot: $($_.Exception.Message)"
    }
    if ($null -eq $snapshot) {
        throw 'The file does not look like a Session Recovery snapshot.'
    }
    foreach ($requiredProperty in @('capturedAt', 'apps', 'explorer', 'browsers')) {
        if ($null -eq $snapshot.PSObject.Properties[$requiredProperty]) {
            throw ("The file is missing the '{0}' snapshot field." -f $requiredProperty)
        }
    }
    $capturedAt = [DateTimeOffset]::MinValue
    if (-not [DateTimeOffset]::TryParse(
            [string]$snapshot.capturedAt,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [System.Globalization.DateTimeStyles]::None,
            [ref]$capturedAt)) {
        throw 'The snapshot has an invalid capturedAt value.'
    }
    $appIndex = 0
    foreach ($app in @($snapshot.apps)) {
        if ($null -eq $app) { throw ("Application entry {0} is empty." -f $appIndex) }
        $exeProperty = $app.PSObject.Properties['exe']
        if ($null -eq $exeProperty -or [string]::IsNullOrWhiteSpace([string]$exeProperty.Value)) {
            throw ("Application entry {0} has no executable path." -f $appIndex)
        }
        $argsProperty = $app.PSObject.Properties['args']
        if ($null -ne $argsProperty -and $null -ne $argsProperty.Value) {
            foreach ($argument in @($argsProperty.Value)) {
                if ($null -eq $argument -or [string]::IsNullOrWhiteSpace([string]$argument)) {
                    throw ("Application entry {0} has an empty argument." -f $appIndex)
                }
            }
        }
        $appIndex++
    }

    if (-not (Test-Path -LiteralPath $script:SRSnapshotDir)) {
        New-Item -ItemType Directory -Path $script:SRSnapshotDir -Force | Out-Null
    }

    $leaf = Split-Path -Leaf $Path
    if ($leaf -notlike 'session-*') { $leaf = '' }
    $targetName = $leaf
    if ([string]::IsNullOrWhiteSpace($targetName) -or (Test-Path -LiteralPath (Join-Path $script:SRSnapshotDir $targetName))) {
        $targetName = 'session-imported-{0}.json' -f (Get-Date).ToString('yyyyMMdd-HHmmss-fff', [System.Globalization.CultureInfo]::InvariantCulture)
        while (Test-Path -LiteralPath (Join-Path $script:SRSnapshotDir $targetName)) {
            $targetName = 'session-imported-{0}.json' -f (Get-Date).ToString('yyyyMMdd-HHmmss-fff', [System.Globalization.CultureInfo]::InvariantCulture)
        }
    }
    $targetPath = Join-Path $script:SRSnapshotDir $targetName

    # Mark the file as imported. Restore-Session shows an explicit program
    # confirmation for these snapshots, and headless restores require the
    # -AllowImportedSnapshot switch. The source path is not written down, so
    # importing never records where the file came from. The source file hash is
    # kept so the imported copy can be tied to the bytes the user selected.
    $sourceHash = ''
    try {
        $sourceHash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256 -ErrorAction Stop).Hash.ToUpperInvariant()
    } catch {
        throw ("The snapshot hash could not be calculated: {0}" -f $_.Exception.Message)
    }
    $snapshot | Add-Member -NotePropertyName imported -NotePropertyValue $true -Force
    $snapshot | Add-Member -NotePropertyName importedAt -NotePropertyValue ((Get-Date).ToString('o')) -Force
    $snapshot | Add-Member -NotePropertyName importedFileHash -NotePropertyValue $sourceHash -Force
    $snapshot | Add-Member -NotePropertyName importedFileHashAlgorithm -NotePropertyValue 'SHA256' -Force
    try {
        $json = $snapshot | ConvertTo-Json -Depth 100 -Compress
        Write-SRBytesAtomic -Path $targetPath -Bytes ([System.Text.Encoding]::UTF8.GetBytes($json))
    } catch {
        Remove-Item -LiteralPath $targetPath -Force -ErrorAction SilentlyContinue
        throw ("The snapshot could not be imported: {0}" -f $_.Exception.Message)
    }
    Write-SRLog -Message "Snapshot imported from $Path as $targetName"
    return $targetPath
}

function Test-SRImportedSnapshot {
    # Returns true for anything restore should treat as untrusted: explicitly
    # imported snapshots, files with no provenance, and snapshots created by a
    # different installation. The name is kept for compatibility with existing
    # scripts and the -AllowImportedSnapshot switch.
    param($Snapshot)
    if ($null -eq $Snapshot) { return $true }
    $importedProperty = $Snapshot.PSObject.Properties['imported']
    if ($null -ne $importedProperty) {
        try {
            if ([bool]$importedProperty.Value) { return $true }
        } catch { return $true }
    }
    $provenanceProperty = $Snapshot.PSObject.Properties['provenance']
    if ($null -eq $provenanceProperty -or $null -eq $provenanceProperty.Value) { return $true }
    $installationProperty = $provenanceProperty.Value.PSObject.Properties['installationId']
    if ($null -eq $installationProperty -or [string]::IsNullOrWhiteSpace([string]$installationProperty.Value)) { return $true }
    try {
        return ([string]$installationProperty.Value -ne (Get-SRInstallationId))
    } catch {
        return $true
    }
}

# ---------------------------------------------------------------------------
# Privacy scan
# ---------------------------------------------------------------------------

function Get-SRPrivacyFindings {
    <#
        Local-only privacy scan. Matches visible application/process names and
        browser tab URLs (never screenshots or page text) against a small set of
        sensitive categories, then proposes wildcard exclusion rules. Supplying
        -Apps or -Tabs skips live capture and is used by the tests.
    #>
    param(
        [object[]]$Apps = $null,
        [object[]]$Tabs = $null,
        [string[]]$ExcludeApps = $null,
        [string[]]$ExcludeUrls = $null
    )

    $explicitInput = $PSBoundParameters.ContainsKey('Apps') -or $PSBoundParameters.ContainsKey('Tabs')
    if (-not $PSBoundParameters.ContainsKey('ExcludeApps')) {
        if ($explicitInput) { $ExcludeApps = @() } else { $ExcludeApps = @((Get-SRConfig).excludeApps) }
    }
    if (-not $PSBoundParameters.ContainsKey('ExcludeUrls')) {
        if ($explicitInput) { $ExcludeUrls = @() } else { $ExcludeUrls = @((Get-SRConfig).excludeUrls) }
    }

    $scanApps = @($Apps)
    $scanTabs = @($Tabs)
    if (-not $explicitInput) {
        $config = Get-SRConfig
        Initialize-SRNativeSessionHelpers
        $windows = @([SessionRecovery.WindowEnumerator]::GetVisibleWindows())
        $processMap = Get-SRProcessMap
        $scanApps = @(Get-SRApplications -Windows $windows -ProcessMap $processMap)
        $scanTabs = @()
        if ($null -eq $config.PSObject.Properties['captureBrowserTabs'] -or [bool]$config.captureBrowserTabs) {
            foreach ($browser in @(Get-SRBrowsers -Windows $windows -ProcessMap $processMap -Config $config)) {
                foreach ($profile in @($browser.profiles)) {
                    foreach ($tab in @($profile.tabs)) {
                        $scanTabs += [pscustomobject]@{
                            title = [string]$tab.title
                            url   = [string]$tab.url
                        }
                    }
                }
            }
        }
    }

    $catalog = @(
        [pscustomobject]@{
            Category  = 'PasswordManager'
            ReasonKey = 'PrivacyReasonPasswordManager'
            Keywords  = @('1password', 'bitwarden', 'keepass', 'lastpass', 'dashlane', 'nordpass', 'protonpass', 'proton pass', 'enpass', 'keeper', 'roboform', 'password safe')
        },
        [pscustomobject]@{
            Category  = 'Finance'
            ReasonKey = 'PrivacyReasonFinance'
            Keywords  = @('bank', 'banking', 'hsbc', 'barclays', 'chase', 'wellsfargo', 'wells fargo', 'revolut', 'monzo', 'paypal', 'stripe', 'wise', 'natwest', 'lloyds', 'santander', 'fidelity', 'schwab', 'coinbase', 'binance', 'kraken', 'tax')
        },
        [pscustomobject]@{
            Category  = 'Messaging'
            ReasonKey = 'PrivacyReasonMessaging'
            Keywords  = @('whatsapp', 'telegram', 'signal', 'discord', 'slack', 'teams', 'messenger', 'skype', 'zoom', 'phone link', 'your phone')
        },
        [pscustomobject]@{
            Category  = 'Email'
            ReasonKey = 'PrivacyReasonEmail'
            Keywords  = @('outlook', 'thunderbird', 'mailbird', 'protonmail', 'gmail')
        },
        [pscustomobject]@{
            Category  = 'Health'
            ReasonKey = 'PrivacyReasonHealth'
            Keywords  = @('hospital', 'clinic', 'medical', 'health', 'pharmacy', 'patient')
        },
        [pscustomobject]@{
            Category  = 'Social'
            ReasonKey = 'PrivacyReasonSocial'
            Keywords  = @('facebook', 'instagram', 'twitter', 'tiktok', 'snapchat', 'reddit', 'linkedin', 'mastodon', 'bluesky')
        }
    )

    $findByKeyword = {
        param([string]$Text)
        if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
        foreach ($entry in $catalog) {
            foreach ($keyword in @($entry.Keywords)) {
                if ($Text.Contains($keyword)) { return $entry }
            }
        }
        return $null
    }

    $findings = New-Object System.Collections.Generic.List[object]
    $seenPatterns = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    foreach ($app in $scanApps) {
        if ($null -eq $app) { continue }
        $nameProperty = $app.PSObject.Properties['name']
        $exeProperty = $app.PSObject.Properties['exe']
        $name = if ($null -ne $nameProperty) { [string]$nameProperty.Value } else { '' }
        $exe = if ($null -ne $exeProperty) { [string]$exeProperty.Value } else { '' }
        if ([string]::IsNullOrWhiteSpace($name) -and [string]::IsNullOrWhiteSpace($exe)) { continue }
        if (Test-SRPatternMatch -Patterns $ExcludeApps -Values @($name, $exe)) { continue }

        $leaf = ''
        if (-not [string]::IsNullOrWhiteSpace($exe)) { $leaf = Split-Path -Leaf $exe }
        $match = & $findByKeyword (($name + ' ' + $leaf).ToLowerInvariant())
        if ($null -eq $match) { continue }

        $label = $name
        if ([string]::IsNullOrWhiteSpace($label)) { $label = $leaf }
        if ([string]::IsNullOrWhiteSpace($label)) { continue }
        $pattern = '*' + $label.ToLowerInvariant() + '*'
        if (-not $seenPatterns.Add($pattern)) { continue }

        $findings.Add([pscustomobject]@{
            Kind        = 'app'
            Pattern     = $pattern
            Label       = $label
            Detail      = $exe
            Category    = [string]$match.Category
            ReasonKey   = [string]$match.ReasonKey
            Reason      = [string]$match.Category
            MatchCount  = 1
        })
    }

    foreach ($tab in $scanTabs) {
        if ($null -eq $tab) { continue }
        $urlProperty = $tab.PSObject.Properties['url']
        $titleProperty = $tab.PSObject.Properties['title']
        $url = if ($null -ne $urlProperty) { [string]$urlProperty.Value } else { '' }
        $title = if ($null -ne $titleProperty) { [string]$titleProperty.Value } else { '' }
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        if (Test-SRPatternMatch -Patterns $ExcludeUrls -Values @($url)) { continue }

        $uri = $null
        if (-not [System.Uri]::TryCreate($url, [System.UriKind]::Absolute, [ref]$uri)) { continue }
        if ($uri.Scheme -ne 'http' -and $uri.Scheme -ne 'https') { continue }
        $hostName = ([string]$uri.Host).ToLowerInvariant().Trim()
        if ([string]::IsNullOrWhiteSpace($hostName)) { continue }

        $match = & $findByKeyword (($hostName + ' ' + $title + ' ' + $url).ToLowerInvariant())
        if ($null -eq $match) { continue }
        $pattern = '*' + $hostName + '*'

        $existing = $findings | Where-Object { $_.Kind -eq 'url' -and $_.Pattern -eq $pattern } | Select-Object -First 1
        if ($null -ne $existing) {
            $existing.MatchCount = [int]$existing.MatchCount + 1
            continue
        }
        if (-not $seenPatterns.Add($pattern)) { continue }

        $findings.Add([pscustomobject]@{
            Kind        = 'url'
            Pattern     = $pattern
            Label       = $hostName
            Detail      = $title
            Category    = [string]$match.Category
            ReasonKey   = [string]$match.ReasonKey
            Reason      = [string]$match.Category
            MatchCount  = 1
        })
    }

    return [pscustomobject]@{
        ScannedAt   = (Get-Date).ToString('o')
        AppsScanned = @($scanApps).Count
        TabsScanned = @($scanTabs).Count
        Findings    = @($findings | Sort-Object -Property Kind, Category, Label)
    }
}

# ---------------------------------------------------------------------------
# Recovery Kit (portable snapshot, note and exclusion bundle)
# ---------------------------------------------------------------------------

function Copy-SRZipEntryToFile {
    param(
        [Parameter(Mandatory = $true)]$Entry,
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$MaxBytes = 32MB
    )
    $inputStream = $null
    $outputStream = $null
    try {
        $inputStream = $Entry.Open()
        $outputStream = [System.IO.File]::Open($Path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        $buffer = New-Object byte[] 81920
        $written = 0
        while (($read = $inputStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $written += $read
            if ($written -gt $MaxBytes) { throw 'A kit entry is larger than the allowed size.' }
            $outputStream.Write($buffer, 0, $read)
        }
        $outputStream.Flush()
        return $written
    } finally {
        if ($null -ne $inputStream) { $inputStream.Dispose() }
        if ($null -ne $outputStream) { $outputStream.Dispose() }
    }
}

function Read-SRZipTextEntry {
    param([Parameter(Mandatory = $true)]$Entry, [int]$MaxBytes = 1MB)
    if ([int64]$Entry.Length -gt $MaxBytes) { throw 'A kit manifest is larger than the allowed size.' }
    $stream = $null
    $memory = $null
    try {
        $stream = $Entry.Open()
        $memory = New-Object System.IO.MemoryStream
        $buffer = New-Object byte[] 8192
        $total = 0
        while (($read = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $total += $read
            # Do not trust the ZIP directory length: a forged manifest can
            # declare 1 KB and decompress to gigabytes.
            if ($total -gt $MaxBytes) { throw 'A kit manifest is larger than the allowed size.' }
            $memory.Write($buffer, 0, $read)
        }
        $bytes = $memory.ToArray()
        $offset = 0
        if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { $offset = 3 }
        return [System.Text.Encoding]::UTF8.GetString($bytes, $offset, $bytes.Length - $offset)
    } finally {
        if ($null -ne $memory) { $memory.Dispose() }
        if ($null -ne $stream) { $stream.Dispose() }
    }
}

function Write-SRBytesAtomic {
    # Same guarantee as Write-SRJsonAtomic, for binary payloads such as an
    # encrypted recovery kit or a rewritten snapshot. A power cut must leave
    # the old file intact rather than a truncated replacement.
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][byte[]]$Bytes
    )
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $parent = Split-Path -Parent $fullPath
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    $temp = Join-Path $parent ('.' + [System.IO.Path]::GetFileName($fullPath) + '.' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [System.IO.File]::WriteAllBytes($temp, $Bytes)
        if (Test-Path -LiteralPath $fullPath) {
            # Hidden unique backup: a plain ".bak" next to a snapshot would
            # match session-*.json* and appear as a second snapshot if cleanup
            # ever failed.
            $backup = Join-Path $parent ('.' + [System.IO.Path]::GetFileName($fullPath) + '.' + [guid]::NewGuid().ToString('N') + '.bak')
            try {
                [System.IO.File]::Replace($temp, $fullPath, $backup)
                Remove-Item -LiteralPath $backup -Force -ErrorAction SilentlyContinue
            } catch {
                # FAT/exFAT and some network shares do not implement
                # File.Replace. Keep a copy of the old file until the new one
                # is in place, then remove the copy.
                [System.IO.File]::Copy($fullPath, $backup, $true)
                try {
                    [System.IO.File]::Delete($fullPath)
                    [System.IO.File]::Move($temp, $fullPath)
                    Remove-Item -LiteralPath $backup -Force -ErrorAction SilentlyContinue
                } catch {
                    if (-not (Test-Path -LiteralPath $fullPath) -and (Test-Path -LiteralPath $backup)) {
                        try { [System.IO.File]::Move($backup, $fullPath) } catch { }
                    }
                    throw
                }
            }
        } else {
            [System.IO.File]::Move($temp, $fullPath)
        }
    } catch {
        try { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue } catch { }
        throw
    }
}

function Get-SRKitKeyMaterial {
    param(
        [Parameter(Mandatory = $true)][string]$Password,
        [Parameter(Mandatory = $true)][byte[]]$Salt,
        [Parameter(Mandatory = $true)][int]$Iterations
    )
    $kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($Password, $Salt, $Iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    try { $material = $kdf.GetBytes(64) } finally { $kdf.Dispose() }
    $encryptionKey = New-Object byte[] 32
    $macKey = New-Object byte[] 32
    [Array]::Copy($material, 0, $encryptionKey, 0, 32)
    [Array]::Copy($material, 32, $macKey, 0, 32)
    [Array]::Clear($material, 0, $material.Length)
    return [pscustomobject]@{ EncryptionKey = $encryptionKey; MacKey = $macKey }
}

function Test-SRRecoveryKitEncrypted {
    # Encrypted kits start with SRKIT2. Reading only the header avoids
    # decrypting a file just to decide whether the password prompt is needed.
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Recovery kit not found: $Path" }
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $header = New-Object byte[] 6
        $read = $stream.Read($header, 0, 6)
        return ($read -eq 6 -and [System.Text.Encoding]::ASCII.GetString($header) -eq 'SRKIT2')
    } finally {
        $stream.Dispose()
    }
}

function Protect-SRRecoveryKitBytes {
    # Authenticated password encryption for a whole kit:
    #   SRKIT2 | version | PBKDF2 iterations | salt | IV | ciphertext | HMAC
    # PBKDF2-SHA256 derives separate 256-bit encryption and MAC keys.
    # AES-256-CBC provides confidentiality and HMAC-SHA256 (encrypt-then-MAC)
    # detects a wrong password or any modification before decryption.
    param(
        [Parameter(Mandatory = $true)][byte[]]$Bytes,
        [Parameter(Mandatory = $true)][string]$Password
    )
    if ([string]::IsNullOrEmpty($Password)) { throw 'A password is required to encrypt a recovery kit.' }
    if ($Password.Length -lt 8) { throw 'Use a recovery kit password with at least 8 characters.' }
    if ($Password.Length -gt 1024) { throw 'The recovery kit password is too long.' }
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { throw 'The recovery kit is empty.' }

    $salt = New-Object byte[] 16
    $iv = New-Object byte[] 16
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $rng.GetBytes($salt)
        $rng.GetBytes($iv)
    } finally {
        $rng.Dispose()
    }

    # 100k PBKDF2-SHA256 iterations costs about two seconds in Windows
    # PowerShell 5.1's managed implementation, which is a reasonable balance
    # for a user-initiated export. The count is stored per kit so it can be
    # raised later without breaking older files.
    $iterations = 100000
    $keys = Get-SRKitKeyMaterial -Password $Password -Salt $salt -Iterations $iterations
    try {
        $aes = [System.Security.Cryptography.AesCryptoServiceProvider]::new()
        $encryptor = $null
        try {
            $aes.KeySize = 256
            $aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
            $aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
            $aes.Key = $keys.EncryptionKey
            $aes.IV = $iv
            $encryptor = $aes.CreateEncryptor()
            $cipher = $encryptor.TransformFinalBlock($Bytes, 0, $Bytes.Length)
        } finally {
            if ($null -ne $encryptor) { $encryptor.Dispose() }
            $aes.Dispose()
        }

        # 6 magic + 1 version + 4 iterations + 16 salt + 16 IV = 43 bytes.
        $headerLength = 43
        $signedLength = $headerLength + $cipher.Length
        $output = New-Object byte[] ($signedLength + 32)
        [Array]::Copy([System.Text.Encoding]::ASCII.GetBytes('SRKIT2'), 0, $output, 0, 6)
        $output[6] = 1
        [Array]::Copy([System.BitConverter]::GetBytes([int]$iterations), 0, $output, 7, 4)
        [Array]::Copy($salt, 0, $output, 11, 16)
        [Array]::Copy($iv, 0, $output, 27, 16)
        [Array]::Copy($cipher, 0, $output, $headerLength, $cipher.Length)

        # Use the concrete constructor: on Windows PowerShell 5.1 the
        # HMACSHA256.Create() factory can return the SHA-1 implementation.
        $hmac = New-Object System.Security.Cryptography.HMACSHA256
        try {
            $hmac.Key = $keys.MacKey
            $tag = $hmac.ComputeHash($output, 0, $signedLength)
        } finally {
            $hmac.Dispose()
        }
        [Array]::Copy($tag, 0, $output, $signedLength, 32)
        return $output
    } finally {
        [Array]::Clear($keys.EncryptionKey, 0, $keys.EncryptionKey.Length)
        [Array]::Clear($keys.MacKey, 0, $keys.MacKey.Length)
    }
}

function Unprotect-SRRecoveryKitBytes {
    param(
        [Parameter(Mandatory = $true)][byte[]]$Bytes,
        [Parameter(Mandatory = $true)][string]$Password
    )
    if ([string]::IsNullOrEmpty($Password)) { throw 'This recovery kit is password-protected. Enter its password to import it.' }
    if ($null -eq $Bytes -or $Bytes.Length -lt 76) { throw 'The password-protected recovery kit is damaged.' }
    if ([System.Text.Encoding]::ASCII.GetString($Bytes, 0, 6) -ne 'SRKIT2') { throw 'The file is not a password-protected Session Recovery kit.' }
    if ([int]$Bytes[6] -ne 1) { throw 'This recovery kit encryption version is not supported.' }

    $iterations = [System.BitConverter]::ToInt32($Bytes, 7)
    # A tampered header must not turn into an unbounded amount of KDF work.
    if ($iterations -lt 10000 -or $iterations -gt 2000000) { throw 'The recovery kit has invalid password settings.' }

    $salt = New-Object byte[] 16
    $iv = New-Object byte[] 16
    [Array]::Copy($Bytes, 11, $salt, 0, 16)
    [Array]::Copy($Bytes, 27, $iv, 0, 16)

    $signedLength = $Bytes.Length - 32
    $cipherLength = $signedLength - 43
    if ($cipherLength -le 0) { throw 'The password-protected recovery kit is damaged.' }

    $keys = Get-SRKitKeyMaterial -Password $Password -Salt $salt -Iterations $iterations
    try {
        # Use the concrete constructor: on Windows PowerShell 5.1 the
        # HMACSHA256.Create() factory can return the SHA-1 implementation.
        $hmac = New-Object System.Security.Cryptography.HMACSHA256
        try {
            $hmac.Key = $keys.MacKey
            $expected = $hmac.ComputeHash($Bytes, 0, $signedLength)
        } finally {
            $hmac.Dispose()
        }

        # Constant-time tag comparison: do not reveal where a forged tag
        # first differs from the valid one.
        $difference = 0
        for ($index = 0; $index -lt 32; $index++) {
            $difference = $difference -bor ($expected[$index] -bxor $Bytes[$signedLength + $index])
        }
        if ($difference -ne 0) { throw 'The password is wrong or the recovery kit was modified.' }

        $cipher = New-Object byte[] $cipherLength
        [Array]::Copy($Bytes, 43, $cipher, 0, $cipherLength)
        $aes = [System.Security.Cryptography.AesCryptoServiceProvider]::new()
        $decryptor = $null
        try {
            $aes.KeySize = 256
            $aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
            $aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
            $aes.Key = $keys.EncryptionKey
            $aes.IV = $iv
            $decryptor = $aes.CreateDecryptor()
            return $decryptor.TransformFinalBlock($cipher, 0, $cipher.Length)
        } catch {
            throw 'The password is wrong or the recovery kit was modified.'
        } finally {
            if ($null -ne $decryptor) { $decryptor.Dispose() }
            $aes.Dispose()
        }
    } finally {
        [Array]::Clear($keys.EncryptionKey, 0, $keys.EncryptionKey.Length)
        [Array]::Clear($keys.MacKey, 0, $keys.MacKey.Length)
    }
}

function Export-SRRecoveryKit {
    param(
        [Parameter(Mandatory = $true)][string]$Destination,
        [string]$AppVersion = '',
        [string]$Password = ''
    )
    # Validate before doing the expensive snapshot reads and zip work.
    if (-not [string]::IsNullOrEmpty($Password)) {
        if ($Password.Length -lt 8) { throw 'Use a recovery kit password with at least 8 characters.' }
        if ($Password.Length -gt 1024) { throw 'The recovery kit password is too long.' }
    }

    $destinationFolder = Split-Path -Parent $Destination
    if (-not [string]::IsNullOrWhiteSpace($destinationFolder) -and -not (Test-Path -LiteralPath $destinationFolder)) {
        New-Item -ItemType Directory -Path $destinationFolder -Force | Out-Null
    }

    $entries = @(Get-SRSnapshots)
    $config = Get-SRConfig
    $notes = ConvertTo-SRNoteTable -Value $config.snapshotNotes
    $staging = Join-Path ([System.IO.Path]::GetTempPath()) ('sr-kit-' + [guid]::NewGuid().ToString('N'))
    $snapshotStaging = Join-Path $staging 'snapshots'
    $tempZip = $null
    New-Item -ItemType Directory -Path $snapshotStaging -Force | Out-Null
    try {
        $manifestSnapshots = New-Object System.Collections.Generic.List[object]
        $manifestNotes = @{}
        $snapshotCount = 0
        $encryptedCount = 0
        foreach ($entry in $entries) {
            if ($snapshotCount -ge 200) { break }
            $leaf = Split-Path -Leaf $entry.Path
            if ([string]::IsNullOrWhiteSpace($leaf) -or $leaf -ne [System.IO.Path]::GetFileName($leaf)) { continue }
            if ($leaf -notmatch '^session-[0-9A-Za-z][0-9A-Za-z._-]*\.json(\.gz)?$') { continue }
            if (-not (Test-Path -LiteralPath $entry.Path -PathType Leaf)) { continue }
            $size = (Get-Item -LiteralPath $entry.Path).Length
            $encrypted = $false
            try {
                $header = New-Object byte[] 5
                $headerStream = [System.IO.File]::OpenRead($entry.Path)
                try { $read = $headerStream.Read($header, 0, 5) } finally { $headerStream.Dispose() }
                if ($read -eq 5 -and [System.Text.Encoding]::ASCII.GetString($header) -eq 'SRDP1') { $encrypted = $true }
            } catch { }
            if ($encrypted) { $encryptedCount++ }
            Copy-Item -LiteralPath $entry.Path -Destination (Join-Path $snapshotStaging $leaf) -Force -ErrorAction Stop
            $manifestSnapshots.Add([pscustomobject]@{
                name       = $leaf
                capturedAt = [string]$entry.Snapshot.capturedAt
                bytes      = [int64]$size
                encrypted  = [bool]$encrypted
            })
            if ($notes.ContainsKey($leaf)) { $manifestNotes[$leaf] = [string]$notes[$leaf] }
            $snapshotCount++
        }

        $manifest = [pscustomobject]@{
            kind       = 'SessionRecoveryRecoveryKit'
            format     = 1
            product    = 'Session Recovery'
            appVersion = $AppVersion
            createdAt  = (Get-Date).ToString('o')
            snapshots  = @($manifestSnapshots.ToArray())
            notes      = $manifestNotes
            exclusions = [pscustomobject]@{
                apps    = @($config.excludeApps)
                folders = @($config.excludeFolders)
                urls    = @($config.excludeUrls)
            }
        }
        $manifestPath = Join-Path $staging 'manifest.json'
        $manifestJson = $manifest | ConvertTo-Json -Depth 8
        [System.IO.File]::WriteAllText($manifestPath, $manifestJson, (New-Object System.Text.UTF8Encoding($false)))

        $readme = @(
            'Session Recovery kit',
            '====================',
            '',
            'This file contains local session snapshots, snapshot notes and exclusion rules.',
            'Snapshot files can contain application names, window titles, folder paths and',
            'browser tab titles and URLs. Treat the kit like a private document.',
            '',
            'Import it from Studio > Recovery Kit. Imported snapshots are marked as',
            'untrusted and ask for confirmation before they restore programs.',
            '',
            'DPAPI-encrypted snapshots can only be read by the Windows account that',
            'created them. The importer skips encrypted entries instead of decrypting them.'
        ) -join "`r`n"
        [System.IO.File]::WriteAllText((Join-Path $staging 'README.txt'), $readme, (New-Object System.Text.UTF8Encoding($false)))

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        # Build the ZIP off to the side. If the user asked for a password, the
        # destination must never briefly hold a plaintext kit.
        $tempZip = Join-Path ([System.IO.Path]::GetTempPath()) ('sr-kit-' + [guid]::NewGuid().ToString('N') + '.zip')
        [System.IO.Compression.ZipFile]::CreateFromDirectory($staging, $tempZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        $bytes = [System.IO.File]::ReadAllBytes($tempZip)
        $protected = $false
        if (-not [string]::IsNullOrEmpty($Password)) {
            $bytes = Protect-SRRecoveryKitBytes -Bytes $bytes -Password $Password
            $protected = $true
        }
        Write-SRBytesAtomic -Path $Destination -Bytes $bytes
        $fileBytes = [int64]$bytes.Length
        Write-SRLog -Message ("Recovery kit exported: {0} ({1} snapshots, {2} notes, protected={3})" -f $Destination, $snapshotCount, $manifestNotes.Count, $protected)
        return [pscustomobject]@{
            Path              = $Destination
            SnapshotCount     = [int]$snapshotCount
            NoteCount         = [int]$manifestNotes.Count
            ExclusionCount    = (@($config.excludeApps).Count + @($config.excludeFolders).Count + @($config.excludeUrls).Count)
            EncryptedCount    = [int]$encryptedCount
            Protected         = [bool]$protected
            Bytes             = [int64]$fileBytes
        }
    } finally {
        if (-not [string]::IsNullOrWhiteSpace([string]$tempZip)) {
            try { Remove-Item -LiteralPath $tempZip -Force -ErrorAction SilentlyContinue } catch { }
        }
        try { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}

function Import-SRRecoveryKit {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string]$Password = ''
    )
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Recovery kit not found: $Path" }
    $source = Get-Item -LiteralPath $Path -ErrorAction Stop
    if ($source.Length -gt 512MB) { throw 'The recovery kit is too large to import (512 MB maximum).' }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = $null
    $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('sr-kit-import-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
    $containerEncrypted = $false
    $importPath = $Path
    try {
        $containerEncrypted = Test-SRRecoveryKitEncrypted -Path $Path
        if ($containerEncrypted) {
            if ([string]::IsNullOrEmpty($Password)) { throw 'This recovery kit is password-protected. Enter its password to import it.' }
            $protectedBytes = [System.IO.File]::ReadAllBytes($Path)
            $zipBytes = Unprotect-SRRecoveryKitBytes -Bytes $protectedBytes -Password $Password
            if ($zipBytes.Length -gt 512MB) { throw 'The decrypted recovery kit is too large to import (512 MB maximum).' }
            $importPath = Join-Path $tempRoot 'kit.zip'
            [System.IO.File]::WriteAllBytes($importPath, $zipBytes)
        }

        $zip = [System.IO.Compression.ZipFile]::OpenRead($importPath)
        if ($zip.Entries.Count -gt 512) { throw 'The recovery kit contains too many entries.' }
        $totalBytes = [int64]0
        $entryMap = @{}
        foreach ($entry in @($zip.Entries)) {
            # Windows ZIP writers may store backslashes. Normalize before any
            # lookup, traversal check or duplicate detection.
            $name = ([string]$entry.FullName).Replace('\', '/')
            if ($name -match '(^|/)\.\.(/|$)' -or $name.StartsWith('/') -or $name -match '^[A-Za-z]:') {
                throw 'The recovery kit contains an unsafe path.'
            }
            $totalBytes += [int64]$entry.Length
            if ($totalBytes -gt 512MB) { throw 'The recovery kit expands to more than 512 MB.' }
            if (-not $entryMap.ContainsKey($name)) { $entryMap[$name] = $entry }
        }

        if (-not $entryMap.ContainsKey('manifest.json')) { throw 'The file is not a Session Recovery kit (manifest.json is missing).' }
        $manifestJson = Read-SRZipTextEntry -Entry $entryMap['manifest.json'] -MaxBytes 1MB
        $manifest = $null
        try { $manifest = $manifestJson | ConvertFrom-Json } catch { throw "The kit manifest is not valid JSON: $($_.Exception.Message)" }
        if ($null -eq $manifest) { throw 'The kit manifest is empty.' }
        $kindProperty = $manifest.PSObject.Properties['kind']
        if ($null -eq $kindProperty -or [string]$kindProperty.Value -ne 'SessionRecoveryRecoveryKit') {
            throw 'The file is not a Session Recovery kit.'
        }
        $formatProperty = $manifest.PSObject.Properties['format']
        if ($null -eq $formatProperty -or [int]$formatProperty.Value -ne 1) {
            throw 'This recovery kit format is not supported.'
        }
        $snapshotProperty = $manifest.PSObject.Properties['snapshots']
        if ($null -eq $snapshotProperty -or $null -eq $snapshotProperty.Value) { throw 'The kit manifest has no snapshot list.' }
        $manifestSnapshots = @($snapshotProperty.Value)
        if ($manifestSnapshots.Count -gt 200) { throw 'The recovery kit lists too many snapshots.' }

        $knownNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($item in $manifestSnapshots) {
            if ($null -eq $item) { continue }
            $nameProperty = $item.PSObject.Properties['name']
            $name = if ($null -ne $nameProperty) { [string]$nameProperty.Value } else { '' }
            if ([string]::IsNullOrWhiteSpace($name) -or $name -ne [System.IO.Path]::GetFileName($name)) {
                throw 'The kit manifest contains an invalid snapshot name.'
            }
            if ($name -notmatch '^session-[0-9A-Za-z][0-9A-Za-z._-]*\.json(\.gz)?$') {
                throw 'The kit manifest contains an unexpected snapshot name.'
            }
            [void]$knownNames.Add($name)
        }

        $config = Get-SRConfig
        $existingApps = @($config.excludeApps | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        $existingFolders = @($config.excludeFolders | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        $existingUrls = @($config.excludeUrls | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })

        $exclusionAdded = 0
        $exclusionsProperty = $manifest.PSObject.Properties['exclusions']
        if ($null -ne $exclusionsProperty -and $null -ne $exclusionsProperty.Value) {
            $categoryMap = @(
                @{ Property = 'excludeApps'; Existing = $existingApps; Values = $null },
                @{ Property = 'excludeFolders'; Existing = $existingFolders; Values = $null },
                @{ Property = 'excludeUrls'; Existing = $existingUrls; Values = $null }
            )
            $mapping = @{ apps = 0; folders = 1; urls = 2 }
            foreach ($key in @($mapping.Keys)) {
                $category = $categoryMap[$mapping[$key]]
                $property = $exclusionsProperty.Value.PSObject.Properties[$key]
                if ($null -eq $property -or $null -eq $property.Value) { continue }
                $values = @($property.Value | Select-Object -First 200)
                $current = @($category.Existing)
                foreach ($value in $values) {
                    $text = [string]$value
                    if ([string]::IsNullOrWhiteSpace($text)) { continue }
                    if ($text.Length -gt 512) { continue }
                    if ([regex]::IsMatch($text, '[\x00-\x1F]')) { continue }
                    if ($current -notcontains $text) {
                        $current += $text
                        $exclusionAdded++
                    }
                }
                $categoryMap[$mapping[$key]].Existing = @($current)
            }
            $config.excludeApps = @($categoryMap[0].Existing)
            $config.excludeFolders = @($categoryMap[1].Existing)
            $config.excludeUrls = @($categoryMap[2].Existing)
        }

        $notes = ConvertTo-SRNoteTable -Value $config.snapshotNotes
        $manifestNotes = $null
        $notesProperty = $manifest.PSObject.Properties['notes']
        if ($null -ne $notesProperty) { $manifestNotes = ConvertTo-SRNoteTable -Value $notesProperty.Value }
        if ($null -eq $manifestNotes) { $manifestNotes = @{} }

        $imported = 0
        $skipped = 0
        $encryptedSkipped = 0
        $notesAdded = 0
        $errors = New-Object System.Collections.Generic.List[string]
        $importedMap = @{}
        $snapshotTemp = Join-Path $tempRoot 'snapshots'
        New-Item -ItemType Directory -Path $snapshotTemp -Force | Out-Null

        foreach ($name in @($knownNames)) {
            $entryName = 'snapshots/' + $name
            if (-not $entryMap.ContainsKey($entryName)) { $skipped++; continue }
            $entry = $entryMap[$entryName]
            if ([int64]$entry.Length -gt 32MB) { $skipped++; $errors.Add(('{0}: entry is too large.' -f $name)); continue }
            $tempFile = Join-Path $snapshotTemp $name
            try {
                [void](Copy-SRZipEntryToFile -Entry $entry -Path $tempFile -MaxBytes 32MB)
                $bytes = [System.IO.File]::ReadAllBytes($tempFile)
                if ($bytes.Length -ge 5 -and [System.Text.Encoding]::ASCII.GetString($bytes, 0, 5) -eq 'SRDP1') {
                    $encryptedSkipped++
                    $skipped++
                    continue
                }
                $importSource = $tempFile
                if ($name -like '*.gz') {
                    # Kits are portable: decompress gzip snapshots before the
                    # normal import validation so another PC can read them.
                    $plainPath = Join-Path $snapshotTemp (($name -replace '\.gz$', '') + '.import')
                    $inputStream = New-Object System.IO.MemoryStream (,$bytes)
                    $outputStream = $null
                    $gzip = $null
                    try {
                        $outputStream = [System.IO.File]::Open($plainPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
                        $gzip = New-Object System.IO.Compression.GZipStream($inputStream, [System.IO.Compression.CompressionMode]::Decompress)
                        $buffer = New-Object byte[] 81920
                        $written = 0
                        while (($read = $gzip.Read($buffer, 0, $buffer.Length)) -gt 0) {
                            $written += $read
                            if ($written -gt 32MB) { throw 'The decompressed snapshot is too large.' }
                            $outputStream.Write($buffer, 0, $read)
                        }
                    } finally {
                        if ($null -ne $gzip) { $gzip.Dispose() }
                        if ($null -ne $outputStream) { $outputStream.Dispose() }
                        $inputStream.Dispose()
                    }
                    $importSource = $plainPath
                }
                $target = Import-SRSnapshotFile -Path $importSource
                $targetName = Split-Path -Leaf $target
                $importedMap[$name] = $targetName
                if ($manifestNotes.ContainsKey($name)) {
                    $note = [string]$manifestNotes[$name]
                    if (-not [string]::IsNullOrWhiteSpace($note) -and $note.Length -le 500) {
                        if (-not $notes.ContainsKey($targetName)) {
                            $notes[$targetName] = $note
                            $notesAdded++
                        }
                    }
                }
                $imported++
            } catch {
                $skipped++
                $errors.Add(('{0}: {1}' -f $name, $_.Exception.Message))
            } finally {
                try { if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue } } catch { }
            }
        }

        $config.snapshotNotes = $notes
        Save-SRConfig -Config $config
        Write-SRLog -Message ("Recovery kit imported: {0} snapshot(s), {1} exclusion(s), {2} note(s), {3} skipped." -f $imported, $exclusionAdded, $notesAdded, $skipped)
        return [pscustomobject]@{
            Imported          = [int]$imported
            Skipped           = [int]$skipped
            EncryptedSkipped  = [int]$encryptedSkipped
            ExclusionsAdded   = [int]$exclusionAdded
            NotesAdded        = [int]$notesAdded
            ContainerEncrypted = [bool]$containerEncrypted
            Errors            = @($errors.ToArray())
        }
    } finally {
        if ($null -ne $zip) { $zip.Dispose() }
        try { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}

# ---------------------------------------------------------------------------
# Recovery insights
# ---------------------------------------------------------------------------

function Get-SRRecoveryInsights {
    param(
        [object[]]$Entries = $null,
        $Config = $null
    )
    if ($null -eq $Entries) { $Entries = @(Get-SRSnapshots) }
    if ($null -eq $Config) { $Config = Get-SRConfig }

    $appCounts = @{}
    $siteCounts = @{}
    $storageBytes = [int64]0
    $tabCaptures = 0
    $appCaptures = 0
    $oldest = $null
    $newest = $null
    $importedCount = 0

    foreach ($entry in @($Entries)) {
        if ($null -eq $entry) { continue }
        if ($null -eq $oldest -or $entry.CapturedAt -lt $oldest) { $oldest = $entry.CapturedAt }
        if ($null -eq $newest -or $entry.CapturedAt -gt $newest) { $newest = $entry.CapturedAt }
        try { $storageBytes += (Get-Item -LiteralPath $entry.Path).Length } catch { }
        $snapshot = $entry.Snapshot
        if ($null -eq $snapshot) { continue }
        $importedProperty = $snapshot.PSObject.Properties['imported']
        if ($null -ne $importedProperty) {
            try { if ([bool]$importedProperty.Value) { $importedCount++ } } catch { }
        }
        foreach ($app in @($snapshot.apps)) {
            if ($null -eq $app) { continue }
            $name = ''
            $displayProperty = $app.PSObject.Properties['displayName']
            if ($null -ne $displayProperty) { $name = [string]$displayProperty.Value }
            if ([string]::IsNullOrWhiteSpace($name)) {
                $nameProperty = $app.PSObject.Properties['name']
                if ($null -ne $nameProperty) { $name = [string]$nameProperty.Value }
            }
            if ([string]::IsNullOrWhiteSpace($name)) {
                $exeProperty = $app.PSObject.Properties['exe']
                if ($null -ne $exeProperty) { $name = Split-Path -Leaf ([string]$exeProperty.Value) }
            }
            if ([string]::IsNullOrWhiteSpace($name)) { continue }
            $appCaptures++
            $key = $name.ToLowerInvariant()
            if ($appCounts.ContainsKey($key)) { $appCounts[$key]++ } else { $appCounts[$key] = 1 }
        }
        foreach ($browser in @($snapshot.browsers)) {
            if ($null -eq $browser) { continue }
            foreach ($profile in @($browser.profiles)) {
                if ($null -eq $profile) { continue }
                foreach ($tab in @($profile.tabs)) {
                    if ($null -eq $tab) { continue }
                    $tabCaptures++
                    $urlProperty = $tab.PSObject.Properties['url']
                    $url = if ($null -ne $urlProperty) { [string]$urlProperty.Value } else { '' }
                    if ([string]::IsNullOrWhiteSpace($url)) { continue }
                    $uri = $null
                    if (-not [System.Uri]::TryCreate($url, [System.UriKind]::Absolute, [ref]$uri)) { continue }
                    if ($uri.Scheme -ne 'http' -and $uri.Scheme -ne 'https') { continue }
                    $hostName = ([string]$uri.Host).ToLowerInvariant().Trim()
                    if ([string]::IsNullOrWhiteSpace($hostName)) { continue }
                    if ($siteCounts.ContainsKey($hostName)) { $siteCounts[$hostName]++ } else { $siteCounts[$hostName] = 1 }
                }
            }
        }
    }

    $topApps = @($appCounts.GetEnumerator() |
        Sort-Object -Property @{ Expression = { [int]$_.Value } }, @{ Expression = { [string]$_.Key } } -Descending |
        Select-Object -First 5 | ForEach-Object {
            [pscustomobject]@{ Name = [string]$_.Key; Count = [int]$_.Value }
        })
    $topSites = @($siteCounts.GetEnumerator() |
        Sort-Object -Property @{ Expression = { [int]$_.Value } }, @{ Expression = { [string]$_.Key } } -Descending |
        Select-Object -First 5 | ForEach-Object {
            [pscustomobject]@{ Name = [string]$_.Key; Count = [int]$_.Value }
        })

    $pinned = @($Config.pinnedSnapshots | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }).Count
    $noteTable = ConvertTo-SRNoteTable -Value $Config.snapshotNotes
    $noteCount = 0
    foreach ($entry in @($Entries)) {
        if ($null -ne $entry -and $noteTable.ContainsKey((Split-Path -Leaf $entry.Path))) { $noteCount++ }
    }

    $spanDays = 0
    if ($null -ne $oldest -and $null -ne $newest) { $spanDays = [Math]::Max(0, [Math]::Round(($newest - $oldest).TotalDays, 1)) }
    $averageBytes = 0
    if (@($Entries).Count -gt 0) { $averageBytes = [int64]($storageBytes / @($Entries).Count) }

    return [pscustomobject]@{
        SnapshotCount  = @($Entries).Count
        OldestAt       = if ($null -ne $oldest) { ([datetime]$oldest).ToString('o') } else { $null }
        NewestAt       = if ($null -ne $newest) { ([datetime]$newest).ToString('o') } else { $null }
        SpanDays       = [double]$spanDays
        StorageBytes   = [int64]$storageBytes
        AverageBytes   = [int64]$averageBytes
        AppCaptures    = [int]$appCaptures
        UniqueApps     = [int]$appCounts.Count
        TabCaptures    = [int]$tabCaptures
        UniqueSites    = [int]$siteCounts.Count
        PinnedCount    = [int]$pinned
        NoteCount      = [int]$noteCount
        ImportedCount  = [int]$importedCount
        TopApps        = @($topApps)
        TopSites       = @($topSites)
    }
}

# ---------------------------------------------------------------------------
# Application updates
# ---------------------------------------------------------------------------

$script:SRUpdateRepository = 'Bilalmesk/session-recovery'
$script:SRUpdateUserAgent = 'SessionRecovery-Updater'

function ConvertTo-SRVersion {
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return $null }
    $clean = $Value.Trim()
    if ($clean -match '^[vV]?(\d+\.\d+\.\d+(?:\.\d+)?)') {
        try { return [version]$matches[1] } catch { return $null }
    }
    return $null
}

function Hide-SRConsoleWindow {
    # A restore prompt launched by an old scheduled task can briefly own a
    # conhost window even when PowerShell was started with -WindowStyle Hidden.
    # Hide it as soon as the script runs; the native host has no console at all.
    if (-not [string]::IsNullOrWhiteSpace($env:SESSIONRECOVERY_HOST)) { return }
    try {
        if (-not ('SessionRecovery.ConsoleWindow' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace SessionRecovery
{
    public static class ConsoleWindow
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        public static void Hide()
        {
            IntPtr handle = GetConsoleWindow();
            if (handle != IntPtr.Zero) { ShowWindow(handle, 0); }
        }
    }
}
'@
        }
        [SessionRecovery.ConsoleWindow]::Hide()
    } catch { }
}

function Get-SRUpdateInfo {
    param([string]$CurrentVersion = '0.0.0')
    $current = ConvertTo-SRVersion -Value $CurrentVersion
    if ($null -eq $current) {
        return [pscustomobject]@{ Ok = $false; Error = "Current version '$CurrentVersion' is invalid." }
    }

    $release = $null
    try {
        # The repository is public: the updater deliberately uses the
        # unauthenticated GitHub API and never reads or forwards local tokens.
        $headers = @{
            'User-Agent' = $script:SRUpdateUserAgent
            'Accept'     = 'application/vnd.github+json'
        }
        $uri = 'https://api.github.com/repos/{0}/releases/latest' -f $script:SRUpdateRepository
        $release = Invoke-RestMethod -Uri $uri -Headers $headers -TimeoutSec 45 -ErrorAction Stop
    } catch {
        return [pscustomobject]@{
            Ok    = $false
            Error = ('Could not check GitHub Releases: ' + $_.Exception.Message)
            Hint  = 'Check your internet connection and try again. The release repository is public; no GitHub sign-in is needed.'
        }
    }

    try {
        $tag = [string]$release.tag_name
        $latest = ConvertTo-SRVersion -Value $tag
        if ($null -eq $latest) { throw "Release tag '$tag' is not a version number." }
        $assets = @($release.assets)
        $msi = @($assets | Where-Object { $_.name -match '(?i)^SessionRecovery-.+\.msi$' } | Select-Object -First 1)
        $sha = @($assets | Where-Object { $_.name -match '(?i)^SessionRecovery-.+\.msi\.sha256$' } | Select-Object -First 1)
        return [pscustomobject]@{
            Ok             = $true
            CurrentVersion = $current.ToString()
            LatestVersion  = $latest.ToString()
            Version        = $latest.ToString()
            HasUpdate      = ($latest -gt $current)
            Tag            = $tag
            Name           = [string]$release.name
            Notes          = [string]$release.body
            ReleaseUrl     = [string]$release.html_url
            PublishedAt    = [string]$release.published_at
            MsiName        = if ($msi.Count -gt 0) { [string]$msi[0].name } else { '' }
            MsiDownloadUrl = if ($msi.Count -gt 0) { [string]$msi[0].browser_download_url } else { '' }
            ShaName        = if ($sha.Count -gt 0) { [string]$sha[0].name } else { '' }
            ShaDownloadUrl = if ($sha.Count -gt 0) { [string]$sha[0].browser_download_url } else { '' }
            Source         = 'api'
        }
    } catch {
        return [pscustomobject]@{ Ok = $false; Error = $_.Exception.Message }
    }
}

function Get-SRUpdateSignature {
    param([Parameter(Mandatory = $true)][string]$Path)
    $result = [pscustomobject]@{
        Signed = $false
        Status = 'Unknown'
        Signer = ''
    }
    try {
        $signature = Get-AuthenticodeSignature -FilePath $Path -ErrorAction Stop
        $result.Status = [string]$signature.Status
        if ($signature.Status -eq [System.Management.Automation.SignatureStatus]::Valid -and $null -ne $signature.SignerCertificate) {
            $result.Signed = $true
            $result.Signer = [string]$signature.SignerCertificate.Subject
        }
    } catch {
        $result.Status = 'Unavailable'
    }
    return $result
}

function Save-SRUpdate {
    param(
        [Parameter(Mandatory = $true)][string]$UpdateJson,
        [string]$Destination = ''
    )
    $ProgressPreference = 'SilentlyContinue'
    try {
        $update = $UpdateJson | ConvertFrom-Json
        $msiName = [string]$update.MsiName
        $shaName = [string]$update.ShaName
        if ([string]::IsNullOrWhiteSpace($msiName) -or [string]::IsNullOrWhiteSpace($shaName)) {
            throw 'The release does not include both the MSI and its SHA256 file.'
        }
        # Asset names come from a remote release document. Keep them leaf
        # names so a tampered or malformed release cannot write outside the
        # updates folder (for example into Startup) through path traversal.
        foreach ($name in @($msiName, $shaName)) {
            if ($name -ne [System.IO.Path]::GetFileName($name) -or $name -match '[\\/:*?"<>|]' -or $name -match '[\x00-\x1F]') {
                throw 'The release asset name is not a safe file name.'
            }
        }
        if ($msiName -notmatch '(?i)^SessionRecovery-.+\.msi$') {
            throw 'The release MSI asset name is not valid.'
        }
        if ($shaName -notmatch '(?i)^SessionRecovery-.+\.msi\.sha256$') {
            throw 'The release SHA256 asset name is not valid.'
        }
        $version = [string]$update.Version
        $safeVersion = ($version -replace '[^0-9A-Za-z._-]', '_')
        if ([string]::IsNullOrWhiteSpace($Destination)) {
            $Destination = Join-Path (Get-SRRoot) ('updates\' + $safeVersion)
        }
        New-Item -ItemType Directory -Path $Destination -Force | Out-Null
        $msiPath = Join-Path $Destination $msiName
        $shaPath = Join-Path $Destination $shaName

        # Public release: download the browser asset URLs without any GitHub
        # token. A token would add nothing here and used to be forwarded by
        # Windows PowerShell on redirects.
        $headers = @{
            'User-Agent' = $script:SRUpdateUserAgent
            'Accept'     = 'application/octet-stream'
        }

        $msiUrl = [string]$update.MsiDownloadUrl
        $shaUrl = [string]$update.ShaDownloadUrl
        foreach ($url in @($msiUrl, $shaUrl)) {
            if ($url -notmatch '^https://(api\.github\.com|github\.com)/') { throw 'The update download URL is not a trusted GitHub URL.' }
        }

        Invoke-WebRequest -Uri $shaUrl -Headers $headers -OutFile $shaPath -UseBasicParsing -TimeoutSec 120 -ErrorAction Stop
        Invoke-WebRequest -Uri $msiUrl -Headers $headers -OutFile $msiPath -UseBasicParsing -TimeoutSec 240 -ErrorAction Stop

        $expected = ([string](Get-Content -LiteralPath $shaPath -Raw -ErrorAction Stop)).Trim()
        $match = [regex]::Match($expected, '(?i)\b[0-9a-f]{64}\b')
        if (-not $match.Success) { throw 'The release SHA256 file is not valid.' }
        $expectedHash = $match.Value.ToUpperInvariant()
        $actualHash = (Get-FileHash -LiteralPath $msiPath -Algorithm SHA256 -ErrorAction Stop).Hash.ToUpperInvariant()
        if ($actualHash -ne $expectedHash) {
            Remove-Item -LiteralPath $msiPath -Force -ErrorAction SilentlyContinue
            throw 'The downloaded MSI failed SHA256 verification.'
        }
        $signature = Get-SRUpdateSignature -Path $msiPath
        if (-not $signature.Signed) {
            Write-SRLog -Level WARN -Message 'The downloaded update is not digitally signed. SHA256 matched the release file, which detects corruption but cannot prove who built the release. The installer will show an unsigned-build warning before it runs.'
        }
        return [pscustomobject]@{
            Ok              = $true
            MsiPath         = $msiPath
            Sha256          = $actualHash
            Signed          = [bool]$signature.Signed
            SignatureStatus = [string]$signature.Status
            Signer          = [string]$signature.Signer
            Version         = $version
            ReleaseUrl      = [string]$update.ReleaseUrl
        }
    } catch {
        return [pscustomobject]@{ Ok = $false; Error = $_.Exception.Message }
    }
}

function Repair-SRLegacyTasks {
    # Older installers created logon tasks that launched Windows PowerShell
    # directly. Those tasks can flash a console even with -WindowStyle Hidden.
    # Point them at the native GUI host instead, preserving triggers/settings.
    $hostPath = [string]$env:SESSIONRECOVERY_HOST_EXE
    if ([string]::IsNullOrWhiteSpace($hostPath) -or -not (Test-Path -LiteralPath $hostPath)) {
        $candidate = Join-Path $env:LOCALAPPDATA 'SessionRecovery\app\SessionRecovery.exe'
        if (Test-Path -LiteralPath $candidate) { $hostPath = $candidate }
    }
    if ([string]::IsNullOrWhiteSpace($hostPath) -or -not (Test-Path -LiteralPath $hostPath)) { return @() }
    $workingDirectory = Split-Path -Parent $hostPath
    $repaired = New-Object System.Collections.Generic.List[string]
    $definitions = @(
        @{ Name = 'SessionRecovery-Snapshot'; Argument = '--snapshot-quiet'; Marker = 'Save-Session|RunHidden' },
        @{ Name = 'SessionRecovery-RestorePrompt'; Argument = '--restore-prompt'; Marker = 'Restore-Session' }
    )
    foreach ($definition in $definitions) {
        $name = [string]$definition.Name
        try {
            $task = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
            if ($null -eq $task) { continue }
            $actions = @($task.Actions)
            $needsRepair = $false
            foreach ($action in $actions) {
                $execute = [string]$action.Execute
                $arguments = [string]$action.Arguments
                if ($execute -match '(?i)powershell(?:\.exe)?$|wscript(?:\.exe)?$' -and $arguments -match ('(?i)' + $definition.Marker)) {
                    $needsRepair = $true
                }
                if ($name -eq 'SessionRecovery-Snapshot' -and $execute -match '(?i)SessionRecovery\.exe$' -and $arguments -match '(?i)--snapshot(?!-quiet)') {
                    $needsRepair = $true
                }
            }
            if (-not $needsRepair) { continue }
            $newAction = New-ScheduledTaskAction -Execute $hostPath -Argument $definition.Argument -WorkingDirectory $workingDirectory
            Set-ScheduledTask -TaskName $name -Action $newAction -ErrorAction Stop | Out-Null
            $repaired.Add($name)
            Write-SRLog -Message "Repaired legacy scheduled task $name to use the native host."
        } catch {
            Write-SRLog -Level WARN -Message "Could not repair scheduled task ${name}: $($_.Exception.Message)"
        }
    }
    return $repaired.ToArray()
}

function Start-SRUpdateInstall {
    param([Parameter(Mandatory = $true)][string]$MsiPath)
    if (-not (Test-Path -LiteralPath $MsiPath -PathType Leaf)) {
        throw "Update package not found: $MsiPath"
    }
    # Every instance of the app that Windows Installer might find in use has
    # to be gone before msiexec starts. The current Studio is one of those
    # instances, so it cannot kill itself and then run the installer. Start a
    # detached helper first; the helper waits for this process to exit, stops
    # the remaining tray/task instances, and then runs msiexec.
    try {
        @('SessionRecovery-Snapshot', 'SessionRecovery-RestorePrompt') | ForEach-Object {
            try { Stop-ScheduledTask -TaskName $_ -ErrorAction Stop } catch { }
        }
    } catch { }
    # Older downloads are never revisited; without this the updates folder
    # grows by one MSI per release forever.
    try {
        $updatesRoot = Join-Path (Get-SRRoot) 'updates'
        if (Test-Path -LiteralPath $updatesRoot) {
            foreach ($stale in @(Get-ChildItem -LiteralPath $updatesRoot -Directory -ErrorAction SilentlyContinue)) {
                if ($MsiPath.StartsWith($stale.FullName, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
                Remove-Item -LiteralPath $stale.FullName -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    } catch { }

    $encodedMsi = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($MsiPath))
    $helper = @"
`$ErrorActionPreference = 'SilentlyContinue'
`$targetPid = $PID
`$deadline = (Get-Date).AddSeconds(45)
while ((Get-Date) -lt `$deadline) {
    if (-not (Get-Process -Id `$targetPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 250
}
if (Get-Process -Id `$targetPid -ErrorAction SilentlyContinue) { Stop-Process -Id `$targetPid -Force }
Get-Process -Name 'SessionRecovery' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
`$msi = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('$encodedMsi'))
`$arguments = '/i "' + `$msi.Replace('"', '\"') + '" /passive /norestart REBOOT=ReallySuppress'
Start-Process -FilePath 'msiexec.exe' -ArgumentList `$arguments
"@
    $encodedHelper = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($helper))
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $powershell)) { $powershell = 'powershell.exe' }
    return (Start-Process -FilePath $powershell -ArgumentList @(
        '-NoProfile', '-WindowStyle', 'Hidden', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encodedHelper
    ) -WindowStyle Hidden -PassThru)
}

function Get-SRScheduledTaskStatus {
    param(
        [string[]]$TaskName = @('SessionRecovery-Snapshot', 'SessionRecovery-RestorePrompt')
    )

    # Schedule.Service is significantly faster than Get-ScheduledTask and works
    # on the Studio UI thread. Only enabled, non-disabled tasks count as active
    # protection so a disabled task does not block the tray snapshot owner.
    $results = New-Object System.Collections.Generic.List[object]
    $service = $null
    $folder = $null
    try {
        $service = New-Object -ComObject Schedule.Service
        $service.Connect()
        $folder = $service.GetFolder('\')
        foreach ($name in @($TaskName)) {
            $task = $null
            try {
                $task = $folder.GetTask([string]$name)
                $stateCode = [int]$task.State
                $state = switch ($stateCode) {
                    1 { 'Disabled' }
                    2 { 'Queued' }
                    3 { 'Ready' }
                    4 { 'Running' }
                    default { 'Unknown' }
                }
                $enabled = $true
                try { $enabled = [bool]$task.Enabled } catch { $enabled = ($stateCode -ne 1) }
                $results.Add([pscustomobject]@{
                    Name      = [string]$name
                    State     = [string]$state
                    StateCode = [int]$stateCode
                    Enabled   = [bool]$enabled
                    Active    = [bool]($enabled -and $stateCode -ne 1)
                })
            } catch {
                # A missing task is not an error; simply leave it out.
            } finally {
                if ($null -ne $task) {
                    try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($task) } catch { }
                }
            }
        }
    } catch {
    } finally {
        if ($null -ne $folder) {
            try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($folder) } catch { }
        }
        if ($null -ne $service) {
            try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($service) } catch { }
        }
    }
    return $results.ToArray()
}

function Get-SRTerminalCaptureStatus {
    # Explains whether Windows Terminal tabs can be captured, and why not.
    # Verified on a real install: state.json holds only generatedProfiles and
    # does not gain persistedWindowLayouts during a session or on a clean
    # exit unless firstWindowPreference is persistedWindowLayout (it
    # defaults to defaultProfile). Surfacing that beats a debug log line.
    $result = [pscustomobject]@{
        Supported       = $false
        StatePath       = ''
        StateExists     = $false
        TabsInState     = 0
        PreferenceValue = ''
        Reason          = ''
        ReasonKey       = ''
        ReasonArg       = $null
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState'),
        (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState'),
        (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminalCanary_8wekyb3d8bbwe\LocalState'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\LocalState')
    )
    $stateDir = $null
    foreach ($dir in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $dir 'state.json')) { $stateDir = $dir; break }
    }
    if ($null -eq $stateDir) {
        $result.ReasonKey = 'DiagTerminalUnavailable'
        $result.Reason = 'Windows Terminal is not installed, so it has no tabs to capture.'
        return $result
    }

    $result.Supported = $true
    $result.StatePath = Join-Path $stateDir 'state.json'
    $result.StateExists = $true

    # Read the preference so the explanation can name the exact setting.
    try {
        $settingsPath = Join-Path $stateDir 'settings.json'
        if (Test-Path -LiteralPath $settingsPath) {
            $settings = Get-Content -LiteralPath $settingsPath -Raw -ErrorAction Stop | ConvertFrom-Json
            $preference = $settings.PSObject.Properties['firstWindowPreference']
            if ($null -ne $preference -and $null -ne $preference.Value) { $result.PreferenceValue = [string]$preference.Value }
        }
    } catch { }

    try {
        $terminal = @(Get-SRDevWorkspaces | Where-Object { [string]$_.kind -eq 'terminal' })
        if ($terminal.Count -gt 0) {
            $tabs = @($terminal[0].tabs)
            if ($tabs.Count -gt 0) {
                $result.TabsInState = $tabs.Count
                $result.ReasonKey = 'DiagTerminalCapturing'
                $result.ReasonArg = $tabs.Count
                $result.Reason = ('Capturing {0} terminal tab(s) from the saved layout.' -f $tabs.Count)
                return $result
            }
        }
    } catch { }

    if ($result.PreferenceValue -eq 'persistedWindowLayout') {
        $result.ReasonKey = 'DiagTerminalSavedLayout'
        $result.Reason = 'Windows Terminal writes window layouts when a window closes, so a crash leaves no tabs on disk. Tabs still present at the last clean close are captured.'
    } elseif ([string]::IsNullOrWhiteSpace($result.PreferenceValue)) {
        $result.ReasonKey = 'DiagTerminalPreferenceUnset'
        $result.Reason = 'Terminal tabs are not captured: Windows Terminal saves window layouts only when firstWindowPreference is persistedWindowLayout, and it is unset (defaults to defaultProfile).'
    } else {
        $result.ReasonKey = 'DiagTerminalPreferenceOther'
        $result.ReasonArg = $result.PreferenceValue
        $result.Reason = ('Terminal tabs are not captured: firstWindowPreference is "{0}". Set it to persistedWindowLayout to save window layouts.' -f $result.PreferenceValue)
    }
    return $result
}

function Get-SREstimatedSnapshotStorage {
    # Rough long-run snapshot count and size for the configured retention.
    # Tiers keep history that flat retention would have deleted, so the
    # default disk footprint goes up on upgrade; showing the estimate next
    # to the setting means that is never a surprise.
    param(
        [object]$Config = $null,
        [int64]$AverageSnapshotBytes = 0
    )
    if ($null -eq $Config) { $Config = Get-SRConfig }
    $settings = Get-SRRetentionSettings -Config $Config
    if ($AverageSnapshotBytes -le 0) {
        # Measure what is already on disk; fall back to a conservative
        # per-snapshot estimate when there is nothing to measure.
        try {
            $files = @(Get-SRSnapshotFiles)
            if ($files.Count -gt 0) {
                $total = [int64]0
                foreach ($file in $files) { $total += [int64]$file.Length }
                $AverageSnapshotBytes = [int64]($total / $files.Count)
            }
        } catch { }
    }
    if ($AverageSnapshotBytes -le 0) { $AverageSnapshotBytes = 8000 }

    $recent = $settings.Keep
    $hourly = if ($settings.Tiered) { $settings.HourlyDays * 24 } else { 0 }
    $daily = if ($settings.Tiered) { $settings.DailyDays } else { 0 }
    $total = [int64]($recent + $hourly + $daily)
    if ($total -lt 1) { $total = 1 }

    return [pscustomobject]@{
        RecentCount  = $recent
        HourlyCount  = $hourly
        DailyCount   = $daily
        TotalCount   = $total
        AverageBytes = $AverageSnapshotBytes
        TotalBytes   = [int64]($total * $AverageSnapshotBytes)
        TotalMB      = [math]::Round(($total * $AverageSnapshotBytes) / 1MB, 1)
    }
}

function Get-SRDiagnostics {
    $root = Get-SRRoot
    $snapshotDir = Get-SRSnapshotDirectory
    $logDir = Get-SRLogDirectory
    $configPath = Get-SRConfigPath

    # A persistent pause stops every automatic snapshot, so Diagnostics must
    # report it. A failure to read the marker must never break the report.
    $pauseState = [pscustomobject]@{ Paused = $false; PausedAt = $null; ResumeAt = $null }
    try { $pauseState = Get-SRSnapshotPause } catch { }

    $config = Get-SRConfig
    $configValid = $true
    $configError = $null
    if (Test-Path -LiteralPath $configPath) {
        try {
            Get-Content -LiteralPath $configPath -Raw -ErrorAction Stop | ConvertFrom-Json | Out-Null
        } catch {
            $configValid = $false
            $configError = $_.Exception.Message
        }
    }

    # Diagnostics only needs the newest snapshot. Parsing the whole timeline
    # was the slowest part of this check on long-running installs.
    $snapshotFiles = @(Get-ChildItem -LiteralPath $snapshotDir -Filter 'session-*.json*' -File -ErrorAction SilentlyContinue |
        Sort-Object -Property LastWriteTime -Descending)
    $snapshotCount = $snapshotFiles.Count
    $latestPath = $null
    $latestAt = $null
    $latestAgeMinutes = $null
    if ($snapshotFiles.Count -gt 0) {
        $latestFile = $snapshotFiles[0]
        $latestPath = [string]$latestFile.FullName
        $latestCaptured = $latestFile.LastWriteTime
        try {
            # Reading just the head of the file is much cheaper than parsing a
            # potentially large snapshot JSON only to read one timestamp.
            # Gzip files fall back to a full read (they are small anyway).
            $nameLower = $latestFile.Name.ToLowerInvariant()
            if ($nameLower.EndsWith('.gz')) {
                $latestSnapshot = Read-SRSnapshotFile -Path $latestFile.FullName
                if (-not [string]::IsNullOrWhiteSpace([string]$latestSnapshot.capturedAt)) {
                    $latestCaptured = [DateTimeOffset]::Parse(
                        [string]$latestSnapshot.capturedAt,
                        [System.Globalization.CultureInfo]::InvariantCulture).LocalDateTime
                }
                $latestAt = $latestCaptured.ToString('o')
                $latestAgeMinutes = [Math]::Round(((Get-Date) - $latestCaptured).TotalMinutes, 1)
                $latestPath = [string]$latestFile.FullName
            }
            $stream = [System.IO.File]::OpenText($latestFile.FullName)
            try {
                $chunk = New-Object System.Text.StringBuilder
                $buffer = New-Object char[] 4096
                while ($chunk.Length -lt 4096) {
                    $read = $stream.Read($buffer, 0, $buffer.Length)
                    if ($read -le 0) { break }
                    [void]$chunk.Append($buffer, 0, $read)
                }
                $match = [regex]::Match($chunk.ToString(), '"capturedAt"\s*:\s*"([^"]+)"')
                if ($match.Success) {
                    $latestCaptured = [DateTimeOffset]::Parse(
                        $match.Groups[1].Value,
                        [System.Globalization.CultureInfo]::InvariantCulture).LocalDateTime
                }
            } finally { $stream.Dispose() }
        } catch { }
        $latestAt = $latestCaptured.ToString('o')
        $latestAgeMinutes = [Math]::Round(((Get-Date) - $latestCaptured).TotalMinutes, 1)
    }

    $snapshotBytes = [int64]0
    if ($snapshotFiles.Count -gt 0) {
        $measured = $snapshotFiles | Measure-Object -Property Length -Sum
        if ($null -ne $measured.Sum) { $snapshotBytes = [int64]$measured.Sum }
    }

    $tasks = @(Get-SRScheduledTaskStatus -TaskName @('SessionRecovery-Snapshot', 'SessionRecovery-RestorePrompt'))
    $activeTasks = @($tasks | Where-Object { $_.Active })

    $watcherPids = @()
    $trayPids = @()
    $nativeProcesses = @(Get-Process -Name 'SessionRecovery' -ErrorAction SilentlyContinue)
    if ($nativeProcesses.Count -gt 0) {
        try {
            $trayPids = @(Get-CimInstance Win32_Process -Filter "Name='SessionRecovery.exe'" -ErrorAction SilentlyContinue | Where-Object {
                $_.CommandLine -and ($_.CommandLine -match '(?i)--tray')
            } | ForEach-Object { [int]$_.ProcessId })
        } catch { }
    }

    # Legacy PowerShell tray/watcher processes only need a slow CIM lookup when
    # no native tray and no active scheduled task already explains the mode.
    if ($trayPids.Count -eq 0 -and $activeTasks.Count -eq 0) {
        try {
            $legacyProcesses = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue | Where-Object {
                $_.CommandLine -and ($_.CommandLine -match '(?i)Watch-Session\.ps1|Tray-SessionRecovery\.ps1')
            })
            foreach ($process in $legacyProcesses) {
                if ($process.CommandLine -match '(?i)Tray-SessionRecovery\.ps1') {
                    $trayPids += [int]$process.ProcessId
                } else {
                    $watcherPids += [int]$process.ProcessId
                }
            }
        } catch { }
    }

    $browsers = New-Object System.Collections.Generic.List[object]
    try {
        $definitions = @(Get-SRBrowserDefinitions)
        $browserNames = @($definitions | ForEach-Object { $_.processNames } | Sort-Object -Unique)
        $browserProcessMap = @{}
        foreach ($process in @(Get-Process -Name $browserNames -ErrorAction SilentlyContinue)) {
            $executablePath = ''
            try { $executablePath = [string]$process.Path } catch { }
            $browserProcessMap[[int]$process.Id] = [pscustomobject]@{
                ProcessId      = [int]$process.Id
                Name           = [string]$process.ProcessName
                ExecutablePath = $executablePath
                CommandLine    = ''
            }
        }
        foreach ($definition in $definitions) {
            try {
                $exe = Resolve-SRBrowserExe -Definition $definition -ProcessMap $browserProcessMap
                if (-not [string]::IsNullOrWhiteSpace([string]$exe)) {
                    $browsers.Add([pscustomobject]@{
                        Name = [string]$definition.name
                        Key  = [string]$definition.key
                        Exe  = [string]$exe
                    })
                }
            } catch { }
        }
    } catch { }

    $logPath = Join-Path $logDir 'session-recovery.log'
    $recentLog = @()
    if (Test-Path -LiteralPath $logPath) {
        try {
            $recentLog = @(Get-Content -LiteralPath $logPath -Tail 8 -ErrorAction Stop | ForEach-Object { [string]$_ })
        } catch { }
    }

    $scheduleMode = 'Not running'
    if ($activeTasks.Count -gt 0) {
        $scheduleMode = if ($trayPids.Count -gt 0) { 'Scheduled tasks + tray' } else { 'Scheduled tasks' }
    } elseif ($trayPids.Count -gt 0) {
        $scheduleMode = 'Background tray'
    } elseif ($watcherPids.Count -gt 0) {
        $scheduleMode = 'Startup watcher'
    }

    $installed = Test-Path -LiteralPath (Join-Path $root 'app\SessionRecovery.psm1')
    $shutdown = Get-SRLastShutdownReason

    $storageHealth = Get-SRStorageHealth
    $lastRestore = @()
    try { $lastRestore = @(Get-SRRestoreHistory -Limit 1) } catch { }
    $lastRestoreEntry = if ($lastRestore.Count -gt 0) { $lastRestore[0] } else { $null }
    $inventory = Get-SRSnapshotInventory -Files $snapshotFiles
    $latestVerification = $inventory.NewestVerification
    $freeDiskMB = -1
    try {
        $free = Get-SRFreeDiskSpaceMB -Path $snapshotDir
        if ($null -ne $free) { $freeDiskMB = [int]$free }
    } catch { }
    $readinessContext = Get-SRRecoveryReadinessContext -SnapshotFileCount $snapshotCount `
        -LatestSnapshotAt $inventory.NewestReadableAt -NewestSnapshotUnreadable $inventory.NewerUnreadable `
        -Config $config -Paused $pauseState -ScheduleMode $scheduleMode -ConfigValid $configValid `
        -StorageHealth $storageHealth -LastRestore $lastRestoreEntry -Shutdown $shutdown `
        -FreeDiskMB $freeDiskMB -LatestVerification $latestVerification

    if ($null -ne $inventory.NewestReadable) {
        $latestPath = [string]$inventory.NewestReadable.Path
        $latestAt = ([datetime]$inventory.NewestReadable.CapturedAt).ToString('o')
        $latestAgeMinutes = [Math]::Round(((Get-Date) - [datetime]$inventory.NewestReadable.CapturedAt).TotalMinutes, 1)
    } elseif ($snapshotCount -gt 0) {
        $latestAt = $null
        $latestAgeMinutes = $null
    }

    return [pscustomobject]@{
        GeneratedAt              = (Get-Date).ToString('o')
        PowerShellVersion        = $PSVersionTable.PSVersion.ToString()
        OSVersion                = [Environment]::OSVersion.VersionString
        Installed                = [bool]$installed
        Root                     = $root
        ConfigPath               = $configPath
        ConfigValid              = [bool]$configValid
        ConfigError              = $configError
        SnapshotDirectory        = $snapshotDir
        SnapshotCount            = [int]$snapshotCount
        LatestSnapshot           = $latestPath
        LatestSnapshotAt         = $latestAt
        LatestSnapshotAgeMinutes = $latestAgeMinutes
        SnapshotBytes            = $snapshotBytes
        LogPath                  = $logPath
        ScheduleMode             = $scheduleMode
        ShutdownKind             = [string]$shutdown.Kind
        ShutdownReason           = [string]$shutdown.Reason
        ShutdownReasonKey        = [string]$shutdown.ReasonKey
        ShutdownReasonArg        = [string]$shutdown.ReasonArg
        ShutdownAt               = if ($shutdown.At) { ([datetime]$shutdown.At).ToString('o') } else { $null }
        WatcherPids              = @($watcherPids)
        TrayPids                 = @($trayPids)
        ScheduledTasks           = @($tasks)
        Browsers                 = $browsers.ToArray()
        TerminalCapture          = Get-SRTerminalCaptureStatus
        EstimatedStorage         = Get-SREstimatedSnapshotStorage -Config $config
        Paused                   = [bool]$pauseState.Paused
        PausedAt                 = $pauseState.PausedAt
        ResumeAt                 = $pauseState.ResumeAt
        ShutdownSnapshots        = Get-SRShutdownHistorySummary
        RecoveryReadiness        = $readinessContext.Readiness
        LatestVerification       = $latestVerification
        CrashInsight             = $readinessContext.CrashInsight
        FreeDiskMB               = $freeDiskMB
        Settings                 = [pscustomobject]@{
            IntervalMinutes     = [int]$config.snapshotIntervalMinutes
            KeepSnapshots       = [int]$config.keepSnapshots
            KeepSnapshotDays    = [int]$config.keepSnapshotDays
            PromptOnLogon       = [string]$config.promptOnLogon
            MaxRestoreAgeHours  = [int]$config.maxRestoreAgeHours
            RestoreBrowsers     = [bool]$config.restoreBrowsers
            DefaultTabMode      = [string]$config.defaultTabMode
            SavePreRestoreSnapshot = if ($null -ne $config.PSObject.Properties['savePreRestoreSnapshot']) { [bool]$config.savePreRestoreSnapshot } else { $true }
            ExcludeApps         = @($config.excludeApps)
            ExcludeFolders      = @($config.excludeFolders)
            ExcludeUrls         = @($config.excludeUrls)
        }
        RestoreHistory           = @(Get-SRRestoreHistory -Limit 8)
        StorageHealth            = $storageHealth
        RecentLog                = @($recentLog)
    }
}


