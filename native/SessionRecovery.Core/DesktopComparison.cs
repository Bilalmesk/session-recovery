namespace SessionRecovery.Core;

public sealed record DesktopComparison(string[] Added,string[] Removed)
{
    public static DesktopComparison Compare(LocalCaptureSnapshot from, LocalCaptureSnapshot to)
    {
        static (HashSet<string> Paths, HashSet<string> Tabs) Items(LocalCaptureSnapshot snapshot)
        {
            // Match the capture's local-path identity policy without treating
            // URL paths as case-insensitive or claiming live filesystem identity.
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tabs=new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in snapshot.Targets)
            {
                paths.Add((target.Kind==LocalCaptureTargetKind.Application?"App · ":"Folder · ")+target.Path);
                if (target.Context is not { } context) continue;
                foreach (var line in context.Lines)
                    if (line.Length>0)
                    {
                        if (context.Browser>0) tabs.Add("Tab · "+line[(line.IndexOf('\t')+1)..]);
                        else paths.Add("File · "+line);
                    }
            }
            return (paths,tabs);
        }
        static string[] Difference((HashSet<string> Paths, HashSet<string> Tabs) first,
            (HashSet<string> Paths, HashSet<string> Tabs) second) =>
            first.Paths.Except(second.Paths,StringComparer.OrdinalIgnoreCase)
                .Concat(first.Tabs.Except(second.Tabs,StringComparer.Ordinal)).Order().ToArray();
        var older=Items(from);
        var newer=Items(to);
        return new(Difference(newer,older),Difference(older,newer));
    }
}

public sealed partial class LocalCaptureStore
{
    public int QuarantineUnavailable(CancellationToken token)
    {
        if(!IsDesktopTest) throw new NotSupportedException();
        using var lease=CreateCheckpointWriteLease().TryAcquire(token) ?? throw new IOException();
        LocalCapturePath.CheckOrdinaryPath(root,false);
        var gate=Path.Combine(root,".capture.lock");
        LocalCapturePath.CheckOrdinaryPath(gate,true);
        using var held=new FileStream(gate,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var folder=Path.Combine(root,"Quarantine");
        LocalCapturePath.CheckOrdinaryPath(folder,true);
        Directory.CreateDirectory(folder);
        LocalCapturePath.CheckOrdinaryPath(folder,false);
        int count=0;
        void Quarantine(string source)
        {
            token.ThrowIfCancellationRequested();
            LocalCapturePath.CheckOrdinaryPath(source,false);
            if(File.GetLastWriteTimeUtc(source)>DateTime.UtcNow.AddHours(-24)) return;
            var dest=Path.Combine(folder,Path.GetFileName(source));
            LocalCapturePath.CheckOrdinaryPath(dest,true);
            if(File.Exists(dest)) return;
            File.Move(source,dest,overwrite:false);
            count++;
        }
        foreach(var row in List(token).Where(r=>r.Status==LocalCaptureStatus.Unavailable))
        {
            try { _=Read(row.Id); }
            catch(IOException) { Quarantine(Path.Combine(root,Name(row.Id))); }
        }
        foreach(var file in Directory.EnumerateFiles(root,".capture-*.part"))
        {
            string name=Path.GetFileName(file);
            if(name.Length==46 && Guid.TryParseExact(name.AsSpan(9,32),"N",out var id) && name==$".capture-{id:N}.part")
                Quarantine(file);
        }
        return count;
    }
}
