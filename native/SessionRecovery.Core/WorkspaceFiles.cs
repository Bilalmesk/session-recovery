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

    // Qt 5 QSettings quotes list elements and consumes backslash escapes
    // before testing delimiters in both quoted and unquoted items. An unsupported
    // escape loses just that slot, while structural uncertainty rejects the list.
    private static string[]? QtRecentList(ReadOnlySpan<char> input)
    {
        var items = new List<string>();
        while (true)
        {
            input = input.TrimStart(" \t");
            bool quoted = !input.IsEmpty && input[0] == '"';
            int start = quoted ? 1 : 0;
            bool escaped = false;
            int end = start;
            for (; end < input.Length; end++)
            {
                char c = input[end];
                if (c == '\\')
                {
                    escaped = true;
                    if (++end == input.Length) return null; // incomplete or continued line
                    continue;
                }
                if (quoted ? c == '"' : c == ',') break;
                if (!quoted && c is '"' or ';') return null;
            }
            if (quoted && end == input.Length) return null;
            var item = input[start..end];
            if (!quoted) item = item.TrimEnd(" \t");
            // VLC normally percent-encodes local URIs; do not manufacture a path
            // (or a timestamp) by guessing how an unsupported escape decodes.
            if (items.Count < 30) items.Add(escaped ? "" : item.ToString());
            input = quoted ? input[(end + 1)..].TrimStart(" \t") : input[end..];
            if (input.IsEmpty) return items.ToArray();
            if (input[0] != ',') return null;
            input = input[1..];
        }
    }

    internal static (string File,int Seconds) Media(string ini,string title)
    {
        var section = ini.Split("[RecentsMRL]",StringSplitOptions.None);
        if (section.Length < 2) return ("",0);
        var lines = section[1].Split('\n').Select(l=>l.Trim()).TakeWhile(l=>!l.StartsWith('[')).ToArray();
        var list = lines.FirstOrDefault(l=>l.StartsWith("list=",StringComparison.Ordinal));
        var files = list == null ? [] : QtRecentList(list.AsSpan(5));
        if (files == null) return ("",0);
        var timeList = lines.FirstOrDefault(l=>l.StartsWith("times=",StringComparison.Ordinal));
        var times = timeList == null ? [] : QtRecentList(timeList.AsSpan(6)) ?? [];
        if (files.Length==0)
            files=lines.Where(line=>line.Contains('=') && line[..line.IndexOf('=')].Split('\\') is [var a,var b] &&
                int.TryParse(a,out _) && int.TryParse(b,out _)).Select(line=>line[(line.IndexOf('=')+1)..]).Take(30).ToArray();
        // Prefer the full leaf to a title without its extension. If multiple
        // equally matching, distinct paths remain, the caption cannot identify
        // a unique resource to reopen. Never silently pick the first recent.
        string selected = "";
        int priority = 0, selectedSeconds = 0;
        bool ambiguous = false;
        for (int i=0;i<Math.Min(files.Length,30);i++)
        {
            string path = Normalize(files[i].Trim('"'));
            if (!Format("vlc.exe",path)) continue;
            string leaf = path[(path.LastIndexOf('\\')+1)..];
            int match = title.StartsWith(leaf+" - ",StringComparison.OrdinalIgnoreCase) ? 2
                : title.StartsWith(Path.GetFileNameWithoutExtension(leaf)+" - ",StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (match == 0 || match < priority) continue;
            int seconds = i < times.Length && int.TryParse(times[i],out int ms) && ms > 0 ? ms/1000 : 0;
            if (match > priority)
            {
                selected = path;
                selectedSeconds = seconds;
                priority = match;
                ambiguous = false;
            }
            else if (!string.Equals(selected,path,StringComparison.Ordinal)) ambiguous = true;
            else if (selectedSeconds != seconds) selectedSeconds = 0;
        }
        return ambiguous ? ("",0) : (selected,selectedSeconds);
    }

    internal static string PackLocalResources(IEnumerable<string> files)
    {
        // Include two quotes and a separator per resource, like the editor restore budget.
        int remaining = 7000;
        var list = new List<string>();
        foreach (var file in files)
        {
            int cost = file.Length + 3;
            if (cost > remaining) continue;
            list.Add(file);
            remaining -= cost;
            if (remaining < 7) break; // Shortest eligible local path is four characters.
        }
        return string.Join('\n',list);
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
            return (PackLocalResources(files),0);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return ("",0); }
    }
}
