#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Net.Http;
using System.Text.Json;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private void AddUpdateControls(StackPanel panel)
    {
        var check=new Button {Content="Check for updates"};
        var download=new HyperlinkButton {Content="Download Setup.exe on GitHub",Visibility=Visibility.Collapsed};
        var state=ReportText("Updates are optional. Studio will never open an installer automatically.");
        panel.Children.Add(check);
        panel.Children.Add(state);
        panel.Children.Add(download);
        const string repository="Bilalmesk/session-recovery";
        string? url=null,digest=null;
        Version? version=null;
        static HttpClient Client()
        {
            var client=new HttpClient(new HttpClientHandler {UseCookies=false}) {
                Timeout=TimeSpan.FromMinutes(2),MaxResponseContentBufferSize=1024*1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SessionRecoveryStudio/5");
            return client;
        }
        check.Click+=async (_,_)=>{
            check.IsEnabled=false;
            download.Visibility=Visibility.Collapsed;
            state.Text="Checking GitHub…";
            try
            {
                using var client=Client();
                client.MaxResponseContentBufferSize=1024*1024;
                using var response=JsonDocument.Parse(await client.GetByteArrayAsync(
                    "https://api.github.com/repos/"+repository+"/releases/latest",_windowToken));
                var release=response.RootElement;
                var tag=release.GetProperty("tag_name").GetString();
                if(tag==null || !tag.StartsWith('v') || !Version.TryParse(tag[1..],out version) ||
                    version.ToString()!=tag[1..] || version.Build<0 || release.GetProperty("prerelease").GetBoolean() ||
                    release.GetProperty("draft").GetBoolean()) throw new InvalidDataException();
                if(version<=typeof(StudioCapture).Assembly.GetName().Version)
                {
                    state.Text="No newer stable Studio release found.";
                    return;
                }
                var asset=release.GetProperty("assets").EnumerateArray().Single(a=>a.GetProperty("name").GetString()=="Setup.exe");
                url="https://github.com/"+repository+"/releases/download/"+tag+"/Setup.exe";
                var hash=asset.GetProperty("digest").GetString();
                if(asset.GetProperty("browser_download_url").GetString()!=url || hash is not {Length:71} ||
                    !hash.StartsWith("sha256:",StringComparison.Ordinal) || !hash[7..].All(char.IsAsciiHexDigit))
                    throw new InvalidDataException();
                digest=hash[7..];
                download.NavigateUri=new Uri(url);
                state.Text=$"Studio {version} is available. Read the release notes before installing.\nExpected SHA-256\n{digest}";
                download.Visibility=Visibility.Visible;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException) { state.Text="Release information unavailable [U01]. Check the release page."; }
            finally { check.IsEnabled=true; }
        };
    }
}
#endif
