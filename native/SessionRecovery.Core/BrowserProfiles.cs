using System.Diagnostics;
using System.Text;

namespace SessionRecovery.Core;

internal static class BrowserProfiles
{
    private static readonly Dictionary<string,string> Roots = new()
    {
        ["chrome.exe"]=@"Google\Chrome\User Data", ["msedge.exe"]=@"Microsoft\Edge\User Data",
        ["brave.exe"]=@"BraveSoftware\Brave-Browser\User Data", ["vivaldi.exe"]=@"Vivaldi\User Data",
        ["chromium.exe"]=@"Chromium\User Data", ["opera.exe"]=@"Opera Software\Opera Stable",
        ["opera_gx.exe"]=@"Opera Software\Opera GX Stable", ["firefox.exe"]=@"Mozilla\Firefox\Profiles",
        ["waterfox.exe"]=@"Waterfox\Profiles", ["librewolf.exe"]=@"LibreWolf\Profiles"
    };
    internal static string Leaf(string path) => path[(path.LastIndexOf('\\')+1)..].ToLowerInvariant();
    internal static bool Gecko(string image) => Leaf(image) is "firefox.exe" or "waterfox.exe" or "librewolf.exe";
    internal static bool Supported(string path) => Roots.ContainsKey(Leaf(path));
    internal static bool ValidRule(string rule)
    {
        if(rule.StartsWith("https://",StringComparison.OrdinalIgnoreCase) || rule.StartsWith("http://",StringComparison.OrdinalIgnoreCase))
            return BrowserSessionUrl.TryProject(rule,out var clean) && clean==rule;
        return rule.All(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && Uri.CheckHostName(rule)==UriHostNameType.Dns;
    }

    internal static bool Excluded(string url, string[] rules)
    {
        if (!BrowserSessionUrl.TryProject(url,out var clean) || clean != url) return true;
        string host = new Uri(url).IdnHost;
        return rules.Any(site => site.Contains('/') ? url.Equals(site,StringComparison.Ordinal) :
            host.Equals(site,StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith("."+site,StringComparison.OrdinalIgnoreCase));
    }

    internal static string ApplyPrivacy(string tabs,DesktopProtection policy)
    {
        if(!policy.SiteOnly || tabs.Length==0) return tabs;
        var output=new System.Text.StringBuilder();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var line in tabs.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            if(line.Split('\t') is not [var group,var url] || Excluded(url,policy.BlockedSites)) continue;
            var origin=new Uri(url).GetLeftPart(UriPartial.Authority)+"/";
            if(Excluded(origin,policy.BlockedSites) || policy.DeduplicateTabs && !seen.Add(origin)) continue;
            output.Append(group).Append('\t').Append(origin).Append('\n');
        }
        return output.ToString();
    }

    internal static bool Running(string image)
    {
        using var me = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(image));
        try
        {
            foreach (var process in processes)
                try
                {
                    if (!process.HasExited && process.SessionId == me.SessionId && process.MainWindowHandle != 0 &&
                        string.Equals(process.MainModule?.FileName,image,StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static byte[] ReadBounded(string file, int limit = 4194304)
    {
        LocalCapturePath.CheckOrdinaryPath(file,false);
        using var input = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
        if (input.Length <= 0 || input.Length > limit) throw new InvalidDataException();
        byte[] data = new byte[(int)input.Length];
        input.ReadExactly(data);
        if (input.Length != data.Length) throw new InvalidDataException();
        return data;
    }

    internal static IEnumerable<string> Sessions(string image,string? profileBase=null,DateTime? retrySince=null)
    {
        string leaf = Leaf(image);
        bool firefox = Gecko(image), opera = leaf.StartsWith("opera",StringComparison.Ordinal);
        string relative = Roots[leaf];
        if (leaf == "chrome.exe" && image.Contains(@"\Chromium\",StringComparison.OrdinalIgnoreCase)) relative = Roots["chromium.exe"];
        if (opera && image.Contains("Opera GX",StringComparison.OrdinalIgnoreCase)) relative = Roots["opera_gx.exe"];
        var root = Path.Combine(profileBase ?? Environment.GetFolderPath(firefox || opera ? Environment.SpecialFolder.ApplicationData :
            Environment.SpecialFolder.LocalApplicationData),relative);
        LocalCapturePath.CheckOrdinaryPath(root,false);
        var profiles = opera ? new[]{root,Path.Combine(root,"Default")} : Directory.EnumerateDirectories(root).Take(256)
            .Where(path => firefox || Path.GetFileName(path) == "Default" ||
                Path.GetFileName(path).StartsWith("Profile ",StringComparison.Ordinal)).Take(12).ToArray();
        foreach (var profile in profiles)
        {
            if(!Directory.Exists(profile)) continue;
            LocalCapturePath.CheckOrdinaryPath(profile,false);
            if (firefox)
            {
                var recovery=Path.Combine(profile,"sessionstore-backups","recovery.jsonlz4");
                var closed=Path.Combine(profile,"sessionstore.jsonlz4");
                if(retrySince is { } since && !File.Exists(recovery) && File.Exists(closed) && File.GetLastWriteTimeUtc(closed)>=since)
                    yield return closed;
                else yield return recovery;
                continue;
            }
            var folder = Path.Combine(profile,"Sessions");
            if (!Directory.Exists(folder)) continue;
            LocalCapturePath.CheckOrdinaryPath(folder,false);
            var file = Directory.EnumerateFiles(folder,"Session_*").Take(32)
                .Where(path => long.TryParse(Path.GetFileName(path)[8..],out _))
                .OrderByDescending(path => Path.GetFileName(path),StringComparer.Ordinal).FirstOrDefault();
            if (file != null) yield return file;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static string Automatic(string image,string[] blocked,bool deduplicate,CancellationToken token,Action<string>? trace=null)
    {
        token.ThrowIfCancellationRequested();
        if (LiveTabs.TryRead(image,blocked,deduplicate) is { } connected) return connected;
        if (!Gecko(image))
        {
            // A locked file or an older profile must not take priority over an open frame.
            var current = Task.Run(() => NativeBrowserTabs.Read(image,blocked,deduplicate,token,trace),token)
                .GetAwaiter().GetResult();
            if (current.Length != 0) return current;
        }
        return Collect(image,blocked,deduplicate,Sessions(image),ReadBounded);
    }

    internal static string Capture(string image, string[] blocked,bool deduplicate=true)
        => (OperatingSystem.IsWindows() ? LiveTabs.TryRead(image,blocked,deduplicate) : null)
            ?? Collect(image,blocked,deduplicate,Sessions(image),ReadBounded);

    internal static string Collect(string image,string[] blocked,bool deduplicate,IEnumerable<string> files,Func<string,int,byte[]> read)
    {
        var groups = new Dictionary<(int,int),int>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new StringBuilder();
        int count=0;
        int index = 0;
        try
        {
            foreach (var file in files)
            {
                index++;
                try
                {
                    bool firefox = Gecko(image);
                    var bytes = read(file,firefox ? FirefoxSessionReader.MaxFileBytes : ChromiumSessionReader.MaxFileBytes);
                    var result = firefox ? FirefoxSessionReader.Read(bytes) :
                        ChromiumSessionReader.Read(bytes,Leaf(image)=="msedge.exe" ? ChromiumSessionScope.EdgeRegularSessionService : ChromiumSessionScope.RegularSessionService);
                    if (result.Status != BrowserSessionReadStatus.Parsed) continue;
                    foreach (var tab in result.Tabs)
                    {
                        if (Excluded(tab.Url,blocked) || deduplicate && !seen.Add(tab.Url)) continue;
                        var key = (index,tab.WindowOrdinal);
                        if (!groups.ContainsKey(key)) groups[key] = groups.Count;
                        if (groups[key] >= 20 || ++count > 150 || output.Length + tab.Url.Length > 20000)
                            return output.ToString().TrimEnd('\n');
                        output.Append(FormattableString.Invariant($"{groups[key]}\t{tab.Url}\n"));
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException) { }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return output.ToString().TrimEnd('\n');
    }

    internal static IEnumerable<string[]> Requests(string image, AppContextData details)
    {
        bool running = Running(image), firefox = Gecko(image);
        if (details.Browser == 3 || details.Browser == 1 && details.Resources.Length == 0)
        {
            if (!running) yield return new[]{firefox ? "-restore" : "--restore-last-session"};
            yield break;
        }
        var existing = running ? Capture(image,[]).Split('\n',StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t')[1]).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
        foreach (var group in details.Lines.Select(line => line.Split('\t')).GroupBy(parts => parts[0]))
        {
            var urls = group.Select(item => item[1]).Where(url=>details.KeepDuplicates ? !existing.Contains(url) : existing.Add(url)).ToArray();
            if (urls.Length == 0) continue;
            var args = new List<string> { firefox ? "-new-window" : "--new-window" };
            // A fresh installation can route startup to onboarding instead of the approved URLs.
            // Limit this to explicit Chrome / Brave web restores. Do not change session-only mode.
            if(!running && Leaf(image) is ("chrome.exe" or "brave.exe")) args.Add("--no-first-run");
            foreach (var url in urls)
            {
                if (firefox && args.Count > 1) args.Add("-new-tab");
                args.Add(url);
            }
            yield return args.ToArray();
        }
    }
}
