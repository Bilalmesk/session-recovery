#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

internal static class StudioUpdates
{
    internal static Version Installed=>typeof(StudioCapture).Assembly.GetName().Version!;
    internal static async Task WatchAsync(Action<string> notice,CancellationToken token)
    {
        var next=DateTimeOffset.MinValue;
        try
        {
            while(!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(20),token);
                if(DateTimeOffset.UtcNow<next) continue;
                try
                {
                    var settings=DesktopPreferenceStore.ForCurrentUser();
                    if(!settings.Read().Protection.AutomaticUpdates) continue;
                    next=DateTimeOffset.UtcNow.AddDays(1);
                    var release=await StudioRelease.CheckAsync(Installed,token);
                    if(release==null || !settings.Read().Protection.AutomaticUpdates) continue;
                    await release.PrepareAsync(token);
                    if(!token.IsCancellationRequested)
                        notice($"Studio {release.Version} is ready. Review it in About before installing.");
                }
                catch(Exception e) when(e is not OutOfMemoryException && !token.IsCancellationRequested)
                {
                    next=DateTimeOffset.UtcNow.AddHours(2);
                    if(!token.IsCancellationRequested) notice("Update unavailable [U02]. Studio will retry later.");
                }
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
    }
}

public sealed partial class StudioCapture
{
    private void AddUpdateControls(StackPanel panel)
    {
        var check=new Button {Content="Check for updates"};
        var download=new Button {Content="Download and verify",Visibility=Visibility.Collapsed};
        var state=ReportText(_preferences?.Protection.AutomaticUpdates==true?
            "Automatic downloads are on. Change this in Automatic protection.":
            "Automatic downloads are off. Enable them in Automatic protection.");
        var info=ReportText("Studio checks the official GitHub release and verifies the downloaded file against its SHA-256. Installation requires your confirmation. Never run an unsigned installer from an unknown source.");
        panel.Children.Add(check);
        panel.Children.Add(state);
        panel.Children.Add(download);
        panel.Children.Add(info);
        StudioRelease? release=null;
        check.Click+=async (_,_)=>{
            check.IsEnabled=false;
            download.Visibility=Visibility.Collapsed;
            state.Text="Checking GitHub…";
            try
            {
                release=await StudioRelease.CheckAsync(StudioUpdates.Installed,_windowToken);
                if(release==null) {state.Text="No newer stable Studio release found.";return;}
                state.Text=$"Studio {release.Version} is available.\nExpected SHA-256\n{release.Digest}";
                download.Content=File.Exists(Path.Combine(StudioRelease.Folder,release.FileName))?"Verify and show installer":"Download and verify";
                download.Visibility=Visibility.Visible;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException) { state.Text="Release information unavailable [U01]. Check the release page."; }
            finally { check.IsEnabled=true; }
        };
        download.Click+=async (_,_)=>{
            if(release==null) return;
            check.IsEnabled=download.IsEnabled=false;
            try
            {
                state.Text="Preparing the verified update…";
                await release.PrepareAsync(_windowToken);
                state.Text=$"SHA-256 matched. Save your work and quit Studio and background protection before opening {release.FileName}.";
                await Windows.System.Launcher.LaunchFolderPathAsync(StudioRelease.Folder);
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {state.Text="Update could not be prepared [U02]. Check storage and the release page.";}
            finally { check.IsEnabled=download.IsEnabled=true; }
        };
    }
}
#endif
