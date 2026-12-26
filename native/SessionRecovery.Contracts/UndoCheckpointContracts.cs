using SessionRecovery.Core;

internal static class UndoCheckpointContracts
{
    private sealed class CountedLease(Action request) : ApprovedRestore.ITargetLease
    {
        public string Identity => new string('a',64);
        public void Request() => request();
        public void Dispose() { }
    }

    internal static void Run(string scratch, Action<bool,string> check)
    {
        string root = Path.Combine(scratch, "undo-receipt-binding");
        var store = new LocalCaptureStore(Path.Combine(root,"captures"), b=>b.ToArray(),
            b=>b.ToArray(), CaptureDataProfile.DesktopTest);
        var prefs = new DesktopPreferenceStore(Path.Combine(root,"preferences"), b=>b.ToArray(), b=>b.ToArray());
        var initial = DesktopPreferences.Fresh();
        prefs.Write(initial.Edit(0,null,null) with {Protection=initial.Protection with {BeforeRestore=true}});
        var target = new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Fixture\Editor.exe");
        var other = new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Fixture\Other.exe");
        var now = DateTimeOffset.UtcNow;
        var observation = new WindowObservation(new(ApprovedRestoreStatus.RequestsRecorded,1),1,1);
        WorkspaceCheckpoint first = default, second = default;
        string? undo = null;
        int calls = 0, records = 0;
        var result = LocalCaptureStore.RestoreWithUndoAsync(true, token =>
        {
            first = LocalCaptureStore.SaveUndoCheckpoint(store,prefs,prefs.Read(),[target],now,token);
            return Task.FromResult(first);
        }, token =>
        {
            calls++;
            // A separate later checkpoint changes the global pointer while this
            // restore is underway. The completed receipt must retain the first.
            second = LocalCaptureStore.SaveUndoCheckpoint(store,prefs,prefs.Read(),[other],now.AddSeconds(1),token);
            return Task.FromResult(observation);
        }, (actual,key) => { records++; undo=key; check(actual==observation,"observed result is preserved"); },
            default).GetAwaiter().GetResult();
        check(result==observation && calls==1 && records==1 && first.Result==CheckpointResult.Saved &&
            second.Result==CheckpointResult.Saved && first.UndoKey is not null && second.UndoKey is not null &&
            prefs.Read().UndoKey==second.UndoKey && undo==first.UndoKey && undo!=prefs.Read().UndoKey,
            "restore receipt binds its own exact verified pre-dispatch checkpoint, not the later global pointer");
        var firstId=Guid.ParseExact(first.UndoKey![..32],"N");
        check(store.Read(firstId,first.UndoKey[33..].ToLowerInvariant())?.Targets.SequenceEqual([target])==true,
            "receipt-bound checkpoint reads the exact original protected capture, not another checkpoint");

        var off = prefs.Read();
        prefs.Write(off.Edit(0,null,null) with {Protection=off.Protection with {BeforeRestore=false}});
        string stale = prefs.Read().UndoKey!;
        undo=stale;
        records=0;
        LocalCaptureStore.RestoreWithUndoAsync(false,
            _ => throw new Exception("Must not capture when protection was not requested."),
            _ =>
            {
                var latest=prefs.Read();
                prefs.Write(latest.Edit(0,null,null) with {Protection=latest.Protection with {BeforeRestore=true}});
                return Task.FromResult(observation);
            },
            (_,key) => { records++; undo=key; }, default).GetAwaiter().GetResult();
        check(prefs.Read().Protection.BeforeRestore && prefs.Read().UndoKey==stale && undo is null && records==1,
            "mid-run enabling does not attach an older undo key to a restore without a new checkpoint");

        // Disabling the next checkpoint setting does not relabel a checkpoint
        // that was already saved for this restore.
        undo=null;
        records=0;
        LocalCaptureStore.RestoreWithUndoAsync(true,token => Task.FromResult(
            LocalCaptureStore.SaveUndoCheckpoint(store,prefs,prefs.Read(),[target],now.AddSeconds(2),token)),
            _ =>
            {
                var latest=prefs.Read();
                prefs.Write(latest.Edit(0,null,null) with {Protection=latest.Protection with {BeforeRestore=false}});
                return Task.FromResult(observation);
            }, (_,key)=>{records++;undo=key;},default).GetAwaiter().GetResult();
        stale=prefs.Read().UndoKey!;
        check(!prefs.Read().Protection.BeforeRestore && undo==stale && undo!=second.UndoKey && records==1,
            "disabling future checkpoints during restore retains the exact checkpoint made for this attempt");

        foreach (var blocked in new WorkspaceCheckpoint[] { new(CheckpointResult.Blocked),new(CheckpointResult.Unchanged),
            new(CheckpointResult.Unknown),new(CheckpointResult.LeaseBusy),new(CheckpointResult.Saved),
            new(CheckpointResult.Saved,""),
            new(CheckpointResult.Saved,DesktopPreferences.Key(Guid.Empty,new string('A',64))),
            new(CheckpointResult.Saved,DesktopPreferences.Key(Guid.NewGuid(),new string('A',64)).ToLowerInvariant()) })
        {
            calls=records=0;
            var unavailable=LocalCaptureStore.RestoreWithUndoAsync(true,_=>Task.FromResult(blocked),
                _=>{calls++;return Task.FromResult(observation);},(_,_)=>records++,default).GetAwaiter().GetResult();
            check(unavailable is null && calls==0 && records==0,
                "required undo without an exact successful checkpoint cannot dispatch or record a restore");
        }

        // Preference publication failure must not authorize execution or replace the old pointer.
        var prior = prefs.Read();
        prefs.Write(prior.Edit(1,null,null));
        bool rejected=false;
        try
        {
            LocalCaptureStore.RestoreWithUndoAsync(true,
                token=>Task.FromResult(LocalCaptureStore.SaveUndoCheckpoint(store,prefs,prior,[target],now,token)),
                _=>throw new Exception("Restore must not run after failed checkpoint publication."),
                (_,_)=>throw new Exception("No completed outcome exists."),default).GetAwaiter().GetResult();
        }
        catch(IOException) { rejected=true; }
        check(rejected && prefs.Read().UndoKey==stale,
            "stale settings publication prevents a launch and preserves the previous checkpoint");

        foreach (var unavailableStore in new[]
        {
            new LocalCaptureStore(Path.Combine(root,"save-failure"), _=>throw new IOException("Synthetic write failure."),
                b=>b.ToArray(),CaptureDataProfile.DesktopTest),
            new LocalCaptureStore(Path.Combine(root,"readback-failure"), b=>b.ToArray(), _=>null,CaptureDataProfile.DesktopTest)
        })
        {
            var previous=prefs.Read();
            bool unavailable=false;
            try
            {
                LocalCaptureStore.RestoreWithUndoAsync(true,
                    token=>Task.FromResult(LocalCaptureStore.SaveUndoCheckpoint(unavailableStore,prefs,previous,[other],now,token)),
                    _=>throw new Exception("No restore before exact saved checkpoint."),
                    (_,_)=>throw new Exception("No completed restore to record."),default).GetAwaiter().GetResult();
            }
            catch(IOException) { unavailable=true; }
            check(unavailable && prefs.Read().Revision==previous.Revision && prefs.Read().UndoKey==previous.UndoKey,
                "failed save or exact protected read-back neither publishes an undo key nor dispatches");
        }

        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped=false;
        int capturesBefore=store.List().Count;
        var preferencesBefore=prefs.Read();
        try
        {
            LocalCaptureStore.RestoreWithUndoAsync(true,token=>
            {
                check(token==cancelled.Token,"checkpoint receives the original cancellation token");
                return Task.FromResult(LocalCaptureStore.SaveUndoCheckpoint(store,prefs,preferencesBefore,[target],now,token));
            },_=>throw new Exception("No restore after cancelled checkpoint."),
                (_,_)=>throw new Exception("No outcome after cancelled checkpoint."),cancelled.Token).GetAwaiter().GetResult();
        }
        catch(OperationCanceledException) { stopped=true; }
        check(stopped && store.List().Count==capturesBefore && prefs.Read().Revision==preferencesBefore.Revision &&
            prefs.Read().UndoKey==preferencesBefore.UndoKey,
            "cancelled save cannot publish a capture or undo pointer, dispatch or record");

        // Real approval/claim executor, synthetic lease: a cancellation after
        // the checkpoint commits still cannot request a target.
        var captured = new ApprovedRestore.Capture(Guid.NewGuid(),new string('b',64),
            [new(0,ApprovedRestoreKind.Application,target.Path)]);
        calls=0;
        var engine=ApprovedRestore.ForContract((_,_)=>captured,
            (_,_)=>new CountedLease(()=>calls++),Path.Combine(root,"restore-requests"));
        var plan=engine.Review(captured.Id,captured.SourceSha256,[0]).Plan!;
        var approval=plan.Approve(plan.ReviewId);
        using var late=new CancellationTokenSource();
        WorkspaceCheckpoint last=default;
        undo=null;
        result=LocalCaptureStore.RestoreWithUndoAsync(true,token=>
        {
            last=LocalCaptureStore.SaveUndoCheckpoint(store,prefs,prefs.Read(),[target],now.AddSeconds(3),token);
            late.Cancel();
            return Task.FromResult(last);
        },token=>plan.ExecuteAndObserveAsync(approval,token),(_,key)=>undo=key,late.Token).GetAwaiter().GetResult();
        check(result?.Result.Status==ApprovedRestoreStatus.Cancelled && calls==0 &&
            plan.ReadPriorOutcomes()[0]==PriorRestoreOutcome.NotRequested && undo==last.UndoKey && undo is not null,
            "late cancellation preserves the completed exact checkpoint while the approved executor dispatches nothing");
    }
}
