"""Source integration checks for the real startup offer, not native UI/LSA evidence."""
from pathlib import Path
import unittest

NATIVE = Path(__file__).resolve().parents[1]
PREVIEW = NATIVE / "SessionRecovery.Preview"
CORE = NATIVE / "SessionRecovery.Core"


class StartupOfferWiring(unittest.TestCase):
    def test_authorized_signin_cannot_fall_back_to_current_clock_or_event_only(self):
        startup = (PREVIEW / "RecoveryStartup.cs").read_text(encoding="utf-8")
        self.assertIn("signIn ? CurrentUserLogonTime.Read(now) : null", startup)
        self.assertIn("StartupRecoveryOffer.Create(signIn,logon,Boundary,now,policy.MaxAgeHours)", startup)
        self.assertIn("if(signIn && logon is null)", startup)
        self.assertIn("SignInTimeUnavailable=true;", startup)
        self.assertIn("if(Boundary!=null && Offer is { } plan)", startup)

    def test_offer_keeps_preflight_candidate_and_consumes_frozen_cutoff(self):
        startup = (PREVIEW / "RecoveryStartup.cs").read_text(encoding="utf-8")
        self.assertIn("var preflight=plan.Preflight(", startup)
        self.assertIn("Prepared=preflight.Candidate;", startup)
        self.assertIn("if(preflight.CanAcknowledgeEmpty && Acknowledge())", startup)
        self.assertIn("if(Prepared is null)", startup)
        user = (PREVIEW / "StudioCapture.Insights.cs").read_text(encoding="utf-8")
        offer = user.split("private async Task OfferRecoveryAsync", 1)[1].split(
            "private async Task HibernateAsync", 1
        )[0]
        self.assertNotIn("Boundary??DateTimeOffset.UtcNow", offer)
        self.assertIn("RecoveryStartup.TakeOffer()", offer)
        self.assertIn("prepared ?? plan.Select(store.List(token))", offer)
        self.assertIn("candidate.IsAvailable(store,token)", offer)
        self.assertIn("ShowReviewWindowAsync(candidate.Id,candidate.Digest,token,candidate)", offer)
        self.assertLess(offer.index("dialog.ShowAsync()"), offer.index("RecoveryStartup.Acknowledge()"))
        self.assertLess(offer.index("candidate.IsAvailable"), offer.index("dialog.ShowAsync()"))

    def test_failed_preflight_retains_review_request_without_ack_or_rescan(self):
        startup = (PREVIEW / "RecoveryStartup.cs").read_text(encoding="utf-8")
        begin = startup.split("internal static bool Begin", 1)[1]
        catch = begin.rsplit("catch(Exception ex) when(ex is not OutOfMemoryException)", 1)[1]
        self.assertIn("if(Requested || Offer!=null || Boundary!=null || SignInTimeUnavailable)", catch)
        self.assertIn("Offer=null;", catch)
        self.assertIn("Prepared=null;", catch)
        self.assertIn("Requested=true;", catch)
        self.assertNotIn("Acknowledge()", catch)
        take = startup.split("TakeOffer()", 1)[1].split("private static long? Read", 1)[0]
        self.assertIn("Offer=null;", take)
        self.assertIn("Prepared=null;", take)
        self.assertIn("return value;", take)

    def test_pending_prior_survives_only_the_owned_graceful_end(self):
        startup = (PREVIEW / "RecoveryStartup.cs").read_text(encoding="utf-8")
        self.assertIn("RetainedPrior=StartupRecoveryMarkers.UnresolvedPrior(studio,protection,handedOff,reviewed,now.UtcTicks,null)", startup)
        self.assertIn("if(RetainedPrior is >0) Boundary=now;", startup)
        self.assertIn("StartupRecoveryMarkers.CanClearStaleProtection(handedOff,RetainedPrior)", startup)
        self.assertIn("StartupRecoveryMarkers.GracefulEndValue(session,Read(name),Read(\"Reviewed\"),RetainedPrior,Requested)", startup)
        self.assertIn("if(value is { } retained) Store(name,retained);", startup)
        self.assertIn("StartupRecoveryMarkers.TryArm(stamp,value=>Store(name,value),()=>Read(name))", startup)
        self.assertIn("StartupRecoveryMarkers.TryAcknowledge(time.UtcTicks,()=>Read(\"Reviewed\"),value=>Store(\"Reviewed\",value))", startup)
        begin = startup.split("internal static bool Begin", 1)[1]
        self.assertLess(begin.index("RetainedPrior=StartupRecoveryMarkers.UnresolvedPrior"), begin.index("RecoveryEvent.Recent()"))
        self.assertLess(begin.index("RetainedPrior=StartupRecoveryMarkers.UnresolvedPrior"), begin.index('Store("Protection",0)'))
        self.assertIn("if(RetainedPrior is null)", begin)
        self.assertLess(begin.index("MarkerTrackingUnavailable=true;"), begin.index("RecoveryEvent.Recent()"))
        ack = startup.split("internal static bool Acknowledge", 1)[1].split("internal static bool Begin", 1)[0]
        self.assertIn("))) return false;", ack)
        self.assertLess(ack.index("return false;"), ack.index("Requested=false;"))
        self.assertIn("RetainedPrior=0;", ack)
        arm = startup.split("internal static void Arm", 1)[1].split("internal static void End", 1)[0]
        self.assertIn("if(MarkerTrackingUnavailable) return;", arm)
        self.assertIn("if(session==0) MarkerTrackingUnavailable=true;", arm)
        self.assertIn("if(worker)", arm)
        self.assertIn("Store(name,session);", arm)
        end = startup.split("internal static void End", 1)[1].split("internal static bool Acknowledge", 1)[0]
        self.assertIn('if(session!=0 && Read(name)==session) Store(name,0);', end)
        protection=(PREVIEW / "StudioCapture.Protection.cs").read_text(encoding="utf-8")
        self.assertIn("if (RecoveryStartup.Requested || RecoveryStartup.MarkerTrackingUnavailable) _ = OfferRecoveryAsync(_windowToken);", protection)

    def test_no_dialog_teardown_acknowledgement_or_tracking_failure_offer(self):
        user = (PREVIEW / "StudioCapture.Insights.cs").read_text(encoding="utf-8")
        offer = user.split("private async Task OfferRecoveryAsync", 1)[1].split(
            "private async Task HibernateAsync", 1
        )[0]
        self.assertIn("if(RecoveryStartup.MarkerTrackingUnavailable)", offer)
        self.assertIn("dialog.CloseButtonClick+=", offer)
        self.assertIn("StartupRecoveryMarkers.ExplicitDecision(MayReviewDesktopReport", offer)
        self.assertIn("token.IsCancellationRequested", offer)
        self.assertIn("ReferenceEquals(root,XamlRoot) && token==_windowToken", offer)
        self.assertIn("bool review=decision==ContentDialogResult.Primary,skip=skipped && decision==ContentDialogResult.None;", offer)
        self.assertLess(offer.index("StartupRecoveryMarkers.ExplicitDecision"), offer.index("RecoveryStartup.Acknowledge()"))
        self.assertIn("if(!RecoveryStartup.Acknowledge())", offer)

    def test_primary_acknowledges_only_after_exact_owned_review_entry(self):
        user=(PREVIEW / "StudioCapture.Insights.cs").read_text(encoding="utf-8")
        offer=user.split("private async Task OfferRecoveryAsync",1)[1].split("private async Task HibernateAsync",1)[0]
        self.assertIn("entry=await ShowReviewWindowAsync(candidate.Id,candidate.Digest,token,candidate);",offer)
        self.assertIn("StartupRecoveryMarkers.CanAcknowledgeDecision(current,token.IsCancellationRequested,review,skip,entry!=null)",offer)
        self.assertIn("entry.View.IsExactStartupEntry(candidate,token)",offer)
        self.assertIn("entry!=null && CurrentReviewWindow(entry,token) && ReferenceEquals(root,XamlRoot)",offer)
        self.assertLess(offer.index("entry=await ShowReviewWindowAsync"),offer.index("StartupRecoveryMarkers.CanAcknowledgeDecision"))
        self.assertLess(offer.index("StartupRecoveryMarkers.CanAcknowledgeDecision"),offer.index("RecoveryStartup.Acknowledge()"))
        self.assertIn("if(entry!=null) entry.StartupAcknowledged=true;",offer)
        pages=(PREVIEW / "StudioCapture.Pages.cs").read_text(encoding="utf-8")
        show=pages.split("private async Task<ReviewWindowEntry?> ShowReviewWindowAsync",1)[1].split("private async void ShowSavedTabs",1)[0]
        self.assertIn("window.Activate();",show)
        self.assertIn("await view.EnterAsync(_culture,_profile,id,digest,token,startup)",show)
        self.assertIn("!entered || !CurrentReviewWindow(entry,token)",show)
        self.assertIn("CloseOwnedReview(entry)",show)
        self.assertIn("startup is null || entry.StartupAcknowledged",show)
        self.assertIn("startup!=null && token!=_windowToken",show)
        owner=pages.split("private bool OwnReviewWindow",1)[1].split("private bool CurrentReviewWindow",1)[0]
        self.assertIn("ReferenceEquals(_reviewWindow,entry.Window) && ReferenceEquals(_review,entry.View)",owner)
        current=pages.split("private bool CurrentReviewWindow",1)[1].split("private void CloseOwnedReview",1)[0]
        self.assertIn("_visiblePage && _phase==Phase.Restoring && token==_windowToken && !token.IsCancellationRequested && OwnReviewWindow(entry)",current)
        close=pages.split("private void CloseOwnedReview",1)[1].split("private async Task<ReviewWindowEntry?>",1)[0]
        self.assertIn("if(OwnReviewWindow(entry)) entry.Window.Close();",close)
        self.assertNotIn("_reviewWindow?.Close()",close)
        self.assertLess(show.index("if(!OwnReviewWindow(entry)) return;"),show.index("_reviewWindow=null;"))
        restore=(PREVIEW / "StudioCaptureRestore.xaml.cs").read_text(encoding="utf-8")
        enter=restore.split("internal async Task<bool> EnterAsync",1)[1].split("internal void Leave",1)[0]
        self.assertIn("LocalCaptureStore.OpenProfile(profile).Read(id, digest)",enter)
        self.assertIn("!startup.Matches(saved)",enter)
        self.assertIn("_startupEntry=startup;",enter)
        self.assertLess(enter.index("RestoreStatus.Text = ChoosingStatus();"),enter.index("_startupEntry=startup;"))
        self.assertIn("ReferenceEquals(_startupEntry,candidate)",restore)
        self.assertIn("_startupEntry=null;",restore.split("internal void Leave",1)[1].split("internal bool HandleEscape",1)[0])

    def test_lsa_prefix_and_sid_read_are_bounded_and_owner_matched(self):
        source = (CORE / "CurrentUserLogonTime.cs").read_text(encoding="utf-8")
        self.assertIn("if(!ValidPrefixSize(size)) return null;", source)
        self.assertLess(source.index("if(!ValidPrefixSize(size)) return null;"),
                        source.index("Marshal.PtrToStructure<LogonPrefix>(buffer)"))
        self.assertIn("if(data.Size!=size) return null;", source)
        self.assertIn("data.LogonId.Equals(stats.AuthenticationId)", source)
        self.assertIn("data.Session==(uint)session", source)
        self.assertIn("sid!=0 && owner!=null && IsValidSid(sid)", source)
        self.assertIn("GetLengthSid(sid)", source)
        self.assertIn("length!=(uint)owner.BinaryLength", source)
        self.assertIn("length>SecurityIdentifier.MaxBinaryLength", source)
        self.assertIn("Marshal.Copy(sid,bytes,0,bytes.Length)", source)
        self.assertIn("owner.Equals(new SecurityIdentifier(bytes,0))", source)
        self.assertIn("CryptographicOperations.ZeroMemory(bytes)", source)
        self.assertNotIn("PtrToString", source)

    def test_current_user_interop_is_own_token_only_and_releases_buffer(self):
        source = (CORE / "CurrentUserLogonTime.cs").read_text(encoding="utf-8")
        self.assertIn("Process.GetCurrentProcess()", source)
        self.assertIn("OpenProcessToken(process.Handle,TokenQuery,out var token)", source)
        self.assertIn("NativeLayoutValid ? ReadWindows(started) : null", source)
        self.assertIn("used!=length || stats.TokenType!=1", source)
        self.assertIn("if(id.Low==0 && id.High==0)", source)
        self.assertIn("stats.AuthenticationId", source)
        self.assertIn("LsaGetLogonSessionData(ref id,out buffer)", source)
        self.assertIn("SameOwner(data.Sid,identity.User)", source)
        self.assertIn("LsaFreeReturnBuffer(buffer)", source)
        self.assertNotIn("LsaEnumerateLogonSessions", source)
        self.assertNotIn("WTSQueryUserToken", source)
        self.assertNotIn("AdjustTokenPrivileges", source)


if __name__ == "__main__":
    unittest.main()
