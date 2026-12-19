#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private void ConfigureDesktopNavigation()
    {
        BrandLabel.Text="Session Recovery";
        Destinations.OpenPaneLength=222;
        Destinations.PaneDisplayMode=NavigationViewPaneDisplayMode.Auto;
        CaptureDestination.Content=Local("Dashboard","لوحة التحكم");
        AutomationProperties.SetName(CaptureDestination,(string)CaptureDestination.Content);
        ToolTipService.SetToolTip(CaptureDestination,CaptureDestination.Content);
        CaptureDestination.Icon=new FontIcon {Glyph="\uE80F"};
        CaptureDestination.Tag="Dashboard";
        void Add(string key,string en,string ar,string icon)
        {
            var item=new NavigationViewItem {Content=Local(en,ar),Tag=key,Icon=new FontIcon {Glyph=icon},
                SelectsOnInvoked=key is "Snapshots" or "Workspaces"};
            AutomationProperties.SetAutomationId(item,"DesktopNav"+key);
            Destinations.MenuItems.Add(item);
        }
        Add("Snapshots","Snapshots","اللقطات","\uE81C");
        Add("Workspaces","Workspaces","مساحات العمل","\uE8F1");
        Add("Exclusions","Exclusions","الاستثناءات","\uE711");
        Add("Kit","Recovery Kit","حزمة الاستعادة","\uE7B8");
        Add("Settings","Settings","الإعدادات","\uE713");
        Add("Diagnostics","Diagnostics","التشخيص","\uE9D9");
        Add("About","About","حول","\uE946");
        Add("Protection","Automatic protection","الحماية التلقائية","\uEA18");
        Add("Restore","Restore a session","استعادة جلسة","\uE777");
        Destinations.ItemInvoked+=(_,args)=>
        {
            if(args.InvokedItemContainer is not NavigationViewItem {Tag:string key} || _capturePage==null) return;
            if(!_capturePage.OpenSection(key)) SelectDestination(CaptureDestination);
        };
    }
}

public sealed partial class StudioCapture
{
    private string _section="Dashboard";
    private LocalCaptureSummary? _latestSummary;
    private bool _boundDashboard;

    internal bool OpenSection(string key)
    {
        if (!MayReviewDesktopReport || _editing || _desktopSupportDialog!=null || _filter==null || _view==null) return false;
        switch(key)
        {
            case "Dashboard": case "Snapshots": case "Workspaces":
                _section=key;
                _filter.Text="";
                _view.SelectedIndex=key=="Workspaces"?2:0;
                ApplyHistoryFilter();
                Status.Text=key=="Workspaces" ? "Select a snapshot under Snapshots and use Edit capture to name it. Named workspaces appear here." :
                    "Select a snapshot to review or restore. Nothing opens until you confirm.";
                UpdateDashboard();
                break;
            case "Exclusions": EditPreferences("Exclusions",null!); break;
            case "Kit": TransferClicked(this,null!); break;
            case "Protection": EditProtection(this,null!); break;
            case "Settings": EditPreferences("Settings",null!); break;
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
                else Status.Text="No readable snapshot yet. Choose Capture now, select items and save.";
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
            var dialog=new ContentDialog {XamlRoot=root,Title="Session Recovery",
                Content=ReportText($"Native C# · x64 · {typeof(StudioCapture).Assembly.GetName().Version}\n\nLocal storage for this Windows account. Previous installations keep their own snapshots.\n\nUse Support report to preview diagnostic information before copying it."),
                CloseButtonText=L("Close","إغلاق")};
            await dialog.ShowAsync();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { Status.Text="About unavailable [D06]"; }
        finally { _editing=false; }
    }

    private void UpdateDashboard()
    {
        if(!DesktopTestBuild.Active || !_ready) return;
        if(!_boundDashboard)
        {
            AutoControl.Click+=EditProtection;
            SizeChanged+=(_,_)=>SizeDashboard();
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
        bool show=_phase==Phase.History;
        CaptureBanner.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        DesktopBoard.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        SizeDashboard();
        if(!show) return;
        LatestAction.IsEnabled=_latestSummary!=null;
        UndoAction.IsEnabled=_preferences?.UndoKey!=null;
        var policy=_preferences?.Protection;
        AutoControl.IsEnabled=BrowserControl.IsEnabled=policy!=null;
        AutoControl.Content=policy?.Enabled!=true?"Enable automatic protection":policy.Paused(DateTimeOffset.UtcNow)?"Protection paused":"Manage protection";
        BrowserControl.Content=policy?.Browser switch {1=>"Browser tabs · Smart",2=>"Browser tabs · Captured",3=>"Browser · Native",_=>"Enable browser tabs"};
        PageTitle.Text=_section switch {"Snapshots"=>L("Snapshots","اللقطات"),"Workspaces"=>L("Workspaces","مساحات العمل"),_=>L("Dashboard","لوحة التحكم")};
        var latest=_latestSummary;
        PageStats.Text=latest==null?"No snapshots yet · Capture now to get started":
            $"{_allRows.Count(r=>r.CanRestore)} snapshots     ·     {latest.Apps} apps     ·     {latest.Folders} folders     ·     {latest.Tabs} browser tabs" + (latest.Browsers>0 && latest.Tabs==0?" · Browser session only":"");
        Section.Text=_section=="Workspaces"?"Named workspaces":_section=="Dashboard"?"Recent snapshots":"Snapshot history";
        UpdateClock();
    }

    private void SizeDashboard()
    {
        QuickPanel.Visibility=_section=="Dashboard" && _phase==Phase.History && ActualWidth>=760
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private int _scoreRevision;
    private async Task RefreshScoreAsync()
    {
        int version=++_scoreRevision;
        try
        {
            var report=await Task.Run(()=>LocalCaptureStore.OpenProfile(_profile).Overview(_windowToken),_windowToken);
            if(version!=_scoreRevision || _windowToken.IsCancellationRequested) return;
            ScoreValue.Text=$"{report.Score} / 100";
            ScoreGauge.Value=report.Score;
            StorageValue.Text=$"{report.Bytes/1024.0:N1} KiB local · {report.Unreadable} unreadable";
            ToolTipService.SetToolTip(ScoreValue,string.Join("\n",report.Findings));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(version==_scoreRevision && !_windowToken.IsCancellationRequested) ScoreValue.Text="Unavailable [D03]";
        }
    }

    private void UpdateClock()
    {
        if (_phase!=Phase.History || _preferences?.Protection is not { } policy) return;
        var now=DateTimeOffset.UtcNow;
        var left=_next-now;
        ProtectionClock.Text=!policy.Enabled?"Automatic protection is off. Manual captures are available.":
            policy.Paused(now)?"Automatic protection paused":
            _next==DateTimeOffset.MaxValue?"Starting protection…":
            left<=TimeSpan.Zero?"Automatic snapshot due · waiting for available workspace":
            $"Next automatic snapshot in {(int)left.TotalMinutes}:{left.Seconds:D2} · Keep Studio open or in the tray";
    }
}
#endif
