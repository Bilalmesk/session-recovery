using SessionRecovery.Core;

internal static class CaptureStorageContracts
{
    internal static void Run(string root,Action<bool,string> check)
    {
        string dir=Path.Combine(root,"storage-scope-fixture");
        var store=new LocalCaptureStore(dir,clear=>clear.ToArray(),frame=>frame.ToArray());
        var empty=store.ReadActiveOverviewMetrics(store.List(),CancellationToken.None);
        check(empty.LogicalBytes==0 && empty.Failed==0 && !Directory.Exists(dir),
            "empty readable active scope is zero without creating a store");
        var drive=new DriveInfo(Path.GetPathRoot(root)!);
        var free=LocalCaptureStore.ProfileDriveFreeBytes(dir);
        check(drive.DriveType==DriveType.Fixed ? free is >=0 : free is null,
            "measure available space on the fixed profile drive, independently of capture files");
        check(LocalCaptureStore.ProfileDriveFreeBytes("relative-path") is null,
            "invalid profile drive is unavailable, not zero");
        check(LocalCaptureStore.DiskSpaceDeduction(null) is null &&
            LocalCaptureStore.DiskSpaceDeduction(200L*1024*1024-1)==25 &&
            LocalCaptureStore.DiskSpaceDeduction(200L*1024*1024)==0,
            "retain the low-space threshold and represent unavailable assessment separately");
        var score=new RecoveryOverview(100,[],0,0,0,0,0,0,[],null,null);
        check(score.AssessedScore is null && (score with {FreeBytes=500L*1024*1024}).AssessedScore==100,
            "unavailable free-space evidence cannot yield a complete recovery score");

        var target=new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Fixture\Editor.exe");
        var first=store.Save([target],DateTimeOffset.UtcNow);
        var second=store.Save([target],DateTimeOffset.UtcNow);
        string firstPath=Path.Combine(dir,$"capture-{first.Id:N}.srse");
        string secondPath=Path.Combine(dir,$"capture-{second.Id:N}.srse");
        long bytes1=new FileInfo(firstPath).Length,bytes2=new FileInfo(secondPath).Length;
        string corrupt=Path.Combine(dir,$"capture-{Guid.NewGuid():N}.srse");
        File.WriteAllBytes(corrupt,[0,1,2]);
        File.WriteAllBytes(Path.Combine(dir,"unrelated.bin"),new byte[123]);
        var initial=store.ReadActiveOverviewMetrics(store.List(),CancellationToken.None);
        check(initial.LogicalBytes==bytes1+bytes2 && initial.Failed==1 && initial.UniqueApps==1,
            "readable active logical lengths exclude corrupt and unrelated files");
        string archive=Directory.CreateDirectory(Path.Combine(dir,"Archive")).FullName;
        string archived=Path.Combine(archive,Path.GetFileName(firstPath));
        File.Move(firstPath,archived);
        var after=store.ReadActiveOverviewMetrics(store.List(),CancellationToken.None);
        check(after.LogicalBytes==bytes2 && after.Failed==1 && new FileInfo(archived).Length==bytes1,
            "archiving removes a readable capture from the active metric without reclaiming its file bytes");
        check(new FileInfo(corrupt).Length==3 && new FileInfo(secondPath).Length==bytes2,
            "readable active assessment does not alter corrupt or verified frames");
        var cancel=new CancellationTokenSource();
        cancel.Cancel();
        bool stopped=false;
        try { store.ReadActiveOverviewMetrics(store.List(),cancel.Token); } catch(OperationCanceledException) { stopped=true; }
        check(stopped,"readable active metric respects cancellation");

        // The decode seam belongs to this disposable contract store only. A
        // substitution after the frame has been read cannot supply the size of
        // that verified frame by an additional path-based FileInfo query.
        bool substitute=false;
        var changing=new LocalCaptureStore(dir,clear=>clear.ToArray(),frame=>{
            if(substitute) {substitute=false;File.WriteAllBytes(secondPath,new byte[777]);}
            return frame.ToArray();
        });
        var rows=changing.List().Where(row=>row.Id==second.Id).ToArray();
        substitute=true;
        var sampled=changing.ReadActiveOverviewMetrics(rows,CancellationToken.None);
        check(sampled.LogicalBytes==bytes2 && sampled.Failed==0 && new FileInfo(secondPath).Length==777,
            "size comes from the same digest-verified stored frame, not a subsequently substituted path");
    }
}
