#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private TaskCompletionSource<ContentDialogResult>? _pageResult;
    private Func<bool>? _canAccept;
    internal event Action<string>? SectionChanged;
    private Window? _reviewWindow;
    private StudioCaptureRestore? _review;
    private RestoreStage _reviewStage;

    private Task<ContentDialogResult> ShowPageAsync(ContentDialog model,Func<bool>? canAccept=null,
        [System.Runtime.CompilerServices.CallerMemberName] string source="")
    {
        var body = model.Content as UIElement ?? throw new InvalidOperationException();
        model.Content = null;
        if (body is ScrollViewer scroll)
        {
            body = (UIElement)scroll.Content;
            scroll.Content = null;
        }
        PageCaption.Text = model.Title?.ToString() ?? "";
        PageBody.Content = body;
        PageHint.Text= L("Automatic capture waits while you edit. Save before switching pages.","الحفظ التلقائي ينتظر انتهاء التحرير.");
        PageAccept.Content = model.PrimaryButtonText;
        PageAccept.Visibility = string.IsNullOrEmpty(model.PrimaryButtonText) ? Visibility.Collapsed : Visibility.Visible;
        PageCancel.Content = model.CloseButtonText;
        DesktopBoard.Visibility = CaptureActions.Visibility = CaptureList.Visibility = Visibility.Collapsed;
        StudioPage.Visibility = Visibility.Visible;
        PageBody.ChangeView(null,0,null,true);
        PageCancel.Focus(FocusState.Programmatic);
        _canAccept=canAccept;
        _inlineSection=source switch
        {
            nameof(InsightsClicked)=>"Diagnostics",
            nameof(EditProtection)=>"Protection",
            nameof(TransferClicked)=>"Kit",
            nameof(ShowAbout)=>"About",
            nameof(EditPreferences) when _inlineSection==null && PageCaption.Text==L("Settings","الإعدادات")=>"Settings",
            nameof(OpenSettingsPage)=>"Settings",
            _=>_inlineSection
        };
        SectionChanged?.Invoke(CurrentSection);
        _pageResult = new();
        return _pageResult.Task;
    }

    private void EndPage(ContentDialogResult result = ContentDialogResult.None)
    {
        if (_pageResult is not { } pending) return;
        if(result==ContentDialogResult.Primary && _canAccept?.Invoke()==false) return;
        _canAccept=null;
        _pageResult = null;
        PageBody.Content = null;
        // The settings page hides the hint on read-only tabs; the next page gets it back.
        PageHint.Visibility = Visibility.Visible;
        StudioPage.Visibility = Visibility.Collapsed;
        CaptureActions.Visibility = CaptureList.Visibility = Visibility.Visible;
        UpdateDashboard();
        _inlineSection=null;
        SectionChanged?.Invoke(_section);
        pending.TrySetResult(result);
    }

    private async Task ShowReviewWindowAsync(Guid id,string digest,CancellationToken token)
    {
        try
        {
            var view = new StudioCaptureRestore { RequestedTheme=RequestedTheme, FlowDirection=FlowDirection };
            var window = new Window { Title=L("Restore a session · Session Recovery","استعادة جلسة") };
            _reviewWindow=window;
            _review=view;
            window.Closed+=(_,_)=>{
                _reviewStage=view.LastRestoreStage;
                view.Leave();
                _reviewWindow=null;
                _review=null;
                if(!_visiblePage || _windowToken.IsCancellationRequested) return;
                Present(Phase.History);
                if(_preferences?.Protection.BeforeRestore==true) _=RefreshHistoryAsync();
                _ownerWindow?.Activate();
                FocusWhenVisible(OpenRestore.IsEnabled?OpenRestore:CaptureNow,Phase.History);
            };
            view.ReturnToHistory+=(_,_)=>window.Close();
            view.KeyboardAccelerators.Add(EscapeFor(view));
            window.Content=new Border { Child=view, Padding=new Thickness(20), RequestedTheme=RequestedTheme, Background=CaptureList.Background };
            var icon=System.IO.Path.Combine(AppContext.BaseDirectory,"SessionRecovery.ico");
            if(System.IO.File.Exists(icon)) window.AppWindow.SetIcon(icon);
            window.Activate();
            await view.EnterAsync(_culture,_profile,id,digest,token);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            _reviewWindow?.Close();
            if(!_visiblePage) return;
            Present(Phase.History);
            Status.Text=L("Restore window unavailable [R06]","تعذر فتح الاستعادة [R06]");
        }
    }

    private async void ShowSavedTabs(object sender,RoutedEventArgs args)
    {
        if(_editing || !MayReviewDesktopReport || XamlRoot is not { } root) return;
        if(History.SelectedItem is not CaptureHistoryRow {CanRestore:true,Digest:{ } digest} row)
        {
            Status.Text=L("Select a readable snapshot first.","اختر لقطة أولاً");
            return;
        }
        _editing=true;
        try
        {
            var snapshot=await Task.Run(()=>SessionRecovery.Core.LocalCaptureStore.OpenProfile(_profile).Read(row.Id,digest),_windowToken);
            if(snapshot==null || !MayReviewDesktopReport || !ReferenceEquals(row,History.SelectedItem)) return;
            var panel=new StackPanel {Spacing=12};
            panel.Children.Add(ReportText(row.Title));
            int count=0;
            foreach(var app in snapshot.Targets)
            {
                if(app.Context is not { Browser:>0 } info) continue;
                count++;
                panel.Children.Add(new TextBlock {Text=System.IO.Path.GetFileNameWithoutExtension(app.Path),
                    FontSize=20,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
                if(info.Resources.Length==0)
                {
                    panel.Children.Add(ReportText("The browser manages this session. No individual addresses were saved."));
                    continue;
                }
                foreach(var group in info.Resources.Split('\n',StringSplitOptions.RemoveEmptyEntries)
                    .Select(s=>s.Split('\t')).GroupBy(parts=>parts[0]))
                {
                    panel.Children.Add(new TextBlock {Text=$"Window {1+int.Parse(group.Key,System.Globalization.CultureInfo.InvariantCulture)} · {group.Count()} tabs",FontSize=16});
                    int index=0;
                    foreach(var tab in group)
                        panel.Children.Add(new TextBlock {Text=$"{++index}.  {tab[1]}",TextWrapping=TextWrapping.Wrap,
                            FlowDirection=FlowDirection.LeftToRight});
                }
            }
            if(count==0) panel.Children.Add(ReportText("No browser was included in this snapshot."));
            var page=new ContentDialog {XamlRoot=root,Title=L("Saved browser windows","نوافذ المتصفح"),Content=panel,
                CloseButtonText=L("Close","إغلاق"),PrimaryButtonText=count==0?"":L("Review restore","مراجعة الاستعادة")};
            if(await ShowPageAsync(page)==ContentDialogResult.Primary && ReferenceEquals(row,History.SelectedItem) && MayReviewDesktopReport)
                OpenRestoreClicked(sender,args);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) {Status.Text=L("Could not read this browser session [B16]","تعذّرت قراءة جلسة المتصفح هذه [B16]");}
        finally { _editing=false; }
    }

    private static KeyboardAccelerator EscapeFor(StudioCaptureRestore view)
    {
        var escape=new KeyboardAccelerator {Key=Windows.System.VirtualKey.Escape};
        escape.Invoked+=(_,e)=>e.Handled=view.HandleEscape();
        return escape;
    }
}
#endif
