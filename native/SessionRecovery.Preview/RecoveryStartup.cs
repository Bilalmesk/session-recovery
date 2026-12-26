#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.Win32;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

// Only time markers are persisted. Never infer consent to launch from an event.
internal static class RecoveryStartup
{
    private const string State=@"Software\Bilalmesk\Session Recovery Studio 5.3\Recovery";
    private static long session;
    private static bool worker=>ProtectionHost.IsWorker;
    internal static DateTimeOffset? Boundary {get; private set;}
    internal static bool Requested {get; private set;}
    internal static bool SignInTimeUnavailable {get; private set;}
    internal static bool MarkerTrackingUnavailable {get; private set;}
    private static long? RetainedPrior;
    private static StartupRecoveryOffer? Offer;
    private static StartupRecoveryCandidate? Prepared;

    internal static (StartupRecoveryOffer? Plan, StartupRecoveryCandidate? Candidate) TakeOffer()
    {
        var value=(Offer,Prepared);
        Offer=null;
        Prepared=null;
        return value;
    }

    private static long? Read(string key)
    {
        try
        {
            using var data=Registry.CurrentUser.OpenSubKey(State);
            return data?.GetValue(key) switch
            {
                null=>0,
                long value when StartupRecoveryMarkers.Legal(value)=>value,
                _=>null,
            };
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return null; }
    }
    private static bool Store(string key,long value)
    {
        try
        {
            using var data=Registry.CurrentUser.CreateSubKey(State);
            data.SetValue(key,value,RegistryValueKind.QWord);
            data.Flush();
            return true;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return false; }
    }
    internal static void Arm()
    {
        long stamp=DateTimeOffset.UtcNow.UtcTicks;
        string name=worker?"Protection":"Studio";
        if(worker)
        {
            session=stamp;
            Store(name,session);
            return;
        }
        // No verified ownership after a failed or uncertain registry write.
        // Leave whatever marker persisted rather than clearing it on exit.
        if(MarkerTrackingUnavailable) return;
        session=StartupRecoveryMarkers.TryArm(stamp,value=>Store(name,value),()=>Read(name))??0;
        if(session==0) MarkerTrackingUnavailable=true;
    }
    internal static void End()
    {
        string name=worker?"Protection":"Studio";
        if(worker)
        {
            if(session!=0 && Read(name)==session) Store(name,0);
        }
        else if(session!=0)
        {
            var value=StartupRecoveryMarkers.GracefulEndValue(session,Read(name),Read("Reviewed"),RetainedPrior,Requested);
            if(value is { } retained) Store(name,retained);
        }
        session=0;
    }
    internal static bool Acknowledge()
    {
        if(Boundary is { } time &&
            !StartupRecoveryMarkers.TryAcknowledge(time.UtcTicks,()=>Read("Reviewed"),value=>Store("Reviewed",value))) return false;
        Requested=false;
        RetainedPrior=0;
        return true;
    }
    internal static bool Begin(bool signIn)
    {
        bool handedOff=ProtectionHost.Stop();
        try
        {
            var policy=DesktopPreferenceStore.ForCurrentUser().Read().Protection;
            var now=DateTimeOffset.UtcNow;
            Requested=signIn && policy.ReviewEverySignIn;
            long? studio=Read("Studio"),protection=handedOff?0:Read("Protection"),reviewed=Read("Reviewed");
            // Retain before event queries or cleanup. If the registry cannot
            // be observed, do not replace an unknown previous marker at all.
            RetainedPrior=StartupRecoveryMarkers.UnresolvedPrior(studio,protection,handedOff,reviewed,now.UtcTicks,null);
            if(RetainedPrior is null)
            {
                MarkerTrackingUnavailable=true;
                return false;
            }
            if(policy.CrashPrompt)
            {
                if(RetainedPrior is >0) Boundary=now;
                var events=RecoveryEvent.Recent();
                var recent=events?.Where(e=>e.Time<=now && e.Code is 41 or 6008 or 1001 or 6006 or 1074)
                    .OrderByDescending(e=>e.Time).FirstOrDefault();
                RetainedPrior=StartupRecoveryMarkers.UnresolvedPrior(studio,protection,handedOff,reviewed,now.UtcTicks,recent?.Time.UtcTicks);
                Boundary=null;
                if(recent is {Code:41 or 6008 or 1001} && recent.Time.UtcTicks>reviewed &&
                    now-recent.Time<=TimeSpan.FromHours(policy.MaxAgeHours))
                    Boundary=recent.Time;
                if(RetainedPrior is >0) Boundary=now;
            }
            else RetainedPrior=0;
            if(Boundary!=null || signIn && policy.ReviewEverySignIn)
            {
                var logon=signIn ? CurrentUserLogonTime.Read(now) : null;
                if(signIn && logon is null)
                    SignInTimeUnavailable=true;
                Offer=StartupRecoveryOffer.Create(signIn,logon,Boundary,now,policy.MaxAgeHours);
            }
            if(Boundary!=null && Offer is { } plan)
            {
                // Keep the exact existing crash preflight result. The UI
                // must not select a different capture while opening the offer.
                var preflight=plan.Preflight(LocalCaptureStore.OpenProfile(DesktopTestBuild.Profile).List());
                Prepared=preflight.Candidate;
                if(Prepared is null)
                {
                    Offer=null;
                    if(preflight.CanAcknowledgeEmpty && Acknowledge()) Boundary=null;
                }
            }
            Requested=Boundary!=null || signIn && policy.ReviewEverySignIn;
            if(StartupRecoveryMarkers.CanClearStaleProtection(handedOff,RetainedPrior)) Store("Protection",0);
            if(signIn && !Requested && !handedOff && policy.Enabled && policy.ProtectAfterExit &&
                ProtectionHost.Start()) { Store("Studio",0); return true; }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            // A failed preflight cannot acknowledge an interruption or fall
            // back to a new capture. Keep the requested review visible with
            // the manual-selection guidance instead.
            if(RetainedPrior is null) MarkerTrackingUnavailable=true;
            if(Requested || Offer!=null || Boundary!=null || SignInTimeUnavailable)
            {
                Offer=null;
                Prepared=null;
                Requested=true;
            }
        }
        Arm();
        return false;
    }
}
#endif
