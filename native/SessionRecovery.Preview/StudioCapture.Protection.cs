#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private DesktopTray? _tray;
    private Button? _hide, _undo;
    private WrapRow? _utilities;
    private static readonly int[] Intervals = [1,3,5,10,15,30,60,120,240];
    private static NumberBox CountField(string title,int current,int maximum)=>new()
    {
        Header=title,Minimum=1,Maximum=maximum,Value=current,SmallChange=1,
        SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact
    };
    private bool _firstLoad = true;
    private bool _protecting;
    private DateTimeOffset _next = DateTimeOffset.MaxValue;
    private DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;

    private Button Utility(string id, string title, RoutedEventHandler handler)
    {
        var button = new Button { Content = title };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += handler;
        _utilities!.Children.Add(button);
        return button;
    }

    private void ConfigureProtection(StackPanel actions, Button support)
    {
        // The row wraps rather than scrolling: a hidden scroll edge made the last
        // action look like the end of the list when it was only out of room.
        _utilities = new WrapRow { HorizontalSpacing = 6, VerticalSpacing = 6 };
        actions.Children.Insert(1, _utilities);
        // Protection, Recovery Kit and Diagnostics are rail destinations, and repeating them here
        // was three of the nine equal-weight buttons that made this row a control panel.
        _undo = Utility("DesktopUndo", L("Review undo", "مراجعة التراجع"), UndoClicked);
        _hide = Utility("DesktopTrayHide", L("To tray", "إلى شريط المهام"), (_, _) => _tray?.Hide());
        _utilities.Children.Add(support);
        Utility("DesktopTabs",L("View saved tabs","عرض علامات التبويب"),ShowSavedTabs);
        Utility("DesktopCompare",L("Compare","مقارنة"),CompareClicked);
    }

    private bool _exitRequested;
    internal void ConnectProtection(Window window)
    {
        _ownerWindow = window;
        if (_tray is not null) return;
        try
        {
            _tray = new DesktopTray(window, choice =>
            {
                if (choice == 4 && !IsWriting && !_editing && !_protecting && _phase == Phase.History) { _exitRequested=true; window.Close(); }
                if (choice == 2 && MayReviewDesktopReport && !_editing && _desktopSupportDialog is null)
                    CaptureClicked(this, null!);
                if (choice == 7 && MayReviewDesktopReport && !_editing && _view != null && _filter != null)
                {
                    _filter.Text="";
                    _view.SelectedIndex=2;
                    _view.Focus(FocusState.Programmatic);
                }
                if (choice == 8 && MayReviewDesktopReport && !_editing) UndoClicked(this,null!);
                if (choice == 3) TogglePause();
                if (choice == 5 && _preferences?.Protection.HibernateGuard == true) _ = HibernateAsync(false);
                if (choice == 6) _ = HibernateAsync(true);
            }, () => _preferences?.Protection.Paused(DateTimeOffset.UtcNow) == true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _tray = null; }
        window.Closed+=(_,_)=>{
            RecoveryStartup.End();
            if(!_exitRequested && _preferences?.Protection is {Enabled:true,ProtectAfterExit:true})
                ProtectionHost.Start();
        };
        window.AppWindow.Closing+=(_,eventArgs)=>{
            if(_exitRequested || _preferences?.Protection.ProtectAfterExit==true || _tray?.Active!=true || _preferences?.Protection is not { Enabled:true, CloseToTray:true }
                || _phase!=Phase.History || _editing || _desktopSupportDialog!=null) return;
            eventArgs.Cancel=true;
            _tray.Hide();
        };
    }

    private void ApplyProtection()
    {
        var policy = _preferences?.Protection;
        UpdateDashboard();
        _tray?.Enable(policy?.Tray == true);
        _tray?.SetShortcut(policy?.CaptureHotkey==true);
        if (_hide != null) _hide.Visibility = _tray?.Active == true ? Visibility.Visible : Visibility.Collapsed;
        if (_undo != null) _undo.Visibility = _preferences?.UndoKey is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartProtection()
    {
        if (!_firstLoad) return;
        _firstLoad = false;
        ApplyProtection();
        if (_preferences?.Protection is { } policy)
        {
            if (policy.Enabled) _next = DateTimeOffset.UtcNow.AddMinutes(policy.Minutes);
            UpdateClock();
            if (policy.OfferLatest && _allRows.FirstOrDefault(row => row.CanRestore) is { } newest)
            {
                History.SelectedItem = History.Items.Cast<CaptureHistoryRow>().FirstOrDefault(r => r.Id == newest.Id);
                Status.Text = L("Previous workspace available. Review it before opening anything.",
                    "مساحة العمل السابقة متاحة. راجعها قبل فتح أي شيء.");
            }
        }
        _ = WatchProtectionAsync(_windowToken);
        _ = StudioUpdates.WatchAsync(message=>{
            if(_windowToken.IsCancellationRequested) return;
            Status.Text=message;
            _tray?.Notice(message);
        },_windowToken);
        if (RecoveryStartup.Requested) _ = OfferRecoveryAsync(_windowToken);
    }

    private async Task WatchProtectionAsync(CancellationToken token)
    {
        nint last = 0;
        DateTimeOffset? changed = null;
        bool wasPaused = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(2000, token);
                UpdateClock();
                if (!_visiblePage || _preferences?.Protection is not { Enabled: true } policy) continue;
                var now = DateTimeOffset.UtcNow;
                bool paused = policy.Paused(now);
                if (paused != wasPaused) { wasPaused = paused; ApplyProtection(); }
                if (paused || _editing || _phase != Phase.History) continue;
                if(policy.PauseIdle && DesktopTray.Idle(policy.Tuning?.IdleMinutes??15) || policy.PauseFullscreen && DesktopTray.Fullscreen())
                {
                    ProtectionClock.Text="Automatic capture is waiting for desktop activity.";
                    continue;
                }
                var current = DesktopTray.GetForegroundWindow();
                if (current != last && current != 0)
                {
                    if (last != 0 && policy.Changes) changed = now;
                    last = current;
                }
                if (now >= _next || (policy.Changes && changed.HasValue && now - changed.Value >= TimeSpan.FromSeconds(4)
                    && now - _lastAttempt >= TimeSpan.FromSeconds(30)))
                {
                    changed = null;
                    await SaveBackgroundAsync();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!token.IsCancellationRequested) Status.Text = L("Recorder stopped [B04]", "توقف التسجيل [B04]"); }
    }

    private async Task SaveBackgroundAsync()
    {
        if (_protecting || _windowToken.IsCancellationRequested || !_visiblePage || _editing ||
            _phase != Phase.History || _preferences?.Protection is not { Enabled: true } policy ||
            policy.Paused(DateTimeOffset.UtcNow)) return;
        _protecting = true;
        _lastAttempt = DateTimeOffset.UtcNow;
        _next = _lastAttempt.AddMinutes(policy.Minutes);
        try
        {
            var result = await Task.Run(() => LocalCaptureStore.ProtectWorkspaceAsync(false, _windowToken), _windowToken);
            if (!MayReviewDesktopReport || _editing || _desktopSupportDialog != null || _request != null) return;
            if (result == CheckpointResult.Saved)
            {
                if(policy.NotifySaved) _tray?.NotifySaved();
                var chosen = (History.SelectedItem as CaptureHistoryRow)?.Id;
                await RefreshHistoryAsync(L("Automatic checkpoint verified.", "تم التحقق من نقطة الحفظ التلقائية."));
                if (chosen.HasValue && MayReviewDesktopReport)
                    History.SelectedItem = History.Items.Cast<CaptureHistoryRow>().FirstOrDefault(r => r.Id == chosen);
            }
            else if (result==CheckpointResult.Unchanged)
                Status.Text="No eligible items were available for automatic capture.";
            else if (result!=CheckpointResult.LeaseBusy)
                Status.Text = result == CheckpointResult.CapacityReached ? L("History full [A03]", "السجل ممتلئ [A03]") :
                    L("Automatic checkpoint unavailable [B02]", "الحفظ التلقائي غير متاح [B02]");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (MayReviewDesktopReport) Status.Text = L("Checkpoint not verified [B03]", "لم يتم التحقق من الحفظ [B03]"); }
        finally { _protecting = false; }
    }

    private async void UndoClicked(object sender, RoutedEventArgs args)
    {
        if (!MayReviewDesktopReport || _preferences?.UndoKey is not { } key) return;
        var row = _allRows.FirstOrDefault(r => RowKey(r) == key);
        if (row?.Digest is not { } digest)
        {
            Status.Text = L("Undo checkpoint unavailable [U01]", "نقطة التراجع غير متاحة [U01]");
            return;
        }
        Present(Phase.Restoring);
        await ShowReviewWindowAsync(row.Id, digest, _windowToken);
    }

    private void TogglePause()
    {
        if (_editing || _preferences is not { Protection.Enabled: true } current) return;
        try
        {
            var policy = current.Protection;
            SaveProtection(current, policy with { PauseUntil = policy.Paused(DateTimeOffset.UtcNow)
                ? null : DateTimeOffset.MaxValue }, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Status.Text = "Protection [B01]"; }
    }

    private void SaveProtection(DesktopPreferences prefs, DesktopProtection policy, bool? startup)
    {
        using var lease = LocalCaptureStore.OpenProfile(_profile).CreateCheckpointWriteLease().TryAcquire()
            ?? throw new IOException();
        var settings = DesktopPreferenceStore.ForCurrentUser();
        var next = prefs.Edit(prefs.Theme, null, null) with { Protection = policy };
        bool prior = DesktopTray.AtSignIn();
        bool change = startup.HasValue && startup.Value != prior;
        if (change) DesktopTray.SetSignIn(!prior);
        try { settings.Write(next); }
        catch { if (change) DesktopTray.SetSignIn(prior); throw; }
        _preferences = next;
        _next = DateTimeOffset.UtcNow.AddMinutes(policy.Minutes);
        ApplyProtection();
    }

    private static ComboBox ProtectionChoice(string label, params string[] options)
    {
        var control = new ComboBox { Header = label, ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(control, label);
        return control;
    }

    private async void EditProtection(object sender, RoutedEventArgs args)
    {
        if (_editing || !MayReviewDesktopReport || _preferences is not { } prefs || XamlRoot is not { } root) return;
        _editing = true;
        try
        {
            var policy = prefs.Protection;
            var health = await Task.Run(() => LocalCaptureStore.OpenProfile(_profile).Health(_windowToken), _windowToken);
            if (!MayReviewDesktopReport) return;
            var panel = new StackPanel { Spacing = 8 };
            // The page is a settings page, not a manual: the long explanations live behind a
            // small button instead of sitting in the body where they push the choices apart.
            Button Help(string text)
            {
                var help = new Button { Content = L("How this works", "كيف يعمل هذا"), FontSize = 12 };
                help.Flyout = new Flyout
                {
                    Content = new ScrollViewer { Content = ReportText(text), MaxHeight = 320, Width = 420 }
                };
                return help;
            }
            CheckBox Option(string id, string title, bool value)
            {
                var option = new CheckBox { Content = ReportText(title), IsChecked = value };
                AutomationProperties.SetAutomationId(option, id);
                AutomationProperties.SetName(option, title);
                panel.Children.Add(option);
                return option;
            }
            panel.Children.Add(ReportText(L($"Verified: {health.Readable} · Unavailable: {health.Unavailable} · Archived: {health.Archived} · Pinned: {health.Pins}",
                $"تم التحقق: {health.Readable} · غير متاح: {health.Unavailable} · الأرشيف: {health.Archived} · مثبت: {health.Pins}")));
            panel.Children.Add(ReportText(health.CanRecord ? L("Recorder checks ready", "التسجيل متاح") :
                L("Check space, power and history capacity [B02]", "تحقق من المساحة والطاقة والسجل [B02]")));
            var startup = Option("ProtectionStartup", L("Start at sign-in. With separate protection enabled, start in the background.", "افتح الاستوديو عند تسجيل الدخول"), DesktopTray.AtSignIn());
            var offer = Option("ProtectionOffer", L("Select the latest readable capture on opening", "حدد أحدث لقطة قابلة للقراءة"), policy.OfferLatest);
            var crash = Option("ProtectionCrash",L("Offer recovery after an unexpected restart or interrupted protection", "مراجعة بعد إعادة التشغيل غير المتوقعة"),policy.CrashPrompt);
            var age=CountField(L("Maximum recovery age in hours (1–8760)","أقصى عمر للاستعادة بالساعات"),policy.MaxAgeHours,8760);
            panel.Children.Add(age);
            var always=Option("ReviewEverySignIn",L("Offer a recent workspace at every sign-in, including normal restarts","اقتراح الاستعادة عند كل تسجيل دخول"),policy.ReviewEverySignIn);
            var tray = Option("ProtectionTray", L("Show tray icon and allow hiding to tray", "أظهر رمز شريط المهام"), policy.Tray);
            var background=Option("CloseToTray","Keep protection running when I close the dashboard. Choose Quit in the tray to stop.",policy.CloseToTray);
            var updates=Option("AutomaticUpdates","Automatically check GitHub and download verified updates at startup and daily while running. Review and install from About.",policy.AutomaticUpdates);
            var separate=Option("ProtectAfterExit","Continue after Studio exits using a separate protection process. Use its tray menu to stop. Overrides close to tray.",policy.ProtectAfterExit);
            var active = Option("ProtectionActive", L("Automatic protection · save all eligible apps, regular browser sessions and folders while running",
                "احفظ كل التطبيقات والمجلدات المؤهلة تلقائيًا أثناء التشغيل"), policy.Enabled);
            panel.Children.Remove(active);
            panel.Children.Insert(0,active);
            panel.Children.Insert(1,Help("Choose how to run protection. The separate process works while signed in. Enable Start at sign-in to resume after restart. Leave both recovery options off for no prompts."));
            var idle=Option("PauseIdle","Pause automatic capture when idle",policy.PauseIdle);
            var fullscreen=Option("PauseFullscreen","Pause automatic capture during presentations and full-screen games",policy.PauseFullscreen);
            var shortcut=Option("CaptureShortcut","Ctrl+Alt+S opens capture review while Studio is running",policy.CaptureHotkey);
            var notify=Option("NotifySaved","Notify when automatic snapshots are saved (requires tray)",policy.NotifySaved);
            var changes = Option("ProtectionChanges", L("Also check on app switches and suspend", "تحقق عند تبديل التطبيق والتعليق"), policy.Changes);
            var interval = ProtectionChoice(L("Interval (minutes)", "الفاصل بالدقائق"), "1","3","5","10","15","30","60","120","240","Custom");
            AutomationProperties.SetAutomationId(interval,"ProtectionInterval");
            interval.SelectedIndex = Array.IndexOf(Intervals, policy.Minutes);
            if(interval.SelectedIndex<0) interval.SelectedIndex=Intervals.Length;
            panel.Children.Add(interval);
            var custom=CountField("Custom interval in minutes (1–240)",policy.Minutes,240);
            void SetInterval()=>custom.Visibility=interval.SelectedIndex==Intervals.Length?Visibility.Visible:Visibility.Collapsed;
            interval.SelectionChanged+=(_,_)=>SetInterval();
            SetInterval();
            panel.Children.Add(custom);
            var pause = ProtectionChoice(L("Pause automatic protection", "إيقاف تلقائي مؤقت"),
                L("Running", "تشغيل"), L("15 minutes", "١٥ دقيقة"), L("1 hour", "ساعة"), L("Until resumed", "حتى الاستئناف"), L("Keep current pause", "احتفظ بالتوقف"));
            pause.SelectedIndex = policy.Paused(DateTimeOffset.UtcNow) ? 4 : 0;
            panel.Children.Add(pause);
            var desktops=Option("VirtualDesktops","Remember virtual desktops with window positions and try to restore them",policy.VirtualDesktops);
            var compression=Option("Compression","Compress new captures before protecting them for this account",policy.Compress);
            var thumbnails=Option("Thumbnails","Include small window previews in manual captures. Selected non-browser windows may show sensitive content.",policy.Thumbnails);
            var layout = Option("ProtectionLayout", L("Save window size, position and maximized state", "حفظ حجم النوافذ وموضعها"), policy.Layout);
            var dirty = Option("ProtectionDirty", L("Detect unsaved markers without keeping titles or content", "اكتشاف العمل غير المحفوظ دون حفظ العناوين"), policy.Unsaved);
            var files = Option("ProtectionFiles", L("Include editor files, developer projects and Terminal folders", "تضمين مراجع الملفات والمشاريع والطرفية"), policy.Documents);
            var browser = ProtectionChoice(L("Browser sessions", "جلسات المتصفح"), "None", "Smart", "Captured", "Native");
            browser.SelectedIndex = ReferenceEquals(sender,BrowserControl) && policy.Browser==0 ? 1 : policy.Browser;
            panel.Children.Insert(2,browser);
            panel.Children.Insert(3,Help("Automatic protection reads regular tabs in Smart and Captured modes. Without a connector, visible browser tabs may switch briefly. Studio tries to return to your original tab. Keep the window unminimized. Hidden schemes default to HTTPS. Choose None to skip browsers."));
            var connector=new StackPanel {Spacing=6};
            connector.Children.Add(Help("Live tabs · optional local connector for Brave, Chrome and Edge. Load the supplied extension folder in the browser, paste its 32-letter ID here, then pair and click the extension icon. Pairing takes effect immediately. Only pair your own copy."));
            var code=new TextBox {PlaceholderText="Extension ID",MaxLength=32};
            AutomationProperties.SetName(code,"Extension ID");
            connector.Children.Add(code);
            var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
            var pair=new Button {Content="Pair live tabs"};
            var disconnect=new Button {Content="Remove pairing"};
            row.Children.Add(pair);
            row.Children.Add(disconnect);
            connector.Children.Add(row);
            var state=new TextBlock {TextWrapping=TextWrapping.Wrap};
            connector.Children.Add(state);
            pair.Click+=(_,_)=>{
                try { LiveTabs.Pair(code.Text.Trim()); state.Text="Paired. Click the extension icon in a regular browser window to connect."; }
                catch(Exception ex) when(ex is not OutOfMemoryException) { state.Text="Check the ID. Remove a previous pairing before replacing it [B13]"; }
            };
            disconnect.Click+=(_,_)=>{
                try { LiveTabs.Disconnect(); state.Text="Pairing removed. Turn off the extension in your browser."; }
                catch(Exception ex) when(ex is not OutOfMemoryException) { state.Text="Could not remove pairing [B14]"; }
            };
            panel.Children.Insert(4,connector);
            AutomationProperties.SetAutomationId(browser,"ProtectionBrowser");
            var media=Option("ProtectionMedia","Remember VLC media files and playback positions when available",policy.Media);
            var siteOnly=Option("ProtectionSiteOnly","Save website origins only. Restore opens the site home page instead of the original path. Applies to Smart and Captured tabs.",policy.SiteOnly);
            var dedup=Option("ProtectionDedup",L("Avoid repeated tabs","منع تكرار علامات التبويب"),policy.DeduplicateTabs);
            var blocked = new TextBox { Header = L("Excluded domains or exact web addresses without queries, one per line", "المواقع المستبعدة، نطاق في كل سطر"),
                Text = string.Join("\r",policy.BlockedSites), AcceptsReturn = true, MinHeight = 68 };
            panel.Children.Add(blocked);
            panel.Children.Add(Help(L("Smart and Captured read supported regular browser session files for running browsers. Queries and fragments are removed. Native delegates to the browser and cannot use site rules. Saved file and tab lists can be stale.",
                "تُقرأ الجلسات العادية للمتصفحات قيد التشغيل. قد تكون بيانات الملفات والصفحات قديمة.")));
            var safety = Option("ProtectionUndo", L("Save all eligible apps and folders before restore for undo", "احفظ التطبيقات والمجلدات قبل الاستعادة للتراجع"), policy.BeforeRestore);
            var guard = Option("HibernateGuard", L("Save and pin a checkpoint before hibernating", "حفظ نقطة قبل الإسبات وتثبيتها"),policy.HibernateGuard);
            var archive = Option("ProtectionArchive", L("Archive older automatic captures in hourly and daily tiers", "أرشفة اللقطات القديمة حسب الساعة واليوم"), policy.Archive);
            var keep=CountField(L("Recent captures to keep (1–1000)","عدد اللقطات الحديثة"),policy.Keep,1000);
            panel.Children.Add(keep);
            panel.Children.Add(Help(L("Exclusions apply. Quit in the tray stops the current session. Pause affects automatic protection only. Undo reopens reviewed items and never closes windows.",
                "تُطبّق الاستثناءات. الإغلاق ينهي الاستوديو. التراجع يفتح العناصر المراجعة فقط ولا يغلق النوافذ.")));
            var backup=new TextBox { Header="Automatic backup folder", IsReadOnly=true, Text=policy.BackupFolder,
                PlaceholderText="Off" };
            panel.Children.Add(backup);
            var choose=new Button {Content="Choose local folder"};
            var clear=new Button {Content="Stop backups"};
            choose.Click+=async (_,_)=>{
                if(_ownerWindow==null) return;
                try
                {
                    var picked=await new Microsoft.Windows.Storage.Pickers.FolderPicker(_ownerWindow.AppWindow.Id).PickSingleFolderAsync();
                    if(picked==null) return;
                    if(LocalCaptureStore.CanBackUp(picked.Path)) backup.Text=picked.Path;
                    else PageHint.Text="Choose a direct local folder outside Studio data [B16].";
                }
                catch(Exception ex) when(ex is not OutOfMemoryException) { PageHint.Text="Folder unavailable [B16]."; }
            };
            clear.Click+=(_,_)=>backup.Text="";
            var backupActions=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
            backupActions.Children.Add(choose);
            backupActions.Children.Add(clear);
            panel.Children.Add(backupActions);
            panel.Children.Add(Help("After Save, new captures are copied there for this Windows account. Use a private folder outside cloud sync. Copies remain until you remove them. Import a .srse file from Recovery Kit."));
            var tuning=new TuningPanel(policy.Tuning??new DesktopTuning());
            panel.Children.Add(tuning.View);
            var dialog = new ContentDialog { XamlRoot = root, Title = L("Protection and recovery", "الحماية والاستعادة"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 400 },
                PrimaryButtonText = L("Save", "حفظ"), CloseButtonText = L("Cancel", "إلغاء"),
                DefaultButton = ContentDialogButton.Close, FlowDirection = this.FlowDirection };
            if (await ShowPageAsync(dialog) != ContentDialogResult.Primary || !MayReviewDesktopReport || _preferences != prefs) return;
            if(new[]{age.Value,keep.Value,custom.Value}.Any(v=>!double.IsFinite(v)||Math.Truncate(v)!=v))
            { Status.Text="Enter whole numbers for recovery age, interval and retention [B18]. Settings unchanged."; return; }
            var advanced=tuning.Read();
            if(!advanced.IsValid()) { Status.Text="Check launch order. Use a unique app.exe and optional delay from 0 to 15 seconds per line [B15]. Settings unchanged."; return; }
            SaveProtection(prefs, policy with
            {
                AutomaticUpdates=updates.IsChecked==true, ProtectAfterExit=separate.IsChecked==true, BackupFolder=backup.Text, CloseToTray=background.IsChecked==true,
                Tuning=advanced==new DesktopTuning()?null:advanced,
                PauseIdle=idle.IsChecked==true, PauseFullscreen=fullscreen.IsChecked==true,
                CaptureHotkey=shortcut.IsChecked==true, NotifySaved=notify.IsChecked==true,
                Enabled = active.IsChecked == true, Tray = tray.IsChecked == true || background.IsChecked==true, OfferLatest = offer.IsChecked == true,
                Changes = changes.IsChecked == true, Minutes = interval.SelectedIndex==Intervals.Length?(int)custom.Value:Intervals[interval.SelectedIndex],
                ReviewEverySignIn=always.IsChecked==true, CrashPrompt=crash.IsChecked==true, MaxAgeHours=(int)age.Value,
                HibernateGuard = guard.IsChecked == true,
                VirtualDesktops=desktops.IsChecked==true, Compress=compression.IsChecked==true, Thumbnails=thumbnails.IsChecked==true,
                Layout = layout.IsChecked == true, SiteOnly=siteOnly.IsChecked==true, Media=media.IsChecked==true, Documents = files.IsChecked == true, Unsaved = dirty.IsChecked == true,
                Browser = browser.SelectedIndex, DeduplicateTabs=dedup.IsChecked==true, BlockedSites = blocked.Text.Replace('\r','\n').Split('\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                Archive = archive.IsChecked == true, Keep = (int)keep.Value, BeforeRestore = safety.IsChecked == true,
                PauseUntil = pause.SelectedIndex switch { 1 => DateTimeOffset.UtcNow.AddMinutes(15),
                    2 => DateTimeOffset.UtcNow.AddHours(1), 3 => DateTimeOffset.MaxValue, 4 => policy.PauseUntil, _ => null }
            }, startup.IsChecked == true);
            _=RefreshScoreAsync();
            Status.Text = shortcut.IsChecked==true && _tray?.ShortcutActive!=true ? "Saved. Ctrl+Alt+S unavailable [B12]" :
                tray.IsChecked == true && _tray?.Active != true ?
                L("Tray unavailable. Studio stays visible [B05]", "الرمز غير متاح. ستبقى النافذة ظاهرة [B05]") :
                L("Protection settings saved.", "تم حفظ إعدادات الحماية.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (MayReviewDesktopReport) Status.Text = L("Check protection settings [B01]", "تحقق من إعدادات الحماية [B01]"); }
        finally { _editing = false; }
    }
}
#endif

#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private DesktopTray? _tray;
    private Button? _hide, _undo;
    private WrapRow? _utilities;
    private static readonly int[] Intervals = [1,3,5,10,15,30,60,120,240];
    private static NumberBox CountField(string title,int current,int maximum)=>new()
    {
        Header=title,Minimum=1,Maximum=maximum,Value=current,SmallChange=1,
        SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact
    };
    private bool _firstLoad = true;
    private bool _protecting;
    private DateTimeOffset _next = DateTimeOffset.MaxValue;
    private DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;

    private Button Utility(string id, string title, RoutedEventHandler handler)
    {
        var button = new Button { Content = title };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += handler;
        _utilities!.Children.Add(button);
        return button;
    }

    private void ConfigureProtection(StackPanel actions, Button support)
    {
        // The row wraps rather than scrolling: a hidden scroll edge made the last
        // action look like the end of the list when it was only out of room.
        _utilities = new WrapRow { HorizontalSpacing = 6, VerticalSpacing = 6 };
        actions.Children.Insert(1, _utilities);
        // Protection, Recovery Kit and Diagnostics are rail destinations, and repeating them here
        // was three of the nine equal-weight buttons that made this row a control panel.
        _undo = Utility("DesktopUndo", L("Review undo", "مراجعة التراجع"), UndoClicked);
        _hide = Utility("DesktopTrayHide", L("To tray", "إلى شريط المهام"), (_, _) => _tray?.Hide());
        _utilities.Children.Add(support);
        Utility("DesktopTabs",L("View saved tabs","عرض علامات التبويب"),ShowSavedTabs);
        Utility("DesktopCompare",L("Compare","مقارنة"),CompareClicked);
    }

    private bool _exitRequested;
    internal void ConnectProtection(Window window)
    {
        _ownerWindow = window;
        if (_tray is not null) return;
        try
        {
            _tray = new DesktopTray(window, choice =>
            {
                if (choice == 4 && !IsWriting && !_editing && !_protecting && _phase == Phase.History) { _exitRequested=true; window.Close(); }
                if (choice == 2 && MayReviewDesktopReport && !_editing && _desktopSupportDialog is null)
                    CaptureClicked(this, null!);
                if (choice == 7 && MayReviewDesktopReport && !_editing && _view != null && _filter != null)
                {
                    _filter.Text="";
                    _view.SelectedIndex=2;
                    _view.Focus(FocusState.Programmatic);
                }
                if (choice == 8 && MayReviewDesktopReport && !_editing) UndoClicked(this,null!);
                if (choice == 3) TogglePause();
                if (choice == 5 && _preferences?.Protection.HibernateGuard == true) _ = HibernateAsync(false);
                if (choice == 6) _ = HibernateAsync(true);
            }, () => _preferences?.Protection.Paused(DateTimeOffset.UtcNow) == true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _tray = null; }
        window.Closed+=(_,_)=>{
            RecoveryStartup.End();
            if(!_exitRequested && _preferences?.Protection is {Enabled:true,ProtectAfterExit:true})
                ProtectionHost.Start();
        };
        window.AppWindow.Closing+=(_,eventArgs)=>{
            if(_exitRequested || _preferences?.Protection.ProtectAfterExit==true || _tray?.Active!=true || _preferences?.Protection is not { Enabled:true, CloseToTray:true }
                || _phase!=Phase.History || _editing || _desktopSupportDialog!=null) return;
            eventArgs.Cancel=true;
            _tray.Hide();
        };
    }

    private void ApplyProtection()
    {
        var policy = _preferences?.Protection;
        UpdateDashboard();
        _tray?.Enable(policy?.Tray == true);
        _tray?.SetShortcut(policy?.CaptureHotkey==true);
        if (_hide != null) _hide.Visibility = _tray?.Active == true ? Visibility.Visible : Visibility.Collapsed;
        if (_undo != null) _undo.Visibility = _preferences?.UndoKey is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartProtection()
    {
        if (!_firstLoad) return;
        _firstLoad = false;
        ApplyProtection();
        if (_preferences?.Protection is { } policy)
        {
            if (policy.Enabled) _next = DateTimeOffset.UtcNow.AddMinutes(policy.Minutes);
            UpdateClock();
            if (policy.OfferLatest && _allRows.FirstOrDefault(row => row.CanRestore) is { } newest)
            {
                History.SelectedItem = History.Items.Cast<CaptureHistoryRow>().FirstOrDefault(r => r.Id == newest.Id);
                Status.Text = L("Previous workspace available. Review it before opening anything.",
                    "مساحة العمل السابقة متاحة. راجعها قبل فتح أي شيء.");
            }
        }
        _ = WatchProtectionAsync(_windowToken);
        _ = StudioUpdates.WatchAsync(message=>{
            if(_windowToken.IsCancellationRequested) return;
            Status.Text=message;
            _tray?.Notice(message);
        },_windowToken);
        if (RecoveryStartup.Requested) _ = OfferRecoveryAsync(_windowToken);
    }

    private async Task WatchProtectionAsync(CancellationToken token)
    {
        nint last = 0;
        DateTimeOffset? changed = null;
        bool wasPaused = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(2000, token);
                UpdateClock();
                if (!_visiblePage || _preferences?.Protection is not { Enabled: true } policy) continue;
                var now = DateTimeOffset.UtcNow;
                bool paused = policy.Paused(now);
                if (paused != wasPaused) { wasPaused = paused; ApplyProtection(); }
                if (paused || _editing || _phase != Phase.History) continue;
                if(policy.PauseIdle && DesktopTray.Idle(policy.Tuning?.IdleMinutes??15) || policy.PauseFullscreen && DesktopTray.Fullscreen())
                {
                    ProtectionClock.Text="Automatic capture is waiting for desktop activity.";
                    continue;
                }
                var current = DesktopTray.GetForegroundWindow();
                if (current != last && current != 0)
                {
                    if (last != 0 && policy.Changes) changed = now;
                    last = current;
                }
                if (now >= _next || (policy.Changes && changed.HasValue && now - changed.Value >= TimeSpan.FromSeconds(4)
                    && now - _lastAttempt >= TimeSpan.FromSeconds(30)))
                {
                    changed = null;
                    await SaveBackgroundAsync();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!token.IsCancellationRequested) Status.Text = L("Recorder stopped [B04]", "توقف التسجيل [B04]"); }
    }

    private async Task SaveBackgroundAsync()
    {
        if (_protecting || _windowToken.IsCancellationRequested || !_visiblePage || _editing ||
            _phase != Phase.History || _preferences?.Protection is not { Enabled: true } policy ||
            policy.Paused(DateTimeOffset.UtcNow)) return;
        _protecting = true;
        _lastAttempt = DateTimeOffset.UtcNow;
        _next = _lastAttempt.AddMinutes(policy.Minutes);
        try
        {
            var result = await Task.Run(() => LocalCaptureStore.ProtectWorkspaceAsync(false, _windowToken), _windowToken);
            if (!MayReviewDesktopReport || _editing || _desktopSupportDialog != null || _request != null) return;
            if (result == CheckpointResult.Saved)
            {
                if(policy.NotifySaved) _tray?.NotifySaved();
                var chosen = (History.SelectedItem as CaptureHistoryRow)?.Id;
                await RefreshHistoryAsync(L("Automatic checkpoint verified.", "تم التحقق من نقطة الحفظ التلقائية."));
                if (chosen.HasValue && MayReviewDesktopReport)
                    History.SelectedItem = History.Items.Cast<CaptureHistoryRow>().FirstOrDefault(r => r.Id == chosen);
            }
            else if (result==CheckpointResult.Unchanged)
                Status.Text="No eligible items were available for automatic capture.";
            else if (result!=CheckpointResult.LeaseBusy)
                Status.Text = result == CheckpointResult.CapacityReached ? L("History full [A03]", "السجل ممتلئ [A03]") :
                    L("Automatic checkpoint unavailable [B02]", "الحفظ التلقائي غير متاح [B02]");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (MayReviewDesktopReport) Status.Text = L("Checkpoint not verified [B03]", "لم يتم التحقق من الحفظ [B03]"); }
        finally { _protecting = false; }
    }

    private async void UndoClicked(object sender, RoutedEventArgs args)
    {
        if (!MayReviewDesktopReport || _preferences?.UndoKey is not { } key) return;
        var row = _allRows.FirstOrDefault(r => RowKey(r) == key);
        if (row?.Digest is not { } digest)
        {
            Status.Text = L("Undo checkpoint unavailable [U01]", "نقطة التراجع غير متاحة [U01]");
            return;
        }
        Present(Phase.Restoring);
        await ShowReviewWindowAsync(row.Id, digest, _windowToken);
    }

    private void TogglePause()
    {
        if (_editing || _preferences is not { Protection.Enabled: true } current) return;
        try
        {
            var policy = current.Protection;
            SaveProtection(current, policy with { PauseUntil = policy.Paused(DateTimeOffset.UtcNow)
                ? null : DateTimeOffset.MaxValue }, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Status.Text = "Protection [B01]"; }
    }

    private void SaveProtection(DesktopPreferences prefs, DesktopProtection policy, bool? startup)
    {
        using var lease = LocalCaptureStore.OpenProfile(_profile).CreateCheckpointWriteLease().TryAcquire()
            ?? throw new IOException();
        var settings = DesktopPreferenceStore.ForCurrentUser();
        var next = prefs.Edit(prefs.Theme, null, null) with { Protection = policy };
        bool prior = DesktopTray.AtSignIn();
        bool change = startup.HasValue && startup.Value != prior;
        if (change) DesktopTray.SetSignIn(!prior);
        try { settings.Write(next); }
        catch { if (change) DesktopTray.SetSignIn(prior); throw; }
        _preferences = next;
        _next = DateTimeOffset.UtcNow.AddMinutes(policy.Minutes);
        ApplyProtection();
    }

    private static ComboBox ProtectionChoice(string label, params string[] options)
    {
        var control = new ComboBox { Header = label, ItemsSource = options, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(control, label);
        return control;
    }

    private async void EditProtection(object sender, RoutedEventArgs args)
    {
        if (_editing || !MayReviewDesktopReport || _preferences is not { } prefs || XamlRoot is not { } root) return;
        _editing = true;
        try
        {
            var policy = prefs.Protection;
            var health = await Task.Run(() => LocalCaptureStore.OpenProfile(_profile).Health(_windowToken), _windowToken);
            if (!MayReviewDesktopReport) return;
            var panel = new StackPanel { Spacing = 8 };
            CheckBox Option(string id, string title, bool value)
            {
                var option = new CheckBox { Content = ReportText(title), IsChecked = value };
                AutomationProperties.SetAutomationId(option, id);
                AutomationProperties.SetName(option, title);
                panel.Children.Add(option);
                return option;
            }
            panel.Children.Add(ReportText(L($"Verified: {health.Readable} · Unavailable: {health.Unavailable} · Archived: {health.Archived} · Pinned: {health.Pins}",
                $"تم التحقق: {health.Readable} · غير متاح: {health.Unavailable} · الأرشيف: {health.Archived} · مثبت: {health.Pins}")));
            panel.Children.Add(ReportText(health.CanRecord ? L("Recorder checks ready", "التسجيل متاح") :
                L("Check space, power and history capacity [B02]", "تحقق من المساحة والطاقة والسجل [B02]")));
            var startup = Option("ProtectionStartup", L("Start at sign-in. With separate protection enabled, start in the background.", "افتح الاستوديو عند تسجيل الدخول"), DesktopTray.AtSignIn());
            var offer = Option("ProtectionOffer", L("Select the latest readable capture on opening", "حدد أحدث لقطة قابلة للقراءة"), policy.OfferLatest);
            var crash = Option("ProtectionCrash",L("Offer recovery after an unexpected restart or interrupted protection", "مراجعة بعد إعادة التشغيل غير المتوقعة"),policy.CrashPrompt);
            var age=CountField(L("Maximum recovery age in hours (1–8760)","أقصى عمر للاستعادة بالساعات"),policy.MaxAgeHours,8760);
            panel.Children.Add(age);
            var always=Option("ReviewEverySignIn",L("Offer a recent workspace at every sign-in, including normal restarts","اقتراح الاستعادة عند كل تسجيل دخول"),policy.ReviewEverySignIn);
            var tray = Option("ProtectionTray", L("Show tray icon and allow hiding to tray", "أظهر رمز شريط المهام"), policy.Tray);
            var background=Option("CloseToTray","Keep protection running when I close the dashboard. Choose Quit in the tray to stop.",policy.CloseToTray);
            var updates=Option("AutomaticUpdates","Automatically check GitHub and download verified updates at startup and daily while running. Review and install from About.",policy.AutomaticUpdates);
            var separate=Option("ProtectAfterExit","Continue after Studio exits using a separate protection process. Use its tray menu to stop. Overrides close to tray.",policy.ProtectAfterExit);
            var active = Option("ProtectionActive", L("Automatic protection · save all eligible apps, regular browser sessions and folders while running",
                "احفظ كل التطبيقات والمجلدات المؤهلة تلقائيًا أثناء التشغيل"), policy.Enabled);
            panel.Children.Remove(active);
            panel.Children.Insert(0,active);
            panel.Children.Insert(1,ReportText("Choose how to run protection. The separate process works while signed in. Enable Start at sign-in to resume after restart. Leave both recovery options off for no prompts."));
            var idle=Option("PauseIdle","Pause automatic capture when idle",policy.PauseIdle);
            var fullscreen=Option("PauseFullscreen","Pause automatic capture during presentations and full-screen games",policy.PauseFullscreen);
            var shortcut=Option("CaptureShortcut","Ctrl+Alt+S opens capture review while Studio is running",policy.CaptureHotkey);
            var notify=Option("NotifySaved","Notify when automatic snapshots are saved (requires tray)",policy.NotifySaved);
            var changes = Option("ProtectionChanges", L("Also check on app switches and suspend", "تحقق عند تبديل التطبيق والتعليق"), policy.Changes);
            var interval = ProtectionChoice(L("Interval (minutes)", "الفاصل بالدقائق"), "1","3","5","10","15","30","60","120","240","Custom");
            AutomationProperties.SetAutomationId(interval,"ProtectionInterval");
            interval.SelectedIndex = Array.IndexOf(Intervals, policy.Minutes);
            if(interval.SelectedIndex<0) interval.SelectedIndex=Intervals.Length;
            panel.Children.Add(interval);
            var custom=CountField("Custom interval in minutes (1–240)",policy.Minutes,240);
            void SetInterval()=>custom.Visibility=interval.SelectedIndex==Intervals.Length?Visibility.Visible:Visibility.Collapsed;
            interval.SelectionChanged+=(_,_)=>SetInterval();
            SetInterval();
            panel.Children.Add(custom);
            var pause = ProtectionChoice(L("Pause automatic protection", "إيقاف تلقائي مؤقت"),
                L("Running", "تشغيل"), L("15 minutes", "١٥ دقيقة"), L("1 hour", "ساعة"), L("Until resumed", "حتى الاستئناف"), L("Keep current pause", "احتفظ بالتوقف"));
            pause.SelectedIndex = policy.Paused(DateTimeOffset.UtcNow) ? 4 : 0;
            panel.Children.Add(pause);
            var desktops=Option("VirtualDesktops","Remember virtual desktops with window positions and try to restore them",policy.VirtualDesktops);
            var compression=Option("Compression","Compress new captures before protecting them for this account",policy.Compress);
            var thumbnails=Option("Thumbnails","Include small window previews in manual captures. Selected non-browser windows may show sensitive content.",policy.Thumbnails);
            var layout = Option("ProtectionLayout", L("Save window size, position and maximized state", "حفظ حجم النوافذ وموضعها"), policy.Layout);
            var dirty = Option("ProtectionDirty", L("Detect unsaved markers without keeping titles or content", "اكتشاف العمل غير المحفوظ دون حفظ العناوين"), policy.Unsaved);
            var files = Option("ProtectionFiles", L("Include editor files, developer projects and Terminal folders", "تضمين مراجع الملفات والمشاريع والطرفية"), policy.Documents);
            var browser = ProtectionChoice(L("Browser sessions", "جلسات المتصفح"), "None", "Smart", "Captured", "Native");
            browser.SelectedIndex = ReferenceEquals(sender,BrowserControl) && policy.Browser==0 ? 1 : policy.Browser;
            panel.Children.Insert(2,browser);
            panel.Children.Insert(3,ReportText("Automatic protection reads regular tabs in Smart and Captured modes. Without a connector, visible browser tabs may switch briefly. Studio tries to return to your original tab. Keep the window unminimized. Hidden schemes default to HTTPS. Choose None to skip browsers."));
            var connector=new StackPanel {Spacing=6};
            connector.Children.Add(ReportText("Live tabs · optional local connector for Brave, Chrome and Edge. Load the supplied extension folder in the browser, paste its 32-letter ID here, then pair and click the extension icon. Pairing takes effect immediately. Only pair your own copy."));
            var code=new TextBox {PlaceholderText="Extension ID",MaxLength=32};
            AutomationProperties.SetName(code,"Extension ID");
            connector.Children.Add(code);
            var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
            var pair=new Button {Content="Pair live tabs"};
            var disconnect=new Button {Content="Remove pairing"};
            row.Children.Add(pair);
            row.Children.Add(disconnect);
            connector.Children.Add(row);
            var state=new TextBlock {TextWrapping=TextWrapping.Wrap};
            connector.Children.Add(state);
            pair.Click+=(_,_)=>{
                try { LiveTabs.Pair(code.Text.Trim()); state.Text="Paired. Click the extension icon in a regular browser window to connect."; }
                catch(Exception ex) when(ex is not OutOfMemoryException) { state.Text="Check the ID. Remove a previous pairing before replacing it [B13]"; }
            };
            disconnect.Click+=(_,_)=>{
                try { LiveTabs.Disconnect(); state.Text="Pairing removed. Turn off the extension in your browser."; }
                catch(Exception ex) when(ex is not OutOfMemoryException) { state.Text="Could not remove pairing [B14]"; }
            };
            panel.Children.Insert(4,connector);
            AutomationProperties.SetAutomationId(browser,"ProtectionBrowser");
            var media=Option("ProtectionMedia","Remember VLC media files and playback positions when available",policy.Media);
            var siteOnly=Option("ProtectionSiteOnly","Save website origins only. Restore opens the site home page instead of the original path. Applies to Smart and Captured tabs.",policy.SiteOnly);
            var dedup=Option("ProtectionDedup",L("Avoid repeated tabs","منع تكرار علامات التبويب"),policy.DeduplicateTabs);
            var blocked = new TextBox { Header = L("Excluded domains or exact web addresses without queries, one per line", "المواقع المستبعدة، نطاق في كل سطر"),
                Text = string.Join("\r",policy.BlockedSites), AcceptsReturn = true, MinHeight = 68 };
            panel.Children.Add(blocked);
            panel.Children.Add(ReportText(L("Smart and Captured read supported regular browser session files for running browsers. Queries and fragments are removed. Native delegates to the browser and cannot use site rules. Saved file and tab lists can be stale.",
                "تُقرأ الجلسات العادية للمتصفحات قيد التشغيل. قد تكون بيانات الملفات والصفحات قديمة.")));
            var safety = Option("ProtectionUndo", L("Save all eligible apps and folders before restore for undo", "احفظ التطبيقات والمجلدات قبل الاستعادة للتراجع"), policy.BeforeRestore);
            var guard = Option("HibernateGuard", L("Save and pin a checkpoint before hibernating", "حفظ نقطة قبل الإسبات وتثبيتها"),policy.HibernateGuard);
            var archive = Option("ProtectionArchive", L("Archive older automatic captures in hourly and daily tiers", "أرشفة اللقطات القديمة حسب الساعة واليوم"), policy.Archive);
            var keep=CountField(L("Recent captures to keep (1–1000)","عدد اللقطات الحديثة"),policy.Keep,1000);
            panel.Children.Add(keep);
            panel.Children.Add(ReportText(L("Exclusions apply. Quit in the tray stops the current session. Pause affects automatic protection only. Undo reopens reviewed items and never closes windows.",
                "تُطبّق الاستثناءات. الإغلاق ينهي الاستوديو. التراجع يفتح العناصر المراجعة فقط ولا يغلق النوافذ.")));
            var backup=new TextBox { Header="Automatic backup folder", IsReadOnly=true, Text=policy.BackupFolder,
                PlaceholderText="Off" };
            panel.Children.Add(backup);
            var choose=new Button {Content="Choose local folder"};
            var clear=new Button {Content="Stop backups"};
            choose.Click+=async (_,_)=>{
                if(_ownerWindow==null) return;
                try
                {
                    var picked=await new Microsoft.Windows.Storage.Pickers.FolderPicker(_ownerWindow.AppWindow.Id).PickSingleFolderAsync();
                    if(picked==null) return;
                    if(LocalCaptureStore.CanBackUp(picked.Path)) backup.Text=picked.Path;
                    else PageHint.Text="Choose a direct local folder outside Studio data [B16].";
                }
                catch(Exception ex) when(ex is not OutOfMemoryException) { PageHint.Text="Folder unavailable [B16]."; }
            };
            clear.Click+=(_,_)=>backup.Text="";
            var backupActions=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
            backupActions.Children.Add(choose);
            backupActions.Children.Add(clear);
            panel.Children.Add(backupActions);
            panel.Children.Add(ReportText("After Save, new captures are copied there for this Windows account. Use a private folder outside cloud sync. Copies remain until you remove them. Import a .srse file from Recovery Kit."));
            var tuning=new TuningPanel(policy.Tuning??new DesktopTuning());
            panel.Children.Add(tuning.View);
            var dialog = new ContentDialog { XamlRoot = root, Title = L("Protection and recovery", "الحماية والاستعادة"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 400 },
                PrimaryButtonText = L("Save", "حفظ"), CloseButtonText = L("Cancel", "إلغاء"),
                DefaultButton = ContentDialogButton.Close, FlowDirection = this.FlowDirection };
            if (await ShowPageAsync(dialog) != ContentDialogResult.Primary || !MayReviewDesktopReport || _preferences != prefs) return;
            if(new[]{age.Value,keep.Value,custom.Value}.Any(v=>!double.IsFinite(v)||Math.Truncate(v)!=v))
            { Status.Text="Enter whole numbers for recovery age, interval and retention [B18]. Settings unchanged."; return; }
            var advanced=tuning.Read();
            if(!advanced.IsValid()) { Status.Text="Check launch order. Use a unique app.exe and optional delay from 0 to 15 seconds per line [B15]. Settings unchanged."; return; }
            SaveProtection(prefs, policy with
            {
                AutomaticUpdates=updates.IsChecked==true, ProtectAfterExit=separate.IsChecked==true, BackupFolder=backup.Text, CloseToTray=background.IsChecked==true,
                Tuning=advanced==new DesktopTuning()?null:advanced,
                PauseIdle=idle.IsChecked==true, PauseFullscreen=fullscreen.IsChecked==true,
                CaptureHotkey=shortcut.IsChecked==true, NotifySaved=notify.IsChecked==true,
                Enabled = active.IsChecked == true, Tray = tray.IsChecked == true || background.IsChecked==true, OfferLatest = offer.IsChecked == true,
                Changes = changes.IsChecked == true, Minutes = interval.SelectedIndex==Intervals.Length?(int)custom.Value:Intervals[interval.SelectedIndex],
                ReviewEverySignIn=always.IsChecked==true, CrashPrompt=crash.IsChecked==true, MaxAgeHours=(int)age.Value,
                HibernateGuard = guard.IsChecked == true,
                VirtualDesktops=desktops.IsChecked==true, Compress=compression.IsChecked==true, Thumbnails=thumbnails.IsChecked==true,
                Layout = layout.IsChecked == true, SiteOnly=siteOnly.IsChecked==true, Media=media.IsChecked==true, Documents = files.IsChecked == true, Unsaved = dirty.IsChecked == true,
                Browser = browser.SelectedIndex, DeduplicateTabs=dedup.IsChecked==true, BlockedSites = blocked.Text.Replace('\r','\n').Split('\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                Archive = archive.IsChecked == true, Keep = (int)keep.Value, BeforeRestore = safety.IsChecked == true,
                PauseUntil = pause.SelectedIndex switch { 1 => DateTimeOffset.UtcNow.AddMinutes(15),
                    2 => DateTimeOffset.UtcNow.AddHours(1), 3 => DateTimeOffset.MaxValue, 4 => policy.PauseUntil, _ => null }
            }, startup.IsChecked == true);
            _=RefreshScoreAsync();
            Status.Text = shortcut.IsChecked==true && _tray?.ShortcutActive!=true ? "Saved. Ctrl+Alt+S unavailable [B12]" :
                tray.IsChecked == true && _tray?.Active != true ?
                L("Tray unavailable. Studio stays visible [B05]", "الرمز غير متاح. ستبقى النافذة ظاهرة [B05]") :
                L("Protection settings saved.", "تم حفظ إعدادات الحماية.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (MayReviewDesktopReport) Status.Text = L("Check protection settings [B01]", "تحقق من إعدادات الحماية [B01]"); }
        finally { _editing = false; }
    }
}
#endif
