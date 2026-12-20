#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private void VersionCopy(StackPanel panel)
    {
        var copy=new Button {Content="Copy version"};
        copy.Click+=(_,_)=>{
            try
            {
                var package=new DataPackage();
                package.SetText($"Session Recovery Studio {typeof(StudioCapture).Assembly.GetName().Version} · Windows x64 build {Environment.OSVersion.Version.Build}");
                PageHint.Text=Clipboard.SetContentWithOptions(package,new ClipboardContentOptions {IsAllowedInHistory=false,IsRoamable=false})
                    ?"Version copied.":"Clipboard unavailable [D08]";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){PageHint.Text="Clipboard unavailable [D08]";}
        };
        panel.Children.Add(copy);
    }

    private void LocalFiles(StackPanel panel)
    {
        var tools=new StackPanel {Spacing=8};
        var box=new Expander {Header="Local files and archived snapshots",Content=tools,HorizontalAlignment=HorizontalAlignment.Stretch};
        var store=LocalCaptureStore.OpenProfile(_profile);
        void Folder(StudioFolder item,string title)
        {
            var button=new Button {Content=title};
            button.Click+=async (_,_)=>{
                try
                {
                    if(!await Windows.System.Launcher.LaunchFolderPathAsync(store.StudioDirectory(item))) throw new IOException();
                }
                catch(Exception ex) when(ex is not OutOfMemoryException){PageHint.Text="This folder is unavailable or has no records yet [D09].";}
            };
            tools.Children.Add(button);
        }
        Folder(StudioFolder.Data,"Open Studio data");
        Folder(StudioFolder.Captures,"Open snapshots");
        Folder(StudioFolder.Preferences,"Open settings folder");
        Folder(StudioFolder.Receipts,"Open restore receipts");
        Folder(StudioFolder.Archive,"Open archive");
        var list=new Button {Content="Show up to 100 recent archived snapshots"};
        var rows=new StackPanel {Spacing=6};
        tools.Children.Add(list);
        tools.Children.Add(rows);
        list.Click+=async (_,_)=>{
            list.IsEnabled=false;
            rows.Children.Clear();
            try
            {
                var items=await Task.Run(()=>store.RecentArchived(_windowToken),_windowToken);
                if(items.Length==0) rows.Children.Add(ReportText("No readable archived snapshots."));
                foreach(var row in items)
                {
                    var bring=new Button {Content=$"Return to history · {row.CapturedAt?.ToLocalTime():g} · {row.Apps} apps · {row.Folders} folders"};
                    bring.Click+=async (_,_)=>await MoveHistoryAsync(bring,store,row.Id,row.SourceSha256!,true);
                    rows.Children.Add(bring);
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){PageHint.Text="Archive unavailable [D10].";}
            finally {list.IsEnabled=true;}
        };
        panel.Children.Add(box);
    }

    private async Task MoveHistoryAsync(Button button,LocalCaptureStore store,Guid id,string digest,bool restore)
    {
        if(XamlRoot is not { } root) return;
        var confirm=new ContentDialog {XamlRoot=root,Title=restore?"Return to snapshot history?":"Archive this snapshot?",
            Content=restore?"Return the protected file to history. Automatic retention still applies. No applications will open.":
                "Move the protected file out of active history. Return it later in Settings under Local files. Unsaved edits will be discarded.",
            PrimaryButtonText=restore?"Return to history":"Archive", CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close};
        try
        {
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary || _windowToken.IsCancellationRequested || !button.IsLoaded) return;
            store.MoveHistoryItem(id,digest,restore);
            EndPage();
            await RefreshHistoryAsync(restore?"Returned to history.":"Snapshot moved to archive.");
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {PageHint.Text="Check capacity, pins and undo protection. No files were overwritten [D11].";}
    }
}
#endif