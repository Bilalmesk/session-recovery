using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace SessionRecovery.Core;

internal static class WorkspaceFiles
{
    private static readonly Dictionary<string,string> Products = new()
    {
        ["idea64.exe"]="IntelliJIdea", ["pycharm64.exe"]="PyCharm", ["webstorm64.exe"]="WebStorm",
        ["rider64.exe"]="Rider", ["clion64.exe"]="CLion", ["phpstorm64.exe"]="PhpStorm",
        ["goland64.exe"]="GoLand", ["datagrip64.exe"]="DataGrip", ["studio64.exe"]="AndroidStudio"
    };

    internal static bool Recognized(string app) => app is "vlc.exe" or "notepad++.exe" or "sublime_text.exe"
        or "code.exe" or "cursor.exe" or "windowsterminal.exe" || Products.ContainsKey(app);

    internal static bool Format(string app,string? file)
    {
        if (file == null || !LocalCapturePath.IsLocalSyntax(file, LocalCaptureTargetKind.Folder) ||
            file.Length <= 3 || file.Any(c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)) return false;
        if (app == "windowsterminal.exe" && file.Contains(';')) return false;
        if (app == "vlc.exe" && Path.GetExtension(file).ToLowerInvariant() is not
            (".mp4" or ".avi" or ".mkv" or ".mp3" or ".wmv" or ".webm" or ".flac" or ".wav" or ".ogg" or ".mov" or ".m4v" or ".m4a")) return false;
        return Recognized(app);
    }

    internal static bool Accessible(string app,string file)
    {
        if (!Format(app,file) || !OperatingSystem.IsWindows()) return false;
        try
        {
            if (new DriveInfo(file[..3]).DriveType != DriveType.Fixed) return false;
            LocalCapturePath.CheckOrdinaryPath(file,false);
            if (app is "code.exe" or "cursor.exe" && file.EndsWith(".code-workspace",StringComparison.OrdinalIgnoreCase))
                return File.Exists(file);
            return app is "notepad++.exe" or "sublime_text.exe" or "vlc.exe" ? File.Exists(file) : Directory.Exists(file);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    private static string Normalize(string raw)
    {
        if (raw.StartsWith("file:///",StringComparison.OrdinalIgnoreCase))
            return WindowsLocalCapture.TryExplorerFolder(raw,out var decoded) ? decoded : "";
        return raw.Replace("$USER_HOME$",Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            .Replace('/','\\').TrimEnd('\\');
    }

    internal static IEnumerable<string> XmlEntries(byte[] bytes,bool notepad)
    {
        using var input = new MemoryStream(bytes,false);
        using var reader = XmlReader.Create(input,new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4194304 });
        var doc = XDocument.Load(reader);
        if (notepad) return doc.Descendants("File").Select(e => (string?)e.Attribute("filename") ?? "").ToArray();
        return doc.Descendants("component").Where(c => (string?)c.Attribute("name") == "RecentProjectsManager")
            .Descendants().Select(e => e.Name.LocalName == "entry" ? (string?)e.Attribute("key") :
                e.Name.LocalName == "path" ? (string?)e.Attribute("value") ?? e.Value : null)
            .OfType<string>().Take(5).ToArray();
    }

    internal static IEnumerable<string> StateEntries(JsonElement element,string app)
    {
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var part in element.EnumerateArray())
                foreach (var entry in StateEntries(part,app)) yield return entry;
        if (element.ValueKind != JsonValueKind.Object) yield break;
        foreach (var field in element.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.String &&
                (app == "sublime_text.exe" && field.Name == "file" ||
                 app == "windowsterminal.exe" && field.Name == "startingDirectory" ||
                 (app is "code.exe" or "cursor.exe") && (field.Name is "folder" or "folderUri" or "workspace" or "configPath")))
                yield return field.Value.GetString()!;
            else if (field.Name is "openedWindows" or "lastActiveWindow" or "workspaceFolders" or "workspace" or
                "windows" or "buffers" or "groups" or "sheets" or "panes" or "tabLayout" or "tabs" or "tab" or "actions" or "args")
                foreach (var entry in StateEntries(field.Value,app)) yield return entry;
        }
    }

