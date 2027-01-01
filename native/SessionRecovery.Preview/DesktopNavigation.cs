#if SESSION_RECOVERY_DESKTOP_TEST
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private void SyncFooterLabel()
    {
        if (ThemeButtonLabel is null) return;
        ThemeButtonLabel.Visibility = Destinations.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HighlightPage(string key)
    {
        var items=Destinations.MenuItems.OfType<NavigationViewItem>().ToArray();
        var active=items.FirstOrDefault(tab=>tab.Tag as string==key)??CaptureDestination;
        foreach(var tab in items)
            if(!ReferenceEquals(tab,active) && tab.IsSelected) tab.IsSelected=false;
        SelectDestination(active);
        if(!active.IsSelected) active.IsSelected=true;
    }

    private void ConfigureDesktopNavigation()
    {
        // The footer label goes away when the pane collapses to icons; the icon, the tooltip and
        // the accessible name stay, so nothing is lost but a word.
        Destinations.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => SyncFooterLabel());
        SyncFooterLabel();
        // The footer label is written here, not only when the theme changes: desktop mode returns
        // before AnnounceTheme runs, which left the word in English on an Arabic window.
        AnnounceTheme();
        BrandLabel.Text="Session Recovery";
        // The design wants a dark rail in every theme. A theme-dictionary lookup taken
        // here followed the session theme rather than the app's, which produced a pale
        // rail with pale ink in one of the four theme combinations. So the rail carries
        // its own pair, and only high contrast hands the choice back to Windows.
        bool highContrast;
        try { highContrast=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast; }
        catch(Exception ex) when(ex is not OutOfMemoryException) { highContrast=false; }
        Microsoft.UI.Xaml.Media.Brush onRail;
        if(highContrast)
        {
            onRail=(Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["StudioOnRail"];
        }
        else
        {
            Destinations.Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,0x0B,0x11,0x19));
            onRail=new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,0xF4,0xF5,0xFF));
        }
        // The pane toggle and the item states read these; without them a light session
        // would draw its own dark glyph on the dark rail.
        foreach(var key in new[]{"NavigationViewButtonForeground","NavigationViewButtonForegroundPointerOver",
            "NavigationViewButtonForegroundPressed","NavigationViewItemForeground",
            "NavigationViewItemForegroundSelected","NavigationViewItemForegroundPointerOver",
            "NavigationViewItemForegroundPressed"})
            Destinations.Resources[key]=onRail;
        BrandLabel.Foreground=onRail;
        Destinations.OpenPaneLength=222;
        Destinations.PaneDisplayMode=NavigationViewPaneDisplayMode.Auto;
        CaptureDestination.Content=Local("Overview","نظرة عامة");
        AutomationProperties.SetName(CaptureDestination,(string)CaptureDestination.Content);
        ToolTipService.SetToolTip(CaptureDestination,CaptureDestination.Content);
        CaptureDestination.Icon=new FontIcon {Glyph="\uE80F", Foreground=onRail};
        CaptureDestination.Foreground=onRail;
        CaptureDestination.Tag="Dashboard";
        void Add(string key,string en,string ar,string icon)
        {
            var item=new NavigationViewItem {Content=Local(en,ar),Tag=key,
                Foreground=onRail,
                Icon=new FontIcon {Glyph=icon, Foreground=onRail},
                SelectsOnInvoked=key != "Restore"};
            AutomationProperties.SetAutomationId(item,"DesktopNav"+key);
            Destinations.MenuItems.Add(item);
        }
        Add("Snapshots","Snapshots","اللقطات","\uE81C");
        Add("Workspaces","Workspaces","مساحات العمل","\uE8F1");
        Add("Exclusions","Exclusions","الاستثناءات","\uE711");
        Add("Kit","Recovery Kit","حزمة الاستعادة","\uE7B8");
        Add("Settings","Settings","الإعدادات","\uE713");
        Add("Diagnostics","Diagnostics","التشخيص","\uE9D9");
        Add("Protection","Automatic protection","الحماية التلقائية","\uEA18");
        Add("Restore","Restore a session","استعادة جلسة","\uE777");
        Destinations.ItemInvoked+=(_,args)=>
        {
            if(args.InvokedItemContainer is not NavigationViewItem {Tag:string key} || _capturePage==null) return;
            _capturePage.OpenSection(key);
            DispatcherQueue.TryEnqueue(()=>HighlightPage(_capturePage?.CurrentSection??"Dashboard"));
        };
    }
}

