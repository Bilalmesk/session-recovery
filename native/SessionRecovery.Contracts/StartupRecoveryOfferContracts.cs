using SessionRecovery.Core;

internal static class StartupRecoveryOfferContracts
{
    internal static void Run(string parent, Action<bool,string> check)
    {
        DateTimeOffset logon = DateTimeOffset.Parse("2026-12-20T09:00:00Z");
        DateTimeOffset started=logon.AddMinutes(2);
        string digest=new('a',64);
        LocalCaptureSummary Row(DateTimeOffset at,bool imported=false,
            LocalCaptureStatus status=LocalCaptureStatus.Ready,string? source=null) =>
            new(Guid.NewGuid(),at,1,0,source??digest,status,imported);
        var justBefore=Row(logon.AddSeconds(-2).AddTicks(-1));
        var exactFence=Row(logon.AddSeconds(-2));
        var afterLogon=Row(logon.AddMinutes(1));
        var afterStartup=Row(started.AddMinutes(1));
        var imported=Row(justBefore.CapturedAt!.Value.AddTicks(-1),true);
        var corrupt=Row(justBefore.CapturedAt.Value.AddTicks(-2),status:LocalCaptureStatus.Unavailable);
        var malformed=Row(justBefore.CapturedAt.Value.AddTicks(-3),source:"not-a-digest");
        var older=Row(logon.AddHours(-1));
        var plan=StartupRecoveryOffer.Create(true,logon,null,started,24)!;
        check(plan.Select([imported,afterLogon,older,afterStartup,exactFence,justBefore,corrupt,malformed]) is
            { } selected && selected.Id==justBefore.Id && selected.Digest==digest && selected.CapturedAt==justBefore.CapturedAt,
            "automatic sign-in selects the exact newest verified local record strictly before logon minus two seconds");
        check(plan.Select([afterLogon,afterStartup,exactFence]) is null,
            "post-logon records and the exact two-second fence are never previous workspace candidates");
        check(plan.Select([imported,corrupt,malformed]) is null,
            "imported, unavailable and malformed digest rows are never automatic candidates");
        check(plan.Select([Row(justBefore.CapturedAt.Value) with {Id=Guid.Empty}]) is null,
            "missing capture identity is never selected");
        var oldest=Row(started.AddHours(-24));
        check(plan.Select([oldest])?.Id==oldest.Id && plan.Select([Row(oldest.CapturedAt!.Value.AddTicks(-1))]) is null,
            "inclusive configured age and one tick too old relative to frozen startup time");
        check(StartupRecoveryOffer.Create(true,null,null,started,24) is null &&
            StartupRecoveryOffer.Create(true,started.AddTicks(1),null,started,24) is null &&
            StartupRecoveryOffer.Create(true,DateTimeOffset.MinValue,null,started,24) is null &&
            StartupRecoveryOffer.Create(true,logon,null,started,0) is null,
            "unknown, future, invalid logon time or invalid age cannot enable a sign-in offer");
        check(StartupRecoveryOffer.Create(true,null,logon.AddMinutes(-10),started,24) is null,
            "a crash marker cannot substitute for unverified sign-in evidence");
        var crash=logon.AddMinutes(-5);
        var atCrash=Row(crash);
        var laterThanCrash=Row(crash.AddSeconds(1));
        var crashPlan=StartupRecoveryOffer.Create(true,logon,crash,started,24)!;
        check(crashPlan.Select([justBefore,laterThanCrash,atCrash,older])?.Id==atCrash.Id,
            "known crash cutoff further narrows sign-in selection without treating event time as exact crash time");
        var lateCrash=StartupRecoveryOffer.Create(true,logon,started,started,24)!;
        check(lateCrash.Select([afterLogon,exactFence,justBefore])?.Id==justBefore.Id,
            "a crash reported after sign-in cannot reopen post-logon captures");
        var manual=StartupRecoveryOffer.Create(false,null,crash,started,24)!;
        check(manual.Select([atCrash,laterThanCrash,afterStartup])?.Id==atCrash.Id &&
            StartupRecoveryOffer.Create(false,null,null,started,24) is null,
            "manual interruption review preserves inclusive observed event cutoff without a sign-in inference");
        check(StartupRecoveryOffer.Create(false,null,started.AddTicks(1),started,24) is null,
            "future interruption evidence is unavailable");

        var unavailable=Row(justBefore.CapturedAt.Value,status:LocalCaptureStatus.Unavailable) with {CapturedAt=null,SourceSha256=null};
        var knownEmpty=plan.Preflight([afterLogon,imported,exactFence]);
        var incomplete=plan.Preflight([afterLogon,unavailable]);
        var verifiedPreflight=plan.Preflight([unavailable,justBefore]);
        check(knownEmpty.Candidate is null && knownEmpty.CanAcknowledgeEmpty &&
            incomplete.Candidate is null && !incomplete.CanAcknowledgeEmpty &&
            verifiedPreflight.Candidate?.Id==justBefore.Id && !verifiedPreflight.CanAcknowledgeEmpty,
            "only fully known empty preflight may acknowledge; unavailable evidence cannot hide an eligible record");

        long now=started.UtcTicks, prior=logon.AddMinutes(-2).UtcTicks,
            before=prior-10, after=prior+10;
        long? Pending(long? studio,long? protection,bool handoff=false,long? reviewed=0,long? recent=null) =>
            StartupRecoveryMarkers.UnresolvedPrior(studio,protection,handoff,reviewed,now,recent);
        check(Pending(prior,0)==prior && Pending(0,prior)==prior && Pending(before,prior)==prior &&
            Pending(prior,before)==prior,"retain exact newest prior Studio/protection-only/mixed marker");
        check(Pending(prior,after,true)==prior && Pending(0,prior,true)==0 && Pending(prior,null,true)==prior,
            "active worker handoff excludes its current marker without dropping interrupted Studio evidence");
        check(Pending(prior,0,reviewed:prior)==0 && Pending(prior,0,recent:prior)==0 &&
            Pending(prior,0,recent:after)==0 && Pending(prior,0,recent:before)==prior,
            "resolved or superseded evidence is not retained; older event does not displace marker");
        check(Pending(now+1,0)==0 && Pending(null,prior) is null && Pending(prior,null) is null &&
            Pending(prior,0,reviewed:null) is null && Pending(long.MaxValue,0) is null && Pending(-1,0) is null,
            "future, invalid and unavailable timestamps cannot establish prior evidence");
        check(!StartupRecoveryMarkers.CanClearStaleProtection(false,prior) &&
            !StartupRecoveryMarkers.CanClearStaleProtection(true,0) &&
            !StartupRecoveryMarkers.CanClearStaleProtection(false,null) &&
            StartupRecoveryMarkers.CanClearStaleProtection(false,0),
            "cleanup skips pending, unknown and active worker markers");
        long? End(long? current,long? reviewed=0,long? retained=null,bool requested=true,long armed=0) =>
            StartupRecoveryMarkers.GracefulEndValue(armed==0?now:armed,current,reviewed,retained,requested);
        check(End(now,retained:prior)==prior && End(now,retained:prior,requested:false)==0 &&
            End(now,reviewed:prior,retained:prior)==0 && End(now,reviewed:after,retained:prior)==0,
            "graceful exit restores only the exact still-unresolved prior marker after unknown/failed/cancelled offer");
        check(End(now+5,retained:prior) is null && End(0,retained:prior) is null && End(null,retained:prior) is null &&
            End(now,reviewed:null,retained:prior) is null && End(now,reviewed:0,retained:null) is null &&
            End(now,retained:long.MaxValue) is null && End(now,retained:prior,armed:-1) is null,
            "missing, newer, unreadable or invalid ownership/evidence forbids destructive graceful cleanup");
        check(End(now,retained:0)==0,"normal graceful exit with no prior interruption clears current marker");
        // Pure marker transitions with a synthetic timestamp registry; no OS registry is touched.
        long? studio=prior, reviewed=0;
        bool WriteStudio(long value) { studio=value; return true; }
        bool WriteReviewed(long value) { reviewed=value; return true; }
        check(StartupRecoveryMarkers.TryArm(now,WriteStudio,()=>studio)==now && studio==now,
            "successful verified arm owns the current marker; a forced exit leaves the new marker untouched");
        check(StartupRecoveryMarkers.TryArm(now,_=>false,()=>studio) is null &&
            StartupRecoveryMarkers.TryArm(now,_=>true,()=>prior) is null &&
            StartupRecoveryMarkers.TryArm(now,_=>true,()=>null) is null,
            "failed, mismatched or unverified arm never authorizes graceful cleanup");
        check(!StartupRecoveryMarkers.TryAcknowledge(now,()=>reviewed,_=>false) && reviewed==0 &&
            !StartupRecoveryMarkers.TryAcknowledge(now,()=>reviewed,_=>true) &&
            !StartupRecoveryMarkers.TryAcknowledge(now,()=>null,_=>throw new InvalidOperationException()),
            "failed or unverifiable acknowledgement cannot consume interruption evidence");
        // Protection-only interruption survives a clean Studio close and the
        // following background-worker handoff, even if Protection is replaced.
        long protection=prior;
        studio=0;
        var retained=Pending(studio,protection);
        check(retained==prior && !StartupRecoveryMarkers.CanClearStaleProtection(false,retained) &&
            StartupRecoveryMarkers.TryArm(now,WriteStudio,()=>studio)==now,
            "unresolved protection-only startup keeps prior evidence before arming Studio");
        studio=StartupRecoveryMarkers.GracefulEndValue(now,studio,reviewed,retained,true);
        protection=now+10; // new background worker, not prior evidence
        check(studio==prior && StartupRecoveryMarkers.UnresolvedPrior(studio,protection,true,reviewed,now+20,null)==prior,
            "graceful unresolved Studio exit carries protection-only evidence even after worker restart/handoff");
        check(StartupRecoveryMarkers.TryAcknowledge(now,()=>reviewed,WriteReviewed) && reviewed==now &&
            StartupRecoveryMarkers.TryAcknowledge(prior,()=>reviewed,_=>throw new InvalidOperationException()) && reviewed==now,
            "successful acknowledgement is durable and never rewrites a newer reviewed timestamp");
        check(StartupRecoveryMarkers.ExplicitDecision(true,false,true,false) &&
            StartupRecoveryMarkers.ExplicitDecision(true,false,false,true) &&
            !StartupRecoveryMarkers.ExplicitDecision(true,false,false,false) &&
            !StartupRecoveryMarkers.ExplicitDecision(false,false,true,false) &&
            !StartupRecoveryMarkers.ExplicitDecision(true,true,false,true),
            "only a live explicit Review/Skip decision, never teardown or canceled page, acknowledges evidence");

        // Actual isolated store, never current-user captures. An accepted candidate
        // is immutable and may not silently switch to another existing record.
        var store=new LocalCaptureStore(Path.Combine(parent,"startup-offer"),b=>b.ToArray(),b=>b.ToArray());
        var target=new LocalCaptureTarget(LocalCaptureTargetKind.Application,@"C:\Fixture\Editor.exe");
        var previous=store.Save([target],logon.AddMinutes(-5));
        var fallback=store.Save([target],logon.AddMinutes(-6));
        var frozen=plan.Select(store.List())!;
        var post=store.Save([target],started.AddMinutes(1));
        check(frozen.Id==previous.Id && frozen.Digest==previous.SourceSha256 && frozen.IsAvailable(store,default),
            "an exact startup offer binds actual protected record ID, digest and time despite a later capture");
        // Exercise the same bound record read that runs when Review opens,
        // after the modal may have remained on screen for an arbitrary time.
        bool MayReviewAcknowledge(bool exactEntry,bool current=true,bool canceled=false) =>
            StartupRecoveryMarkers.CanAcknowledgeDecision(current,canceled,true,false,exactEntry);
        bool opened=frozen.Matches(store.Read(frozen.Id,frozen.Digest));
        check(opened && MayReviewAcknowledge(opened) && !MayReviewAcknowledge(false) &&
            !MayReviewAcknowledge(opened,current:false) && !MayReviewAcknowledge(opened,canceled:true),
            "Primary acknowledgement requires exact successful review entry and an unchanged live page/window");
        check(StartupRecoveryMarkers.CanAcknowledgeDecision(true,false,false,true,false) &&
            !StartupRecoveryMarkers.CanAcknowledgeDecision(false,false,false,true,false) &&
            !StartupRecoveryMarkers.CanAcknowledgeDecision(true,true,false,true,false) &&
            !StartupRecoveryMarkers.CanAcknowledgeDecision(true,false,false,false,false),
            "explicit current Skip may acknowledge without a review window; teardown/cancel cannot");
        bool TryOpenExact(LocalCaptureStore source)
        {
            try { return frozen.Matches(source.Read(frozen.Id,frozen.Digest)); }
            catch(IOException) { return false; }
        }
        check(!frozen.Matches(previous with {CapturedAt=previous.CapturedAt.AddTicks(1)}) &&
            !frozen.Matches(previous with {Imported=true}) && !frozen.Matches(fallback) && !frozen.Matches(null),
            "successful entry must be the same local capture identity, digest, origin and time");
        string file=Path.Combine(parent,"startup-offer",$"capture-{previous.Id:N}.srse");
        byte[] verified=File.ReadAllBytes(file);
        File.WriteAllBytes(file,File.ReadAllBytes(Path.Combine(parent,"startup-offer",$"capture-{fallback.Id:N}.srse")));
        check(!frozen.IsAvailable(store,default) && store.Read(fallback.Id,fallback.SourceSha256)!=null,
            "changed bound bytes refuse the offer, no substitution of a different readable capture");
        check(!MayReviewAcknowledge(TryOpenExact(store)),
            "capture replacement during the offer prompt cannot acknowledge a failed exact entry");
        var damagedOnly=new LocalCaptureStore(Path.Combine(parent,"startup-offer-damaged"),b=>b.ToArray(),b=>b.ToArray());
        var damaged=damagedOnly.Save([target],logon.AddMinutes(-7));
        File.WriteAllBytes(Path.Combine(parent,"startup-offer-damaged",$"capture-{damaged.Id:N}.srse"),[0,1,2]);
        var damagedRows=damagedOnly.List();
        check(damagedRows.Count==1 && damagedRows[0].Status==LocalCaptureStatus.Unavailable &&
            !plan.Preflight(damagedRows).CanAcknowledgeEmpty && plan.Preflight(damagedRows).Candidate is null,
            "real unreadable synthetic store row forbids known-empty acknowledgement");
        File.WriteAllBytes(file,verified);
        File.Delete(file);
        check(!frozen.IsAvailable(store,default) && store.Read(post.Id,post.SourceSha256)!=null,
            "removed exact capture cannot resolve to a newly saved workspace");
        check(!MayReviewAcknowledge(TryOpenExact(store)),
            "capture removal during the offer prompt cannot acknowledge a failed exact entry");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        bool canceled=false;
        try { frozen.IsAvailable(store,cancelled.Token); }
        catch(OperationCanceledException) { canceled=true; }
        check(canceled,"cancelled offer does not read the bound target");

        if(Environment.Is64BitProcess)
            check(CurrentUserLogonTime.NativeLayoutValid,"native 64-bit LUID, TOKEN_STATISTICS and bounded LSA prefix layouts");
        check(!CurrentUserLogonTime.ValidPrefixSize(0) && !CurrentUserLogonTime.ValidPrefixSize(87) &&
            CurrentUserLogonTime.ValidPrefixSize(88) && CurrentUserLogonTime.ValidPrefixSize(4096) &&
            !CurrentUserLogonTime.ValidPrefixSize(4097),"LSA result admits only a complete bounded Win64 prefix");
        long filetime=logon.ToFileTime();
        DateTimeOffset? Validate(long time,uint type=2,bool id=true,bool sid=true,int session=3,uint reported=3) =>
            CurrentUserLogonTime.Validate(time,type,id,sid,session,reported,started);
        check(Validate(filetime)==logon && Validate(filetime,10)==logon &&
            Validate(filetime,11)==logon && Validate(filetime,12)==logon,
            "trusted matching own interactive or cached interactive session time is accepted");
        check(Validate(filetime,id:false) is null && Validate(filetime,sid:false) is null &&
            Validate(filetime,session:0,reported:0) is null && Validate(filetime,reported:4) is null,
            "wrong authentication identity, SID, service session and different session are unavailable");
        check(new uint[]{0,3,4,5,7,8,9,13,99}.All(type=>Validate(filetime,type) is null),
            "noninteractive, unlock, network and service logon types cannot establish sign-in time");
        check(Validate(0) is null && Validate(-1) is null && Validate(long.MaxValue) is null &&
            Validate(started.AddTicks(1).ToFileTime()) is null,
            "missing, invalid, out-of-range and future native logon times are refused");
        if(!OperatingSystem.IsWindows())
            check(CurrentUserLogonTime.Read(started) is null,"non-Windows native query refuses without attempting interop");
    }
}
