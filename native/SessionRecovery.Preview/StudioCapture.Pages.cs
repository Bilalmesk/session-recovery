#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private TaskCompletionSource<ContentDialogResult>? _pageResult;
    private Func<bool>? _canAccept;
    private PreviewDepartureGuard? _previewDeparture;
    private CheckBox? _previewOption;
    private ContentDialog? _previewDepartureDialog;
    internal event Action<string>? SectionChanged;
    private Window? _reviewWindow;
    private StudioCaptureRestore? _review;
    private RestoreStage _reviewStage;

    private Task<ContentDialogResult> ShowPageAsync(ContentDialog model,Func<bool>? canAccept=null,
        PreviewDepartureGuard? departure=null,CheckBox? previewOption=null,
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
        _previewDeparture=departure;
        _previewOption=previewOption;
        PageHint.Text=departure!=null?PreviewDepartureCopy.ForCulture(_culture).Hint:
            L("Automatic capture waits while you edit. Save before switching pages.","ينتظر الالتقاط التلقائي انتهاء التحرير. احفظ قبل تبديل الصفحات.");
        PageAccept.Content = model.PrimaryButtonText;
        PageAccept.Visibility = string.IsNullOrEmpty(model.PrimaryButtonText) ? Visibility.Collapsed : Visibility.Visible;
        PageCancel.Content = model.CloseButtonText;
        ClearThumbnails();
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
            _=>_inlineSection
        };
        SectionChanged?.Invoke(CurrentSection);
        _pageResult = new();
        return _pageResult.Task;
    }

    private bool EndPage(ContentDialogResult result = ContentDialogResult.None,string? destination=null)
    {
        if (_pageResult is not { } pending) return false;
        // Normal Save and the prompt's Save share the same synchronous,
        // pre-close persistence/validation callback.
        if(result==ContentDialogResult.Primary &&
            (_previewDepartureDialog!=null || _canAccept?.Invoke()==false)) return false;
        var departure=_previewDeparture;
        _previewDeparture=null;
        _previewOption=null;
        DismissPreviewDepartureDialog();
        _previewDepartureDialog=null;
        _canAccept=null;
        _pageResult = null;
        bool viewClosed=false;
        try
        {
            PageBody.Content = null;
            StudioPage.Visibility = Visibility.Collapsed;
            CaptureActions.Visibility = CaptureList.Visibility = Visibility.Visible;
            UpdateDashboard();
            _inlineSection=null;
            RefreshThumbnails();
            SectionChanged?.Invoke(_section);
            viewClosed=true;
        }
        catch(Exception ex) when(departure!=null && ex is not OutOfMemoryException)
        {
            // An accepted protection save may already be durable. Retire its
            // request and finish the editor task even if UI teardown fails;
            // don't navigate to the requested destination or write again.
            _inlineSection=null;
        }
        finally
        {
            if(departure!=null)
            {
                departure.Complete(destination,viewClosed);
                pending.TrySetResult(result);
            }
        }
        if(departure==null) pending.TrySetResult(result);
        return viewClosed;
    }

    private void CancelInlinePage()
    {
        if(!GuardPreviewDeparture(null)) EndPage();
    }

    private bool DismissPreviewDepartureDialog()
    {
        if(_previewDepartureDialog is not { } dialog) return false;
        try { dialog.Hide(); }
        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        return true;
    }

    private bool GuardPreviewDeparture(string? destination)
    {
        if(_previewDeparture is not { } guard || _previewOption is not { } option) return false;
        if(guard.IsPrompting || _previewDepartureDialog!=null) return true;
        if(guard.Begin(option.IsChecked==true,destination) is not { } request) return false;
        _=ConfirmPreviewDepartureAsync(guard,request);
        return true;
    }

    private async Task ConfirmPreviewDepartureAsync(PreviewDepartureGuard guard,PreviewDepartureGuard.Request request)
    {
        if(_pageResult is not { } pending || !MayReviewDesktopReport || XamlRoot is not { } root)
        {
            guard.Resolve(request,PreviewDepartureChoice.KeepEditing,(_,_)=>false);
            return;
        }
        ContentDialog? dialog=null;
        ContentDialogResult decision=ContentDialogResult.None;
        try
        {
            var copy=PreviewDepartureCopy.ForCulture(_culture);
            dialog=new ContentDialog { XamlRoot=root,Title=copy.Title,Content=ReportText(copy.Body),
                PrimaryButtonText=copy.Save,SecondaryButtonText=copy.Discard,CloseButtonText=copy.Keep,
                DefaultButton=ContentDialogButton.Close,FlowDirection=FlowDirection };
            _previewDepartureDialog=dialog;
            decision=await dialog.ShowAsync();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(ReferenceEquals(_pageResult,pending))
                PageHint.Text=L("Could not show the save confirmation. Your edits remain.","تعذر عرض تأكيد الحفظ. لم تُفقد تعديلاتك.");
        }
        finally
        {
            if(ReferenceEquals(_previewDepartureDialog,dialog)) _previewDepartureDialog=null;
        }
        if(!ReferenceEquals(_pageResult,pending) || !ReferenceEquals(_previewDeparture,guard) || !MayReviewDesktopReport)
        {
            guard.Resolve(request,PreviewDepartureChoice.KeepEditing,(_,_)=>false);
            return;
        }
        var choice=decision switch
        {
            ContentDialogResult.Primary=>PreviewDepartureChoice.Save,
            ContentDialogResult.Secondary=>PreviewDepartureChoice.Discard,
            _=>PreviewDepartureChoice.KeepEditing
        };
        if(!guard.Resolve(request,choice,(accepted,destination)=>EndPage(
            accepted==PreviewDepartureChoice.Save?ContentDialogResult.Primary:ContentDialogResult.None,destination)) &&
            ReferenceEquals(_pageResult,pending) && ReferenceEquals(_previewDeparture,guard))
            _previewOption?.Focus(FocusState.Keyboard);
    }

    private sealed record ReviewWindowEntry(Window Window,StudioCaptureRestore View)
    {
        internal bool StartupAcknowledged {get;set;}
        internal string? StartupFailure {get;set;}
    }

    private bool OwnReviewWindow(ReviewWindowEntry entry) =>
        ReferenceEquals(_reviewWindow,entry.Window) && ReferenceEquals(_review,entry.View);

    private bool CurrentReviewWindow(ReviewWindowEntry entry,CancellationToken token) =>
        _visiblePage && _phase==Phase.Restoring && token==_windowToken && !token.IsCancellationRequested && OwnReviewWindow(entry);

    private void CloseOwnedReview(ReviewWindowEntry entry)
    {
        if(OwnReviewWindow(entry)) entry.Window.Close();
    }

    private async Task<ReviewWindowEntry?> ShowReviewWindowAsync(Guid id,string digest,CancellationToken token,
        StartupRecoveryCandidate? startup=null)
    {
        ReviewWindowEntry? created=null;
        try
        {
            var view = new StudioCaptureRestore { RequestedTheme=RequestedTheme, FlowDirection=FlowDirection };
            var window = new Window { Title=L("Restore a session · Session Recovery","استعادة جلسة") };
            var entry=new ReviewWindowEntry(window,view);
            created=entry;
            _reviewWindow=window;
            _review=view;
            window.Closed+=(_,_)=>{
                if(OwnReviewWindow(entry)) _reviewStage=view.LastRestoreStage;
                view.Leave();
                if(!OwnReviewWindow(entry)) return;
                _reviewWindow=null;
                _review=null;
                if(!_visiblePage || _windowToken.IsCancellationRequested || startup!=null && token!=_windowToken) return;
                Present(Phase.History);
                if(entry.StartupFailure is { } warning) Status.Text=warning;
                else if(_preferences?.Protection.BeforeRestore==true && (startup is null || entry.StartupAcknowledged)) _=RefreshHistoryAsync();
                _ownerWindow?.Activate();
                FocusWhenVisible(OpenRestore.IsEnabled?OpenRestore:CaptureNow,Phase.History);
            };
            view.ReturnToHistory+=(_,_)=>window.Close();
            view.KeyboardAccelerators.Add(EscapeFor(view));
            window.Content=new Border { Child=view, Padding=new Thickness(20), RequestedTheme=RequestedTheme, Background=CaptureList.Background };
            var icon=System.IO.Path.Combine(AppContext.BaseDirectory,"SessionRecovery.ico");
            if(System.IO.File.Exists(icon)) window.AppWindow.SetIcon(icon);
            window.Activate();
            bool entered=startup is null
                ? await view.EnterAsync(_culture,_profile,id,digest,token)
                : await view.EnterAsync(_culture,_profile,id,digest,token,startup);
            if(startup!=null && (!entered || !CurrentReviewWindow(entry,token) || !view.IsExactStartupEntry(startup,token)))
            {
                entry.StartupFailure=StartupReviewUnavailable();
                CloseOwnedReview(entry);
                return null;
            }
            // Manual callers retain their existing error window and behavior.
            return entry;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(startup is null)
            {
                _reviewWindow?.Close();
                if(!_visiblePage) return null;
                Present(Phase.History);
                Status.Text=L("Restore window unavailable [R06]","تعذر فتح الاستعادة [R06]");
            }
            else
            {
                if(created!=null)
                {
                    created.StartupFailure=StartupReviewUnavailable();
                    CloseOwnedReview(created);
                }
                if(_visiblePage && token==_windowToken && !token.IsCancellationRequested && _reviewWindow is null && _phase==Phase.Restoring)
                    Present(Phase.History);
            }
            return null;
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
        catch(Exception ex) when(ex is not OutOfMemoryException) {Status.Text="Could not read this browser session [B16]";}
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