    private static IEnumerable<string> ReadPaths(string app,string roaming)
    {
        if (app == "notepad++.exe")
            return XmlEntries(BrowserProfiles.ReadBounded(Path.Combine(roaming,"Notepad++","session.xml")),true);
        if (Products.TryGetValue(app,out string? product))
        {
            var root = Path.Combine(roaming,product == "AndroidStudio" ? "Google" : "JetBrains");
            LocalCapturePath.CheckOrdinaryPath(root,false);
            var candidate = Directory.EnumerateDirectories(root,product+"*").Take(40).OrderByDescending(s=>s,StringComparer.Ordinal).First();
            return XmlEntries(BrowserProfiles.ReadBounded(Path.Combine(candidate,"options","recentProjects.xml")),false);
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] paths = app switch
        {
            "code.exe" or "cursor.exe" => [Path.Combine(roaming,app == "code.exe" ? "Code" : "Cursor",@"User\globalStorage\storage.json")],
            "windowsterminal.exe" => [Path.Combine(local,@"Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\state.json"),
                Path.Combine(local,@"Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\state.json"),
                Path.Combine(local,@"Microsoft\Windows Terminal\LocalState\state.json")],
            "sublime_text.exe" => [Path.Combine(roaming,@"Sublime Text\Local\Auto Save Session.sublime_session"),
                Path.Combine(roaming,@"Sublime Text\Local\Session.sublime_session"),
                Path.Combine(roaming,@"Sublime Text 3\Local\Session.sublime_session")],
            _ => []
        };
        using var doc = JsonDocument.Parse(BrowserProfiles.ReadBounded(paths.First(File.Exists)),new JsonDocumentOptions {MaxDepth=48});
        var node = doc.RootElement;
        if (app is "code.exe" or "cursor.exe") node = node.GetProperty("windowsState");
        if (app == "windowsterminal.exe") node = node.GetProperty("persistedWindowLayouts");
        return StateEntries(node,app).Take(200).ToArray();
    }

    internal static (string File,int Seconds) Media(string ini,string title)
    {
        var section = ini.Split("[RecentsMRL]",StringSplitOptions.None);
        if (section.Length < 2) return ("",0);
        var lines = section[1].Split('\n').Select(l=>l.Trim()).TakeWhile(l=>!l.StartsWith('[')).ToArray();
        var files = lines.FirstOrDefault(l=>l.StartsWith("list=",StringComparison.Ordinal))?[5..].Split(", ") ?? [];
        var times = lines.FirstOrDefault(l=>l.StartsWith("times=",StringComparison.Ordinal))?[6..].Split(',',StringSplitOptions.TrimEntries) ?? [];
        if (files.Length==0)
            files=lines.Where(line=>line.Contains('=') && line[..line.IndexOf('=')].Split('\\') is [var a,var b] &&
                int.TryParse(a,out _) && int.TryParse(b,out _)).Select(line=>line[(line.IndexOf('=')+1)..]).Take(30).ToArray();
        for (int i=0;i<Math.Min(files.Length,30);i++)
        {
            string path = Normalize(files[i].Trim('"'));
            if (!Format("vlc.exe",path)) continue;
            string leaf = path[(path.LastIndexOf('\\')+1)..];
            if (!title.StartsWith(leaf+" - ",StringComparison.OrdinalIgnoreCase) &&
                !title.StartsWith(Path.GetFileNameWithoutExtension(leaf)+" - ",StringComparison.OrdinalIgnoreCase)) continue;
            return (path,i < times.Length && int.TryParse(times[i],out int ms) && ms > 0 ? ms/1000 : 0);
        }
        return ("",0);
    }

    internal static (string Resources,int Seconds) Discover(string app,nint window,DesktopPreferences rules,uint processId)
    {
        if (!Recognized(app)) return ("",0);
        bool Include(string file) => Format(app,file) && !rules.Excludes(new(LocalCaptureTargetKind.Folder,file)) && Accessible(app,file);
        try
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (app == "vlc.exe")
            {
                var item = Media(Encoding.UTF8.GetString(BrowserProfiles.ReadBounded(Path.Combine(roaming,@"vlc\vlc-qt-interface.ini"))),
                    WindowRecovery.Caption(window));
                return Include(item.File) ? (item.File,VlcPlayback.Observe(processId,item.File,item.Seconds,Path.Combine(roaming,"vlc"))) : ("",0);
            }
            var files = ReadPaths(app,roaming).Select(Normalize).Where(Include)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(app == "windowsterminal.exe" ? 20 : 50);
            var list = new List<string>();
            foreach (var file in files)
            {
                if (list.Sum(s => s.Length+3)+file.Length > 7000) break;
                list.Add(file);
            }
            return (string.Join('\n',list),0);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return ("",0); }
    }
}
