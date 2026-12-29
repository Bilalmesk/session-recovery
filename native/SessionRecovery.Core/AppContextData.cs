using System.Globalization;
using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

public sealed record AppContextData(WindowBox? Position,bool Unsaved,int Browser,string Resources,int Seconds)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepDuplicates { get; init; }
    // What the window itself said about its identity and unsaved work, so a guess can be
    // told from a fact. Absent on captures written before this was recorded.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public WindowEvidence? Window { get; init; }
    public override string ToString() => Summary;
    internal string[] Lines => Resources.Split('\n',StringSplitOptions.RemoveEmptyEntries);
    [JsonIgnore] public string Summary => string.Join(" · ",new[] {
        Unsaved ? "Possible unsaved work" : null,
        Window is { } evidence && evidence.Tag.Length != 0 ? evidence.Tag : null,
        Position?.Desktop!=null ? "Original virtual desktop when available" : null,
        Position == null ? null : Position.Maximized ? "Maximized" : FormattableString.Invariant($"Window position ({Position.X},{Position.Y}) {Position.Width}×{Position.Height}"),
        Browser switch { 1 when Resources.Length==0 => "Select this browser and use Read open tabs · browser-managed recovery available", 2 when Resources.Length==0 => "No saved tabs · retry before saving", 1 => "Smart browser restore", 2 => "Captured tabs", 3 => "Browser session", _ => null },
        Resources.Length == 0 ? null : $"{Lines.Length} {(Browser == 0 ? "local items" : "browser tabs")}",
        Seconds > 0 ? $"Estimated resume at {Seconds}s" : null }.OfType<string>());
    [JsonIgnore] public string Review => Summary + (Browser == 3 || Browser == 1 && Resources.Length == 0 ?
        "\nThe browser controls which pages reopen." : "") +
        (Resources.Length == 0 ? "" : "\n"+string.Join("\n",Lines.Select(line=>Browser == 0 ? line :
            $"Window {1+int.Parse(line.Split('\t')[0],CultureInfo.InvariantCulture)} · {line.Split('\t')[1]}"))) +
        (Window is { Detail.Length: >0 } evidence ? "\n" + evidence.Detail : "");

    internal bool Valid(string image)
    {
        if (Window is { } evidence && !evidence.Valid()) return false;
        if (Position?.Valid == false || Resources is null || Resources.Length > 21000 || Browser is < 0 or > 3 ||
            Seconds is < 0 or > 2147484) return false;
        string name = BrowserProfiles.Leaf(image);
        if (Browser != 0)
        {
            if (!BrowserProfiles.Supported(image) || Seconds != 0 || Browser == 2 && Resources.Length == 0 ||
                Browser == 3 && Resources.Length != 0 || Lines.Length > 150) return false;
            return Lines.All(line => line.Split('\t') is [var group,var url] &&
                int.TryParse(group,NumberStyles.None,CultureInfo.InvariantCulture,out int g) && g is >=0 and <20 &&
                !BrowserProfiles.Excluded(url,[]));
        }
        if (Seconds > 0 && (name != "vlc.exe" || Lines.Length != 1)) return false;
        return Resources.Length <= 7000 && Lines.Length <= (name == "vlc.exe" ? 1 : name == "windowsterminal.exe" ? 20 : 50) &&
            Lines.All(path => WorkspaceFiles.Format(name,path));
    }

    internal bool Allowed(DesktopPreferences prefs,string image)
    {
        if (Position != null && !prefs.Protection.Layout || Unsaved && !prefs.Protection.Unsaved) return false;
        if (Browser > 0) return Browser == prefs.Protection.Browser &&
            (Resources.Length != 0 || prefs.Protection.BlockedSites.Length == 0) &&
            (!prefs.Protection.SiteOnly || BrowserProfiles.ApplyPrivacy(Resources,prefs.Protection)==Resources) &&
            Lines.All(line => !BrowserProfiles.Excluded(line.Split('\t')[1],prefs.Protection.BlockedSites));
        return Resources.Length == 0 || (BrowserProfiles.Leaf(image)=="vlc.exe" ? prefs.Protection.Media : prefs.Protection.Documents) &&
            Lines.All(path => !prefs.Excludes(new(LocalCaptureTargetKind.Folder,path)));
    }

    internal static AppContextData Inspect(string image,nint window,DesktopPreferences prefs,uint processId,CancellationToken? automatic=null)
    {
        var policy = prefs.Protection;
        bool browser = BrowserProfiles.Supported(image);
        var box = policy.Layout ? WindowRecovery.Capture(window) : null;
        if(box!=null && policy.VirtualDesktops && OperatingSystem.IsWindows())
            box=box with {Desktop=VirtualDesktop.Read(window)};
        bool marked = WindowRecovery.HasMarker(WindowRecovery.Caption(window));
        bool dirty = !browser && policy.Unsaved && marked;
        var value = new AppContextData(box,dirty,0,"",0);
        // Bounded per window: a wedged app costs this capture a fixed wait, and says so,
        // rather than holding the scan or quietly vanishing from it.
        if (!browser && OperatingSystem.IsWindows())
            value = value with { Window = WindowProbe.Read(window,image,marked) };
        if (browser)
        {
            if (policy.Browser == 0 || policy.Browser == 3 && policy.BlockedSites.Length > 0) return value;
            var tabs = policy.Browser == 3 ? "" :
                automatic is { } token && policy.Enabled && !policy.Paused(DateTimeOffset.UtcNow) && OperatingSystem.IsWindows()
                    ? BrowserProfiles.Automatic(image,policy.BlockedSites,policy.DeduplicateTabs,token)
                    : BrowserProfiles.Capture(image,policy.BlockedSites,policy.DeduplicateTabs);
            tabs=BrowserProfiles.ApplyPrivacy(tabs,policy);
            if (tabs.Length == 0 && (policy.Browser == 2 || policy.BlockedSites.Length > 0)) return value;
            return value with {Browser=policy.Browser,Resources=tabs,KeepDuplicates=!policy.DeduplicateTabs};
        }
        if (!(BrowserProfiles.Leaf(image)=="vlc.exe" ? policy.Media : policy.Documents)) return value;
        var files = WorkspaceFiles.Discover(BrowserProfiles.Leaf(image),window,prefs,processId);
        return value with {Resources=files.Resources,Seconds=files.Seconds};
    }

    internal string[][] Arguments(string image)
    {
        if (!Valid(image)) throw new IOException("Invalid application context.");
        string app = BrowserProfiles.Leaf(image);
        if (Browser > 0) return BrowserProfiles.Requests(image,this).ToArray();
        var args = new List<string>();
        foreach (string file in Lines)
        {
            if (!WorkspaceFiles.Accessible(app,file)) throw new IOException("Reviewed file unavailable.");
            if (app == "vlc.exe" && Seconds > 0) args.Add(FormattableString.Invariant($"--start-time={Seconds}"));
            if (app == "windowsterminal.exe")
            {
                if (args.Count > 0) args.Add(";");
                args.Add("new-tab"); args.Add("-d");
            }
            args.Add(file);
        }
        return [args.ToArray()];
    }
}
