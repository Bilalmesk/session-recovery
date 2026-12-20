namespace SessionRecovery.Core;

public enum StudioFolder { Data, Captures, Preferences, Receipts, Archive }

public sealed partial class LocalCaptureStore
{
    public string StudioDirectory(StudioFolder item)
    {
        if(!IsDesktopTest) throw new NotSupportedException();
        var home=Path.GetDirectoryName(root)??throw new IOException();
        string directory=item switch {
            StudioFolder.Data=>home,
            StudioFolder.Captures=>root,
            StudioFolder.Preferences=>Path.Combine(home,"Preferences"),
            StudioFolder.Receipts=>Path.Combine(home,"Restore Requests"),
            StudioFolder.Archive=>Path.Combine(root,"Archive"),
            _=>throw new ArgumentException()
        };
        LocalCapturePath.CheckOrdinaryPath(directory,false);
        if(!Directory.Exists(directory)) throw new IOException();
        return directory;
    }

    public void MoveHistoryItem(Guid id,string hash,bool bringBack)
    {
        if(!IsDesktopTest || id==Guid.Empty || !ApprovedRestore.IsSha256(hash)) throw new IOException();
        using var held=CreateCheckpointWriteLease().TryAcquire()??throw new IOException();
        var archive=Path.Combine(root,"Archive");
        LocalCapturePath.CheckOrdinaryPath(archive,true);
        if(!bringBack)
        {
            var prefs=DesktopPreferenceStore.ForCurrentUser().Read();
            var key=DesktopPreferences.Key(id,hash);
            if(prefs.UndoKey==key || prefs.Items.GetValueOrDefault(key)?.Pinned==true) throw new IOException();
            Directory.CreateDirectory(archive);
        }
        else if(Names().Length>=MaxCaptures) throw new IOException();
        LocalCapturePath.CheckOrdinaryPath(archive,false);
        var archived=OpenProtected(archive,CaptureDataProfile.DesktopTest);
        var from=bringBack?archived:this;
        var to=bringBack?this:archived;
        if(from.Read(id,hash)==null) throw new IOException();
        var destination=Path.Combine(to.root,Name(id));
        LocalCapturePath.CheckOrdinaryPath(destination,true);
        File.Move(Path.Combine(from.root,Name(id)),destination,overwrite:false);
    }

    public LocalCaptureSummary[] RecentArchived(CancellationToken token)
    {
        if(!IsDesktopTest) throw new NotSupportedException();
        var archive=Path.Combine(root,"Archive");
        LocalCapturePath.CheckOrdinaryPath(archive,true);
        if(!Directory.Exists(archive)) return [];
        var store=OpenProtected(archive,CaptureDataProfile.DesktopTest);
        var result=new List<LocalCaptureSummary>();
        foreach(string name in Directory.EnumerateFiles(archive,"capture-*.srse")
            .OrderByDescending(File.GetLastWriteTimeUtc).Take(100))
        {
            token.ThrowIfCancellationRequested();
            var leaf=Path.GetFileName(name);
            if(leaf.Length!=45 || !Guid.TryParseExact(leaf.AsSpan(8,32),"N",out var id) || leaf!=Name(id)) continue;
            try
            {
                if(store.Read(id) is { } data)
                    result.Add(new(id,data.CapturedAt,data.Targets.Count(t=>t.Kind==LocalCaptureTargetKind.Application),
                        data.Targets.Count(t=>t.Kind==LocalCaptureTargetKind.Folder),data.SourceSha256,LocalCaptureStatus.Ready,data.Imported));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) {}
        }
        return result.OrderByDescending(x=>x.CapturedAt).ToArray();
    }
}
