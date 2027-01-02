namespace SessionRecovery.Core;

public sealed record DesktopComparison(string[] Added,string[] Removed)
{
    public static DesktopComparison Compare(LocalCaptureSnapshot from, LocalCaptureSnapshot to)
    {
        static HashSet<string> Items(LocalCaptureSnapshot snapshot)
        {
            var items=new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in snapshot.Targets)
            {
                items.Add((target.Kind==LocalCaptureTargetKind.Application?"App · ":"Folder · ")+target.Path);
                if (target.Context is not { } context) continue;
                foreach (var line in context.Lines)
                    if (line.Length>0)
                        items.Add(context.Browser>0 ? "Tab · "+line[(line.IndexOf('\t')+1)..] : "File · "+line);
            }
            return items;
        }
        var older=Items(from);
        var newer=Items(to);
        return new(newer.Except(older).Order().ToArray(),older.Except(newer).Order().ToArray());
    }
}

/// <summary>What a cleanup did, or would do: how many files and how many bytes.</summary>
public sealed record StorageCleanup(int Files, long Bytes);

public sealed partial class LocalCaptureStore
{
    /// <summary>
    /// The existing behaviour, unchanged for its callers: move what is safe to move and say how many.
    /// </summary>
    public int QuarantineUnavailable(CancellationToken token) => QuarantineReport(token, apply: true).Files;

    /// <summary>
    /// The same walk with a choice. <paramref name="apply"/> false answers what would be moved and
    /// how much it would free without touching anything, because a cleanup command that acts on a
    /// bare call is a trap for the person whose machine has already gone wrong.
    /// </summary>
    public StorageCleanup QuarantineReport(CancellationToken token, bool apply)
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
        int count=0; long bytes=0;
        void Quarantine(string source)
        {
            token.ThrowIfCancellationRequested();
            LocalCapturePath.CheckOrdinaryPath(source,false);
            if(File.GetLastWriteTimeUtc(source)>DateTime.UtcNow.AddHours(-24)) return;
            var dest=Path.Combine(folder,Path.GetFileName(source));
            LocalCapturePath.CheckOrdinaryPath(dest,true);
            if(File.Exists(dest)) return;
            long size;
            try { size=new FileInfo(source).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            if (!apply) { count++; bytes+=size; return; }
            File.Move(source,dest,overwrite:false);
            count++; bytes+=size;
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
        return new(count,bytes);
    }
}