public sealed partial class StudioCapture
{
    private string _section="Dashboard";
    private string? _inlineSection;
    internal string CurrentSection=>_inlineSection??_section;
    private LocalCaptureSummary? _latestSummary;
    private bool _boundDashboard;

    internal bool OpenSection(string key)
    {
        // A rail destination is a way out of the restore surface, not a request to bring it back.
        // Selecting Settings from there used to re-activate the restore window and go nowhere, so
        // the rail was inert on that page and every surface after it was the same picture.
        if(_reviewWindow is { } review)
        {
            review.Close();
            if(!_visiblePage) return false;
        }
        if(_visiblePage && _phase==Phase.Restoring) Present(Phase.History);
        if(_pageResult!=null)
        {
            EndPage();
            DispatcherQueue.TryEnqueue(()=>{ OpenSection(key); SectionChanged?.Invoke(CurrentSection); });
            return true;
        }
        if (!MayReviewDesktopReport || _editing || _desktopSupportDialog!=null || _filter==null || _view==null) return false;
        _inlineSection=key is "Exclusions" or "Kit" or "Settings" or "Diagnostics" or "About" or "Protection" ? key:null;
        switch(key)
        {
            case "Dashboard": case "Snapshots": case "Workspaces":
                _section=key;
                _filter.Text="";
                _view.SelectedIndex=key=="Workspaces"?2:0;
                ApplyHistoryFilter();
                Status.Text=key=="Workspaces" ? L("Choose Save desktop as workspace, select items, then give the capture a name.","اختر حفظ سطح المكتب كمساحة عمل، حدد العناصر، ثم سمِّ اللقطة.") :
                    L("Select a snapshot to review or restore. Nothing opens until you confirm.","اختر لقطة للمراجعة أو الاستعادة. لا يُفتح شيء حتى تؤكد.");
                UpdateDashboard();
                break;
            case "Exclusions": EditPreferences("Exclusions",null!); break;
            case "Kit": TransferClicked(this,null!); break;
            case "Protection": EditProtection(this,null!); break;
            case "Settings": OpenSettingsPage(); break;
            case "Diagnostics": InsightsClicked(this,null!); break;
            case "About": ShowAbout(); break;
            case "Restore":
                if(History.SelectedItem is not CaptureHistoryRow {CanRestore:true})
                {
                    _filter.Text="";
                    _view.SelectedIndex=0;
                    ApplyHistoryFilter();
                }
                if (History.SelectedItem is CaptureHistoryRow {CanRestore:true}) OpenRestoreClicked(this,null!);
                else Status.Text=L("No readable snapshot yet. Choose Capture now, select items and save.","لا لقطة مقروءة بعد. اختر التقاط الآن، حدد العناصر واحفظ.");
                break;
        }
        return true;
    }

