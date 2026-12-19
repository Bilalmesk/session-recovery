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

    private Task<ContentDialogResult> ShowPageAsync(ContentDialog model,Func<bool>? canAccept=null)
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
        StudioPage.Visibility = Visibility.Collapsed;
        CaptureActions.Visibility = CaptureList.Visibility = Visibility.Visible;
        UpdateDashboard();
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

    private static KeyboardAccelerator EscapeFor(StudioCaptureRestore view)
    {
        var escape=new KeyboardAccelerator {Key=Windows.System.VirtualKey.Escape};
        escape.Invoked+=(_,e)=>e.Handled=view.HandleEscape();
        return escape;
    }
}
#endif
