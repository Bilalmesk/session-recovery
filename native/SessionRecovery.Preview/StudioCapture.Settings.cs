#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    // Settings is the home of the settings. Each tab is a group of real controls bound to the same
    // preferences the rest of the app reads; the rail's Automatic protection page keeps the health,
    // the pause and the on/off switch and links here for everything else.
    private async void OpenSettingsPage()
    {
        if (_editing || !MayReviewDesktopReport || _preferences is not { } prefs || XamlRoot is not { } root) return;
        _editing = true;
        try
        {
            var policy = prefs.Protection;

            CheckBox Toggle(string id, string title, bool value)
            {
                // Stretched, so the box sits at the leading edge of the row in both directions.
                // Sized to its text it hangs off the left of an Arabic page, away from the labels.
                var control = new CheckBox { Content = ReportText(title), IsChecked = value, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetAutomationId(control, id);
                AutomationProperties.SetName(control, title);
                return control;
            }
            var startup = Toggle("SettingsStartup", L("Start Studio at sign-in", "افتح الاستوديو عند تسجيل الدخول"), DesktopTray.AtSignIn());
            var shortcut = Toggle("SettingsShortcut", L("Ctrl+Alt+S opens capture review while Studio is running", "Ctrl+Alt+S يفتح مراجعة الالتقاط"), policy.CaptureHotkey);
            var updates = Toggle("SettingsUpdates", L("Check GitHub and download verified updates at startup and daily", "تحقق من التحديثات عند البدء ويوميًا"), policy.AutomaticUpdates);
            var tray = Toggle("SettingsTray", L("Show a tray icon and allow hiding to the tray", "أظهر رمز شريط المهام"), policy.Tray);
            var closeToTray = Toggle("SettingsCloseToTray", L("Keep protection running when the window closes", "أبقِ الحماية تعمل عند إغلاق النافذة"), policy.CloseToTray);
            var language = ProtectionChoice(L("Language after restart", "اللغة بعد إعادة التشغيل"), NativeLanguage.Names);
            language.SelectedIndex = prefs.Language;
            AutomationProperties.SetAutomationId(language, "SettingsLanguage");

            var theme = new ComboBox
            {
                Header = L("Appearance", "المظهر"),
                ItemsSource = new[] { L("Follow Windows", "اتبع ويندوز"), L("Light", "فاتح"), L("Dark", "داكن") },
                SelectedIndex = prefs.Theme,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(theme, "SettingsTheme");
            var palette = ProtectionChoice(L("Colour palette", "لوحة الألوان"), PaletteNames);
            palette.SelectedIndex = prefs.Palette;

            var interval = ProtectionChoice(L("How often automatic snapshots are taken", "كل كم تُؤخذ اللقطة التلقائية"),
                "1", "3", "5", "10", "15", "30", "60", "120", "240", L("Custom", "مخصص"));
            interval.SelectedIndex = Array.IndexOf(Intervals, policy.Minutes);
            if (interval.SelectedIndex < 0) interval.SelectedIndex = Intervals.Length;
            var custom = CountField(L("Custom interval in minutes (1–240)", "فاصل مخصص بالدقائق"), policy.Minutes, 240);
            void SyncCustom() => custom.Visibility = interval.SelectedIndex == Intervals.Length ? Visibility.Visible : Visibility.Collapsed;
            interval.SelectionChanged += (_, _) => SyncCustom();
            SyncCustom();
            var idle = Toggle("SettingsPauseIdle", L("Pause automatic capture when the computer is idle", "أوقف الالتقاط التلقائي عند الخمول"), policy.PauseIdle);
            var fullscreen = Toggle("SettingsPauseFullscreen", L("Pause during presentations and full-screen games", "أوقف أثناء العروض والألعاب"), policy.PauseFullscreen);
            var changes = Toggle("SettingsChanges", L("Also check on app switches and suspend", "تحقق عند تبديل التطبيق والتعليق"), policy.Changes);
            var exclusionsLink = new Button { Content = L("Open exclusions", "افتح الاستثناءات") };
            exclusionsLink.Click += (_, _) => { EndPage(); OpenSection("Exclusions"); };

            var undoFirst = Toggle("SettingsUndoFirst", L("Save the current desktop before a restore so it can be undone", "احفظ سطح المكتب قبل الاستعادة للتراجع"), policy.BeforeRestore);
            var offerLatest = Toggle("SettingsOfferLatest", L("Select the latest readable snapshot when the page opens", "حدد أحدث لقطة قابلة للقراءة"), policy.OfferLatest);
            var everySignIn = Toggle("SettingsEverySignIn", L("Offer a recent workspace at every sign-in", "اقترح مساحة عمل عند كل تسجيل دخول"), policy.ReviewEverySignIn);
            var crashPrompt = Toggle("SettingsCrashPrompt", L("Offer recovery after an unexpected restart", "اقترح الاستعادة بعد إعادة تشغيل غير متوقعة"), policy.CrashPrompt);
            var hibernate = Toggle("SettingsHibernate", L("Save and pin a checkpoint before hibernating", "احفظ نقطة قبل الإسبات"), policy.HibernateGuard);

            var keep = CountField(L("Recent captures to keep (1–1000)", "عدد اللقطات الحديثة"), policy.Keep, 1000);
            var archive = Toggle("SettingsArchive", L("Archive older captures in hourly and daily tiers", "أرشف اللقطات القديمة"), policy.Archive);
            var compress = Toggle("SettingsCompress", L("Compress new captures before protecting them", "اضغط اللقطات الجديدة"), policy.Compress);
            var backup = new TextBox
            {
                Header = L("Automatic backup folder", "مجلد النسخ الاحتياطي"),
                IsReadOnly = true,
                Text = policy.BackupFolder,
                PlaceholderText = L("Off", "متوقف")
            };
            var chooseBackup = new Button { Content = L("Choose a folder", "اختر مجلدًا") };
            var stopBackup = new Button { Content = L("Stop backups", "أوقف النسخ") };
            chooseBackup.Click += async (_, _) =>
            {
                if (_ownerWindow is null) return;
                try
                {
                    var picked = await new Microsoft.Windows.Storage.Pickers.FolderPicker(_ownerWindow.AppWindow.Id).PickSingleFolderAsync();
                    if (picked is null) return;
                    if (LocalCaptureStore.CanBackUp(picked.Path)) backup.Text = picked.Path;
                    else PageHint.Text = L("Choose a direct local folder outside Studio data [B16].", "اختر مجلدًا محليًا مباشرًا [B16].");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                { PageHint.Text = L("Folder unavailable [B16].", "المجلد غير متاح [B16]."); }
            };
            stopBackup.Click += (_, _) => backup.Text = "";

            var about = ReportText(L(
                $"Session Recovery Studio · Native C# · x64 · {typeof(StudioCapture).Assembly.GetName().Version}\nWindows build {Environment.OSVersion.Version.Build}\n\nSnapshots and settings stay in this Windows account. Nothing is uploaded. Update checks contact GitHub without sending captures or settings.",
                $"استوديو الاستعادة · C# · x64 · {typeof(StudioCapture).Assembly.GetName().Version}\nإصدار ويندوز {Environment.OSVersion.Version.Build}\n\nتبقى اللقطات والإعدادات في حساب ويندوز هذا. لا يُرفع شيء."));
            var releases = new HyperlinkButton
            {
                Content = L("View public releases on GitHub", "أحدث الإصدارات على GitHub"),
                NavigateUri = new Uri("https://github.com/Bilalmesk/session-recovery/releases")
            };
            var support = new Button { Content = L("Support report", "تقرير الدعم") };
            AutomationProperties.SetAutomationId(support, "SettingsSupportReport");
            support.Click += ShowDesktopTestReport;

            var body = new StackPanel { Spacing = 10 };
            // Wraps rather than scrolling: at the smallest window six tabs do not fit on one line,
            // and a tab that runs off the edge is a tab nobody can press.
            var strip = new WrapRow { HorizontalSpacing = 6, VerticalSpacing = 6 };
            var tabs = new (string Key, string Title, UIElement[] Content)[]
            {
                ("General", L("General", "عام"), new UIElement[] { startup, shortcut, updates, tray, closeToTray, language }),
                ("Appearance", L("Appearance", "المظهر"), new UIElement[] { theme, palette }),
                ("Capture", L("Capture", "الالتقاط"), new UIElement[] { interval, custom, idle, fullscreen, changes, exclusionsLink }),
                ("Restore", L("Restore", "الاستعادة"), new UIElement[] { undoFirst, offerLatest, everySignIn, crashPrompt, hibernate }),
                ("Storage", L("Storage", "التخزين"), new UIElement[] { keep, archive, compress, backup, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { chooseBackup, stopBackup } } }),
                ("About", L("About", "حول"), new UIElement[] { about, releases, support })
            };
            var buttons = new Dictionary<string, Button>();
            Style accent = (Style)Application.Current.Resources["AccentButtonStyle"];
            ContentDialog? page_dialog = null;
            void Show(string key)
            {
                body.Children.Clear();
                foreach (var tab in tabs)
                    if (tab.Key == key)
                        foreach (var element in tab.Content) body.Children.Add(element);
                foreach (var pair in buttons)
                    pair.Value.Style = pair.Key == key ? accent : null;
                // About is read-only: there is nothing to save on it, and a Save button under a
                // version number tells the person something is unsaved when nothing is.
                bool editable = key != "About";
                // The dialog's buttons are laid out when it is shown, so changing its text later
                // does nothing visible: the page footer is what the person sees, so that is what
                // gets the change.
                PageAccept.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
                PageCancel.Content = editable ? L("Cancel", "إلغاء") : L("Close", "إغلاق");
                PageHint.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            }
            foreach (var tab in tabs)
            {
                // Tight enough that six tabs fit one row at 768: wrapping is the fallback, not the plan.
                var button = new Button { Content = tab.Title, Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
                AutomationProperties.SetAutomationId(button, "SettingsTab" + tab.Key);
                button.Click += (_, _) => Show(tab.Key);
                buttons[tab.Key] = button;
                strip.Children.Add(button);
            }
            var page = new StackPanel { Spacing = 12 };
            page.Children.Add(strip);
            page.Children.Add(body);

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = L("Settings", "الإعدادات"),
                Content = new ScrollViewer { Content = page, MaxHeight = 400 },
                PrimaryButtonText = L("Save", "حفظ"),
                CloseButtonText = L("Cancel", "إلغاء"),
                DefaultButton = ContentDialogButton.Close,
                FlowDirection = this.FlowDirection
            };
            page_dialog = dialog;
            Show("General");
            if (await ShowPageAsync(dialog) != ContentDialogResult.Primary || !MayReviewDesktopReport || _preferences != prefs) return;
            if (new[] { keep.Value, custom.Value }.Any(value => !double.IsFinite(value) || Math.Truncate(value) != value))
            {
                Status.Text = L("Enter whole numbers for the interval and the captures to keep [B18]. Nothing changed.", "أدخل أرقامًا صحيحة [B18]. لم يتغير شيء.");
                return;
            }
            var updated = prefs.Edit(theme.SelectedIndex, null, null) with
            {
                Palette = palette.SelectedIndex,
                Language = language.SelectedIndex
            };
            using (var lease = LocalCaptureStore.OpenProfile(_profile).CreateCheckpointWriteLease().TryAcquire()
                ?? throw new IOException())
                DesktopPreferenceStore.ForCurrentUser().Write(updated);
            _preferences = updated;
            SaveProtection(updated, policy with
            {
                AutomaticUpdates = updates.IsChecked == true,
                Tray = tray.IsChecked == true || closeToTray.IsChecked == true,
                CloseToTray = closeToTray.IsChecked == true,
                CaptureHotkey = shortcut.IsChecked == true,
                PauseIdle = idle.IsChecked == true,
                PauseFullscreen = fullscreen.IsChecked == true,
                Changes = changes.IsChecked == true,
                Minutes = interval.SelectedIndex == Intervals.Length ? (int)custom.Value : Intervals[interval.SelectedIndex],
                BeforeRestore = undoFirst.IsChecked == true,
                OfferLatest = offerLatest.IsChecked == true,
                ReviewEverySignIn = everySignIn.IsChecked == true,
                CrashPrompt = crashPrompt.IsChecked == true,
                HibernateGuard = hibernate.IsChecked == true,
                Keep = (int)keep.Value,
                Archive = archive.IsChecked == true,
                Compress = compress.IsChecked == true,
                BackupFolder = backup.Text
            }, startup.IsChecked == true);
            ApplyPalette(updated);
            ApplyHistoryFilter();
            _ = RefreshScoreAsync();
            Status.Text = L("Settings saved.", "تم حفظ الإعدادات.");
        }
        catch (InvalidDataException)
        {
            Status.Text = L("Could not save these settings [S02].", "تعذر حفظ هذه الإعدادات [S02].");
        }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Status.Text = L("Could not save. Reopen the page and try again [S03].", "تعذر الحفظ. أعد فتح الصفحة [S03].");
        }
        finally { _editing = false; }
    }
}
#endif
