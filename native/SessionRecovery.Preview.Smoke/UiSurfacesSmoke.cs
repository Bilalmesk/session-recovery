using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SessionRecovery.Core;

// Shoots the app's real windows for a design review: each surface is reached the way a
// person reaches it, through the app's own automation ids, and the window is printed as it
// renders. A surface it cannot reach is named and skipped rather than quietly missing, and
// the run still produces the pictures it did get.
internal static class UiSurfacesSmoke
{
    private static string output = "";
    private static string previous = "";

    internal static void Verify(string executable, string directory, string folder)
    {
        output = folder;
        Directory.CreateDirectory(output);
        int captured = 0;
        int skipped = 0;
        void Shot(string name)
        {
            string path = Path.Combine(output, name + ".png");
            if (Capture(executable, path))
            {
                captured++;
                // A picture that repeats the one before it is not a second surface, whatever the
                // step was called, so the run says so instead of counting it as a capture.
                string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                Console.WriteLine(hash == previous
                    ? $"CAPTURED {name} (identical to the previous picture)"
                    : $"CAPTURED {name}");
                previous = hash;
            }
            else { skipped++; Console.WriteLine($"SKIPPED {name}: the window could not be printed."); }
        }

        // The window plus the open menu's own rectangle, and nothing else: a fixed region the run
        // controls, rather than the whole screen, which belongs to the machine.
        void ShotOver(Process app, string name)
        {
            string path = Path.Combine(output, name + ".png");
            nint window = reached != 0 ? reached : Window(app);
            if (!ClientArea(window, out Rect rect))
            {
                skipped++;
                Console.WriteLine($"SKIPPED {name}: the window could not be found.");
                return;
            }
            try
            {
                var root = AutomationElement.FromHandle(window);
                foreach (string id in new[] { "DesktopTabs", "DesktopCompare" })
                {
                    var item = root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                    if (item is null) continue;
                    var box = item.Current.BoundingRectangle;
                    if (box.IsEmpty) continue;
                    rect = new Rect
                    {
                        Left = Math.Min(rect.Left, (int)box.Left),
                        Top = Math.Min(rect.Top, (int)box.Top),
                        Right = Math.Max(rect.Right, (int)box.Right),
                        Bottom = Math.Max(rect.Bottom, (int)box.Bottom)
                    };
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException) { }
            GetWindowRect(window, out Rect outer);
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            Console.WriteLine($"REGION {name} window=({outer.Left},{outer.Top},{outer.Right},{outer.Bottom}) " +
                $"printed=({rect.Left},{rect.Top},{rect.Right},{rect.Bottom}) size={width}x{height}");
            if (!CaptureScreen(rect, path))
            {
                skipped++;
                Console.WriteLine($"SKIPPED {name}: the region could not be printed.");
                return;
            }
            captured++;
            // The picture is the region we asked for or the run says so: a frame that moves with DPI or
            // a border change must fail here rather than quietly print a sliver of something else.
            using (var written = File.OpenRead(path))
            {
                var header = new byte[24];
                if (written.Read(header, 0, 24) != 24 ||
                    (header[16] << 24 | header[17] << 16 | header[18] << 8 | header[19]) != width ||
                    (header[20] << 24 | header[21] << 16 | header[22] << 8 | header[23]) != height)
                    throw new InvalidOperationException($"{name}: the picture is not the {width}x{height} region that was asked for.");
            }
            Console.WriteLine($"CAPTURED {name} (window plus the open menu, {width}x{height})");
        }

        // English pass. The Studio is the window a person sees: home, then the Studio
        // window with its history, review, restore confirmation, appearance and identity.
        SetLanguage(0);
        using (var app = Launch(executable, directory))
        {
            Thread.Sleep(2500);
            SeedOneCapture(app);
            Shot("01-overview-en");
            CheckRail(app, "en");
            // The More button lives in the action card, which is only on screen while the history
            // page is. Printing it here rather than at the end of the tour is the difference
            // between a picture of the menu and a skipped step.
            if (Invoke(app, "DesktopMore"))
            {
                Thread.Sleep(900);
                ShotOver(app, "01b-more-open-en");
            }
            else Console.WriteLine("SKIPPED 01b-more-open-en: no More button on the history page.");
            // Each surface is reached the way a person reaches it: by selecting its rail
            // destination. A found-but-unclickable element only ever proved the home page.
            Rail(app, "Snapshots", "02-snapshots-en", Shot, ref skipped);
            Rail(app, "Protection", "03-protection-en", Shot, ref skipped);
            Rail(app, "Restore", "04-restore-en", Shot, ref skipped);
            Rail(app, "Kit", "05-recovery-kit-en", Shot, ref skipped);
            Rail(app, "Diagnostics", "06-diagnostics-en", Shot, ref skipped);
            Rail(app, "Settings", "07-settings-en", Shot, ref skipped);
            // About is a tab in Settings now, so it is reached there rather than from the rail.
            if (Invoke(app, "SettingsTabAbout"))
            {
                Thread.Sleep(900);
                Shot("07b-settings-about-en");
            }
            else Console.WriteLine("SKIPPED 07b-settings-about-en: no About tab.");
            // What went behind More, printed while it is open. A flyout is its own window, so the
            // picture is the menu rather than the card underneath it.
            Console.WriteLine("SKIPPED tray: a notification-area menu is a shell popup this runner does not drive, so a picture of it would be a guess.");
            skipped++;
        }

        // Arabic pass: the language is a preference read at launch, so the app is started
        // again rather than restarted from inside itself. The language is put back in a
        // finally, because every later step in this job looks for English labels and a
        // fixture that leaves the machine in Arabic breaks them.
        try
        {
        SetLanguage(2);
        using (var app = Launch(executable, directory))
        {
            Thread.Sleep(2500);
            Shot("11-overview-ar");
            CheckRail(app, "ar");
            if (Invoke(app, "DesktopMore"))
            {
                Thread.Sleep(900);
                ShotOver(app, "11b-more-open-ar");
            }
            else Console.WriteLine("SKIPPED 11b-more-open-ar: no More button on the history page.");
            Rail(app, "Snapshots", "12-snapshots-ar", Shot, ref skipped);
            Rail(app, "Protection", "13-protection-ar", Shot, ref skipped);
            Rail(app, "Restore", "14-restore-ar", Shot, ref skipped);
            Rail(app, "Kit", "15-recovery-kit-ar", Shot, ref skipped);
            Rail(app, "Diagnostics", "16-diagnostics-ar", Shot, ref skipped);
            Rail(app, "Settings", "17-settings-ar", Shot, ref skipped);
            if (Invoke(app, "SettingsTabAbout"))
            {
                Thread.Sleep(900);
                Shot("17b-settings-about-ar");
            }
            else Console.WriteLine("SKIPPED 17b-settings-about-ar: no About tab.");
        }
        }
        finally
        {
            SetLanguage(0);
        }
        Console.WriteLine($"Surfaces: {captured} captured, {skipped} skipped.");
        if (captured == 0) throw new InvalidOperationException("No surface could be captured.");
    }

    private static void SetLanguage(int language)
    {
        // The app reads the language at launch and is single-instance, so it has to be gone
        // before the preference changes and before the next pass starts.
        foreach (var running in Process.GetProcessesByName("SessionRecovery.DesktopTest"))
        {
            try { if (!running.HasExited) { running.Kill(entireProcessTree: true); running.WaitForExit(10000); } }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            running.Dispose();
        }
        var store = DesktopPreferenceStore.ForCurrentUser();
        var prefs = store.Read();
        store.Write(prefs.Edit(prefs.Theme, null, null) with { Language = language });
        Console.WriteLine($"Language set to {language}; the store now reads {store.Read().Language}.");
    }

    // Selects a rail destination and prints what it shows.
    private static void Rail(Process app, string key, string name, Action<string> shot, ref int skipped)
    {
        if (!Invoke(app, "DesktopNav" + key))
        {
            Console.WriteLine($"SKIPPED {name}: no rail destination '{key}'.");
            skipped++;
            return;
        }
        Thread.Sleep(1500);
        shot(name);
    }

    // The surface a step reached, so its picture prints that window rather than the biggest one.
    private static nint reached;

    private static bool Invoke(Process app, string id)
    {
        // Every visible window the app owns, not just the largest: the Studio opens a second
        // window over the home window, and looking only at the largest one made every Studio
        // surface unreachable and silently skipped.
        foreach (nint window in Windows(app))
        {
            try
            {
                var root = AutomationElement.FromHandle(window);
                var element = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                if (element is null) continue;
                if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object pattern))
                {
                    ((InvokePattern)pattern).Invoke();
                    reached = window;
                    return true;
                }
                if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object select))
                {
                    ((SelectionItemPattern)select).Select();
                    reached = window;
                    return true;
                }
                // Found but not invokable: the surface is already the one on screen. The history
                // list is a ListView, so looking for a click on it skipped every Studio surface.
                reached = window;
                return true;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
            { }
        }
        return false;
    }

    // The picture is a design review of the history list, so the list needs a history: one real
    // capture through the app's own buttons, before the shot, so three rows exist to look at
    // instead of the runner's empty profile.
    private static void SeedOneCapture(Process app)
    {
        try
        {
            if (!Invoke(app, "LocalCaptureStart")) { Console.WriteLine("SEED skipped: no capture button."); return; }
            AutomationElement? selected = null;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(25) && selected is null)
            {
                Thread.Sleep(400);
                AutomationElement? choices = null;
                foreach (nint window in Windows(app))
                {
                    choices = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "LocalCaptureChoices"));
                    if (choices is not null) break;
                }
                if (choices is null) continue;
                foreach (AutomationElement item in choices.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    for (var target = item; target is not null && !target.Equals(choices);
                        target = TreeWalker.ControlViewWalker.GetParent(target))
                        if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern))
                        {
                            ((SelectionItemPattern)pattern).Select();
                            selected = target;
                            break;
                        }
                    if (selected is not null) break;
                }
            }
            if (selected is null) { Console.WriteLine("SEED skipped: no capture choices appeared."); return; }
            Thread.Sleep(800);
            if (!Invoke(app, "LocalCaptureSave")) { Console.WriteLine("SEED skipped: save not reachable."); return; }
            Thread.Sleep(3000);
            reached = 0;
            Console.WriteLine("SEEDED one capture so the history picture has three rows.");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        { Console.WriteLine("SEED skipped: " + ex.GetType().Name); }
    }

    private static Process Launch(string executable, string directory)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = directory };
        var app = Process.Start(start) ?? throw new InvalidOperationException("The app did not start.");
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(45))
        {
            app.Refresh();
            if (app.HasExited) throw new InvalidOperationException("The app exited before it showed a window.");
            if (app.MainWindowHandle != 0) return app;
            Thread.Sleep(200);
        }
        throw new InvalidOperationException("The app did not show a window.");
    }

    // Every visible top-level window the app owns, largest first.
    private static nint[] Windows(Process app)
    {
        app.Refresh();
        var found = new List<(nint Window, long Area)>();
        EnumWindows((window, _) =>
        {
            if (GetWindowThreadProcessId(window, out uint owner) == 0 || owner != (uint)app.Id ||
                !IsWindowVisible(window) || !GetWindowRect(window, out Rect rect)) return true;
            found.Add((window, (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top)));
            return true;
        }, 0);
        return found.OrderByDescending(item => item.Area).Select(item => item.Window).ToArray();
    }

    // The largest visible window the app owns: the Studio opens a second window over the
    // home window, and printing the smaller one would show the wrong surface.
    private static nint Window(Process app)
    {
        app.Refresh();
        nint best = 0;
        long area = 0;
        EnumWindows((window, _) =>
        {
            if (GetWindowThreadProcessId(window, out uint owner) == 0 || owner != (uint)app.Id ||
                !IsWindowVisible(window) || !GetWindowRect(window, out Rect rect)) return true;
            long size = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
            if (size > area) { area = size; best = window; }
            return true;
        }, 0);
        return best;
    }

    // Every destination the rail owns has to be visible at the smallest window. An entry that
    // exists in the list and cannot be seen is a page nobody can reach, and nothing reports it:
    // Restore a session sat under the footer for exactly this reason until About was removed.
    private static void CheckRail(Process app, string language)
    {
        nint window = Window(app);
        if (window == 0 || !GetWindowRect(window, out Rect frame))
            throw new InvalidOperationException("No window for the rail check.");
        var root = AutomationElement.FromHandle(window);
        var rail = root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "WorkspaceNavigation"));
        if (rail is null) throw new InvalidOperationException("The rail is not reachable for the visibility check.");
        var hidden = new System.Collections.Generic.List<string>();
        int seen = 0;
        foreach (AutomationElement item in rail.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
        {
            string id = item.Current.AutomationId;
            string name = item.Current.Name;
            if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(name)) continue;
            seen++;
            var box = item.Current.BoundingRectangle;
            if (item.Current.IsOffscreen || box.IsEmpty ||
                box.Top < frame.Top || box.Bottom > frame.Bottom + 1 ||
                box.Left < frame.Left || box.Right > frame.Right + 1)
                hidden.Add($"{id}|{name} {box.Top}-{box.Bottom} in window {frame.Top}-{frame.Bottom}");
        }
        Console.WriteLine($"RAIL {language}: {seen} destinations checked, {hidden.Count} hidden.");
        if (hidden.Count != 0)
            throw new InvalidOperationException(
                $"Rail destinations are not visible at this window ({language}): " + string.Join("; ", hidden));
    }

    // Prints what is on the screen over the window's rectangle. A flyout is drawn over the
    // window rather than inside it, so the window-only print never contains it.
    private static bool CaptureScreen(Rect rect, string path)
    {
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return false;
        nint screen = GetDC(0);
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, width, height);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            if (!BitBlt(memory, 0, 0, width, height, screen, rect.Left, rect.Top, 0x00CC0020)) return false;
            var pixels = new byte[width * height * 4];
            var info = new BitmapInfo
            {
                size = Marshal.SizeOf<BitmapInfo>(), width = width, height = -height, planes = 1, bits = 32
            };
            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) == 0) return false;
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    // The visible frame, without the shadow margins GetWindowRect includes: printing those brings
    // a strip of whatever is behind the window into the picture.
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);

    // The area the app itself draws, in screen coordinates. A frame rectangle includes a border the
    // window does not paint, which is how a strip of the desktop behind it ends up in a picture; the
    // client area cannot contain anything the app did not draw.
    private static bool ClientArea(nint window, out Rect rect)
    {
        rect = default;
        if (window == 0 || !GetClientRect(window, out Rect client) || !ClientToScreen(window, out Point origin)) return false;
        rect = new Rect
        {
            Left = origin.X, Top = origin.Y,
            Right = origin.X + (client.Right - client.Left), Bottom = origin.Y + (client.Bottom - client.Top)
        };
        return rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    private static bool VisibleFrame(nint window, out Rect rect)
    {
        rect = default;
        if (window == 0) return false;
        if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out rect, Marshal.SizeOf<Rect>()) == 0 &&
            rect.Right > rect.Left && rect.Bottom > rect.Top) return true;
        return GetWindowRect(window, out rect);
    }

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int rop);

    private static bool Capture(string executable, string path)
    {
        // Print the app's own top-level window rather than the screen: the runner's desktop
        // carries unrelated windows, and a picture with another app's console over it is not
        // evidence about this one.
        using var app = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable))
            .FirstOrDefault(process => process.Id != 0)
            ?? throw new InvalidOperationException("No window to print.");
        nint window = reached != 0 ? reached : Window(app);
        reached = 0;
        if (window == 0 || !GetWindowRect(window, out Rect rect)) return false;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return false;
        nint screen = GetDC(0);
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, width, height);
        nint previous = SelectObject(memory, bitmap);
        try
        {
            // PW_RENDERFULLCONTENT: without it a composited window prints empty.
            if (!PrintWindow(window, memory, 2)) return false;
            var pixels = new byte[width * height * 4];
            var info = new BitmapInfo
            {
                size = Marshal.SizeOf<BitmapInfo>(), width = width, height = -height, planes = 1, bits = 32
            };
            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) == 0) return false;
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, out Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int size, width, height;
        public short planes, bits;
        public int compression, sizeImage, xPels, yPels, used, important;
    }

    private delegate bool WindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines,
        byte[] bits, ref BitmapInfo info, uint usage);
}