    private async void ShowAbout()
    {
        if(XamlRoot is not { } root) return;
        _editing=true;
        try
        {
            var body=new StackPanel {Spacing=14};
            body.Children.Add(ReportText($"Session Recovery Studio · Native C# · x64 · {typeof(StudioCapture).Assembly.GetName().Version}\nWindows build {Environment.OSVersion.Version.Build}\n\nLocal storage for this Windows account. Previous installations keep their own snapshots.\n\nUse Support report to preview diagnostic information before copying it. No automatic uploads.\n\nUpdate checks contact GitHub without sharing captures or settings. Configure automatic downloads in Automatic protection."));
            body.Children.Add(new HyperlinkButton { Content="View public releases on GitHub", NavigateUri=new Uri("https://github.com/Bilalmesk/session-recovery/releases") });
            VersionCopy(body);
            AddUpdateControls(body);
            var dialog=new ContentDialog {XamlRoot=root,Title=L("About","حول"),Content=body,
                CloseButtonText=L("Close","إغلاق")};
            await ShowPageAsync(dialog);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { Status.Text=L("About unavailable [D06]","حول غير متاح [D06]"); }
        finally { _editing=false; }
    }

    private void UpdateDashboard()
    {
        if(!DesktopTestBuild.Active || !_ready || _pageResult!=null) return;
        if(!_boundDashboard)
        {
            PageAccept.Click+=(_,_)=>EndPage(ContentDialogResult.Primary);
            PageCancel.Click+=(_,_)=>EndPage();
            RetryTabs.Click+=async (_,_)=>{
                if(_phase!=Phase.Review || _draft is not { } draft || _service==null) return;
                var selected=Choices.SelectedItems.OfType<CaptureChoiceRow>().Select(item=>item.Index).ToArray();
                if(selected.Length==0) { Status.Text=L("Select a browser row before reading its tabs.","اختر صف متصفح قبل قراءة تبويباته."); return; }
                RetryTabs.IsEnabled=SaveSelection.IsEnabled=Choices.IsEnabled=false;
                Status.Text=L("Checking selected regular browser windows. Tabs may switch briefly…","يجري فحص نوافذ المتصفح المحددة. قد تتبدل التبويبات لحظيًا…");
                try
                {
                    var next=await _service.RetryBrowserTabsAsync(draft,selected,_windowToken);
                    if(!ReferenceEquals(draft,_draft) || _phase!=Phase.Review) return;
                    _draft=next;
                    DisplayChoices(next);
                    Present(Phase.Review);
                    UpdateReviewStatus();
                    if(!next.NeedsBrowserRetry) Status.Text=L("Browser tabs found. Check the counts and reselect the items you want to save.","وُجدت تبويبات المتصفح. راجع الأعداد وأعد تحديد العناصر التي تريد حفظها.");
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                { if(ReferenceEquals(draft,_draft)) Status.Text=L("Could not refresh tabs [B11]","تعذّر تحديث التبويبات [B11]"); }
                finally
                {
                    RetryTabs.IsEnabled=true;
                    if(_phase==Phase.Review)
                    {
                        Choices.IsEnabled=true;
                        SaveSelection.IsEnabled=Choices.SelectedItems.Count!=0;
                    }
                }
            };
            AutoControl.Click+=EditProtection;
            SizeChanged+=(_,_)=>SizeDashboard();
            ShowHistory.Click+=(_,_)=>{ if(OpenSection("Snapshots")) SectionChanged?.Invoke("Snapshots"); };
            ShowRestore.Click+=(_,_)=>_reviewWindow?.Activate();
            OpenFolder.Click+=async (_,_)=>{
                try
                {
                    var folder=await Windows.Storage.StorageFolder.GetFolderFromPathAsync(LocalCaptureService.DesktopSnapshotsFolder());
                    if(MayReviewDesktopReport && !await Windows.System.Launcher.LaunchFolderAsync(folder)) throw new IOException();
                }
                catch(Exception ex) when(ex is not OutOfMemoryException) { Status.Text=L("Snapshots folder unavailable [D07]","مجلد اللقطات غير متاح [D07]"); }
            };
            DiagnosticAction.Click+=InsightsClicked;
            UndoAction.Click+=UndoClicked;
            LatestAction.Click+=(_,_)=>{
                if(!MayReviewDesktopReport || _editing) return;
                if(_filter!=null) _filter.Text="";
                if(_view!=null) _view.SelectedIndex=0;
                History.SelectedItem=History.Items.OfType<CaptureHistoryRow>().FirstOrDefault(r=>r.CanRestore);
                OpenRestoreClicked(this,null!);
            };
            BrowserControl.Click+=EditProtection;
            _boundDashboard=true;
        }
        // The restore surface lives in its own window in this build, so the page behind it stays
        // the snapshot page. The way back is that window's own close, not a floating button.
        bool restoreElsewhere=_phase==Phase.Restoring && DesktopTestBuild.Active;
        ShowRestore.Visibility=_phase==Phase.Restoring && !restoreElsewhere?Visibility.Visible:Visibility.Collapsed;
        bool show=_phase==Phase.History || restoreElsewhere;
        CaptureBanner.Visibility=_phase==Phase.History || restoreElsewhere?Visibility.Collapsed:Visibility.Visible;
        DesktopBoard.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        SizeDashboard();
        if(!show) return;
        OpenFolder.IsEnabled=LatestAction.IsEnabled=_latestSummary!=null;
        UndoAction.IsEnabled=_preferences?.UndoKey!=null;
        var policy=_preferences?.Protection;
        AutoControl.IsEnabled=BrowserControl.IsEnabled=policy!=null;
        AutoControl.Content=policy?.Enabled!=true?L("Enable automatic protection","تفعيل الحماية التلقائية")
            :policy.Paused(DateTimeOffset.UtcNow)?L("Protection paused","الحماية متوقفة مؤقتًا")
            :L("Manage protection","إدارة الحماية");
        BrowserControl.Content=L(policy?.Browser switch {1=>"Browser tabs · Smart",2=>"Browser tabs · Captured",3=>"Browser · Native",_=>"Enable browser tabs"},
            policy?.Browser switch {1=>"علامات تبويب المتصفح · ذكي",2=>"علامات تبويب المتصفح · ملتقطة",3=>"المتصفح · أصلي",_=>"تفعيل علامات تبويب المتصفح"});
        CaptureNow.Content=_section=="Workspaces"?L("Save desktop as workspace","حفظ كمساحة عمل"):L("Capture now","التقاط الآن");
        PageTitle.Text=_section switch {"Snapshots"=>L("Snapshots","اللقطات"),"Workspaces"=>L("Workspaces","مساحات العمل"),_=>L("Overview","نظرة عامة")};
        var latest=_latestSummary;
        SnapshotCount.Text=_allRows.Count(r=>r.CanRestore).ToString(_culture);
        AppCount.Text=(latest?.Apps??0).ToString(_culture);
        TabCount.Text=(latest?.Tabs??0).ToString(_culture);
        // Four counts as four things: a value over its own label, so the numbers can be scanned
        // instead of parsed out of one sentence. The sentence itself stays as the accessible name,
        // which is what a screen reader and the tests read.
        int snapshotTotal=_allRows.Count(r=>r.CanRestore);
        var counts=new (int Value,string Label)[]
        {
            (snapshotTotal, NativeLanguage.Noun(_culture,snapshotTotal,"snapshot","snapshots","لقطة","لقطتان","لقطات")),
            (latest?.Apps??0, NativeLanguage.Noun(_culture,latest?.Apps??0,"app","apps","تطبيق","تطبيقان","تطبيقات")),
            (latest?.Folders??0, NativeLanguage.Noun(_culture,latest?.Folders??0,"folder","folders","مجلد","مجلدان","مجلدات")),
            (latest?.Tabs??0, NativeLanguage.Noun(_culture,latest?.Tabs??0,"browser tab","browser tabs","علامة تبويب","علامتا تبويب","علامات تبويب"))
        };
        string sentence=latest==null?L("No snapshots yet · Capture now to get started","لا توجد لقطات بعد · استخدم التقاط الآن للبدء"):
            string.Join(" · ",
                NativeLanguage.Count(_culture,snapshotTotal,"snapshot","snapshots","لقطة","لقطتان","لقطات"),
                NativeLanguage.Count(_culture,latest.Apps,"app","apps","تطبيق","تطبيقان","تطبيقات"),
                NativeLanguage.Count(_culture,latest.Folders,"folder","folders","مجلد","مجلدان","مجلدات"),
                NativeLanguage.Count(_culture,latest.Tabs,"browser tab","browser tabs","علامة تبويب","علامتا تبويب","علامات تبويب")) +
            (latest.Browsers>0 && latest.Tabs==0?L(" · Browser session only"," · جلسة متصفح فقط"):"");
        if(LocalCaptureStore.BackupUnavailable) sentence+=" · Backup failed [B16]. Primary capture retained.";
        PageStats.Children.Clear();
        if(latest!=null)
            foreach(var (value,label) in counts)
            {
                var block=new StackPanel { Spacing=0, Margin=new Thickness(0,0,14,0) };
                block.Children.Add(new TextBlock { Text=value.ToString(_culture),
                    Style=(Style)Application.Current.Resources["StudioCardValue"] });
                block.Children.Add(new TextBlock { Text=label,
                    Style=(Style)Application.Current.Resources["StudioCardLabel"] });
                PageStats.Children.Add(block);
            }
        AutomationProperties.SetName(PageStats,sentence);
        Section.Text=_section=="Workspaces"?L("Named workspaces","مساحات عمل مسماة")
            :_section=="Dashboard"?L("Recent snapshots","أحدث اللقطات")
            :L("Snapshot history","سجل اللقطات");
        UpdateClock();
    }

    private int _thumbnailRevision;
    private async void RefreshThumbnails()
    {
        int revision=++_thumbnailRevision;
        WindowStrip.Children.Clear();
        WindowStrip.Visibility=Visibility.Collapsed;
        if(_section!="Snapshots" || _phase!=Phase.History || _preferences?.Protection.Thumbnails!=true ||
            History.SelectedItem is not CaptureHistoryRow {CanRestore:true,Digest:{ } digest} row) return;
        try
        {
            var images=await Task.Run(()=>LocalCaptureStore.OpenProfile(_profile).ReadWindowPreviews(row.Id,digest),_windowToken);
            if(revision!=_thumbnailRevision || _section!="Snapshots" || _phase!=Phase.History || _windowToken.IsCancellationRequested) return;
            foreach(var pixels in images)
            {
                var bitmap=new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(160,90);
                using(var stream=bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
                bitmap.Invalidate();
                var thumb=new Image { Source=bitmap,Width=128,Height=72 };
                AutomationProperties.SetName(thumb,"Saved window preview");
                WindowStrip.Children.Add(thumb);
            }
            if(images.Length>0) WindowStrip.Visibility=Visibility.Visible;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { WindowStrip.Visibility=Visibility.Collapsed; }
    }

    private void SizeDashboard()
    {
        ScoreDial.Visibility=_section=="Dashboard" && ActualWidth>=760 ? Visibility.Visible:Visibility.Collapsed;
        Metrics.Visibility=_section=="Dashboard" && ActualWidth>=760 && ActualHeight>=620 ? Visibility.Visible:Visibility.Collapsed;
        QuickPanel.Visibility=_section=="Dashboard" && _phase==Phase.History && ActualWidth>=760
            ? Visibility.Visible : Visibility.Collapsed;
        // The search box shares that corner, so it follows the panel rather than waiting for the
        // next history refresh to notice.
        UpdateOrganizer();
    }

    private int _scoreRevision;
    private async Task RefreshScoreAsync()
    {
        int version=++_scoreRevision;
        try
        {
            var report=await Task.Run(()=>LocalCaptureStore.OpenProfile(_profile).Overview(_windowToken),_windowToken);
            if(version!=_scoreRevision || _windowToken.IsCancellationRequested) return;
            ScoreValue.Text=report.Score.ToString(_culture);
            ScoreGauge.Value=report.Score;
            LocalSize.Text=report.Bytes>=1048576?$"{report.Bytes/1048576.0:N1} MB":$"{report.Bytes/1024.0:N1} KB";
            StorageValue.Text=$"{report.Bytes/1024.0:N1} KiB local · {report.Unreadable} unreadable";
            ToolTipService.SetToolTip(ScoreValue,string.Join("\n",report.Findings));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(version==_scoreRevision && !_windowToken.IsCancellationRequested) ScoreValue.Text="—";
        }
    }

    private void UpdateClock()
    {
        if (_phase!=Phase.History || _preferences?.Protection is not { } policy) return;
        var now=DateTimeOffset.UtcNow;
        var left=_next-now;
        ProtectionClock.Text=!policy.Enabled?L("Automatic protection is off. Manual captures are available.","الحماية التلقائية متوقفة. الالتقاط اليدوي متاح."):
            policy.Paused(now)?L("Automatic protection paused","الحماية التلقائية متوقفة مؤقتًا"):
            _next==DateTimeOffset.MaxValue?L("Starting protection…","جارٍ بدء الحماية…"):
            left<=TimeSpan.Zero?L("Automatic snapshot due · waiting for available workspace","حان موعد اللقطة التلقائية · بانتظار مساحة عمل متاحة"):
            L($"Next automatic snapshot in {(int)left.TotalMinutes}:{left.Seconds:D2}","اللقطة التلقائية التالية بعد {(int)left.TotalMinutes}:{left.Seconds:D2}") + " · " +
                (policy.ProtectAfterExit?L("Protection continues after closing Studio","تستمر الحماية بعد إغلاق الاستوديو"):L("Keep Studio open or in the tray","أبقِ الاستوديو مفتوحًا أو في شريط النظام"));
    }
}
#endif
