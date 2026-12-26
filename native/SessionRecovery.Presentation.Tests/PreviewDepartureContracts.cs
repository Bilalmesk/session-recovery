using System.Globalization;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

internal static class PreviewDepartureContracts
{
    internal static void Run(Action<bool,string> check)
    {
        var on=new PreviewDepartureGuard(true);
        var off=new PreviewDepartureGuard(false);
        check(!on.NeedsConfirmation(true) && on.NeedsConfirmation(false) &&
            !off.NeedsConfirmation(false) && off.NeedsConfirmation(true),
            "preview draft dirty is a semantic change in either direction");
        check(on.Begin(true,"Snapshots") is null && off.Begin(false,"Dashboard") is null &&
            on.Begin(true,null) is null,"unchanged or toggled-back preview leaves without a prompt");
        // The prompt ticket belongs to a single page and the first destination.
        var first=on.Begin(false,"Snapshots")!;
        check(on.IsPrompting && first.Destination=="Snapshots" && on.Begin(false,"About") is null,
            "one outstanding prompt retains the first destination");
        int calls=0;
        bool Called(PreviewDepartureChoice choice,string? destination) { ++calls; return true; }
        check(!off.Resolve(first,PreviewDepartureChoice.Save,Called) && calls==0,
            "a stale ticket cannot drive another page");
        check(!on.Resolve(first,PreviewDepartureChoice.KeepEditing,Called) && calls==0 &&
            !on.IsPrompting && on.NeedsConfirmation(false) && on.TakeDestination() is null,
            "Keep editing cancels only the navigation, not the edited preview draft");
        check(!on.Resolve(first,PreviewDepartureChoice.Save,Called) && calls==0,
            "a dismissed prompt cannot be replayed to save");
        var reentrant=new PreviewDepartureGuard(false);
        var single=reentrant.Begin(true,"About")!;
        check(reentrant.Resolve(single,PreviewDepartureChoice.Discard,(choice,destination)=>{
            if(reentrant.Resolve(single,PreviewDepartureChoice.Save,Called) || calls!=0) return false;
            reentrant.Complete(destination);
            return true;
        }) && reentrant.TakeDestination()=="About" && calls==0,
            "decision is consumed before invoking the close callback, blocking a reentrant second save");
        var interrupted=new PreviewDepartureGuard(true);
        var interruptedRequest=interrupted.Begin(false,"Diagnostics")!;
        check(!interrupted.Resolve(interruptedRequest,PreviewDepartureChoice.Save,(choice,destination)=>{
            interrupted.Complete(destination,viewClosed:false);
            return false;
        }) && interrupted.CloseFailed && interrupted.TakeDestination() is null &&
            interrupted.Begin(false,"About") is null,
            "postcommit editor teardown failure closes the ticket without routing or writing again");
        var savedButRefreshFailed=new PreviewDepartureGuard(true);
        var savedRoute=savedButRefreshFailed.Begin(false,"Diagnostics")!;
        check(savedButRefreshFailed.Resolve(savedRoute,PreviewDepartureChoice.Save,(choice,dest)=>{
            savedButRefreshFailed.Complete(dest);
            return true;
        }) && savedButRefreshFailed.TakeDestination(navigationAllowed:false) is null &&
            savedButRefreshFailed.TakeDestination() is null,
            "postcommit refresh failure consumes the accepted route without navigating or replaying");
        var invalid=new PreviewDepartureGuard(false);
        var invalidRequest=invalid.Begin(true,"About")!;
        check(!invalid.Resolve(invalidRequest,(PreviewDepartureChoice)100,Called) && calls==0,
            "an unknown decision is non-authorizing");
        invalid.Complete("Unapproved route");
        check(invalid.TakeDestination() is null,
            "ordinary completion without a resolved prompt cannot invent a route");


        // Exercise the actual isolated revision store and writer lease at the
        // presentation guard's explicit accepted-save boundary. This test seam
        // never opens current-user data or launches a capture/restore/registry action.
        using var scratch=new ScratchCopies();
        var settings=new DesktopPreferenceStore(Path.Combine(scratch.DirectoryPath,"prefs"),
            plain=>plain.ToArray(), frame=>frame.ToArray());
        var captureRoot=Path.Combine(scratch.DirectoryPath,"captures");
        var writer=new FileCheckpointWriteLease(captureRoot);
        var initial=settings.Read().Edit(0,null,null);
        initial=initial with {Protection=initial.Protection with {Thumbnails=true}};
        settings.Write(initial);
        string firstFile=Directory.EnumerateFiles(Path.Combine(scratch.DirectoryPath,"prefs")).Single();
        byte[] initialBytes=File.ReadAllBytes(firstFile);
        var discard=on.Begin(false,"Workspaces")!;
        check(!on.Resolve(first,PreviewDepartureChoice.Save,Called) && calls==0 && on.IsPrompting,
            "an old response cannot consume a newer prompt on the same page");
        check(on.Resolve(discard,PreviewDepartureChoice.Discard,(choice,dest)=>{
            if(choice!=PreviewDepartureChoice.Discard) return false;
            on.Complete(dest); return true;
        }) && on.TakeDestination()=="Workspaces" && on.TakeDestination() is null &&
            settings.Read().Revision==1 && settings.Read().Protection.Thumbnails &&
            File.ReadAllBytes(firstFile).SequenceEqual(initialBytes),
            "Discard routes once and leaves saved revision and manual-preview bytes unchanged");

        var save=new PreviewDepartureGuard(true);
        string? accepted=null;
        int saves=0;
        bool Close(PreviewDepartureChoice choice,string? destination)
        {
            if(choice==PreviewDepartureChoice.Save)
            {
                try
                {
                    using var lease=writer.TryAcquire();
                    if(lease is null) return false;
                    settings.Write(initial.Edit(initial.Theme,null,null) with
                        {Protection=initial.Protection with {Thumbnails=false}});
                    ++saves;
                }
                catch(IOException) { return false; }
            }
            accepted=destination;
            save.Complete(destination);
            return true;
        }
        var blocked=save.Begin(false,"Diagnostics")!;
        using(var held=writer.TryAcquire()??throw new IOException("Fixture lease unavailable."))
        {
            check(!save.Resolve(blocked,PreviewDepartureChoice.Save,Close) &&
                save.NeedsConfirmation(false) && save.TakeDestination() is null &&
                settings.Read().Revision==1 && settings.Read().Protection.Thumbnails && saves==0,
                "a failed writer-lease save keeps the dirty page and never routes");
        }
        check(!save.Resolve(blocked,PreviewDepartureChoice.Save,Close) && saves==0,
            "failed ticket cannot be silently retried after writer becomes available");
        var retry=save.Begin(false,"Diagnostics")!;
        check(save.Resolve(retry,PreviewDepartureChoice.Save,Close) && accepted=="Diagnostics" &&
            save.TakeDestination()=="Diagnostics" && save.TakeDestination() is null &&
            settings.Read().Revision==2 && !settings.Read().Protection.Thumbnails && saves==1 &&
            File.ReadAllBytes(firstFile).SequenceEqual(initialBytes),
            "explicit successful save publishes one real preference revision then routes once");
        check(!save.Resolve(retry,PreviewDepartureChoice.Save,Close) && saves==1,
            "completed page cannot commit or navigate twice");

        var staleBaseline=settings.Read();
        var retired=new PreviewDepartureGuard(false);
        var stale=retired.Begin(true,"Snapshots")!;
        settings.Write(staleBaseline.Edit(1,null,null)); // another owner advanced revision
        bool StaleClose(PreviewDepartureChoice choice,string? destination)
        {
            try
            {
                using var lease=writer.TryAcquire()??throw new IOException();
                settings.Write(staleBaseline.Edit(staleBaseline.Theme,null,null) with
                    {Protection=staleBaseline.Protection with {Thumbnails=true}});
            }
            catch(IOException) { return false; }
            retired.Complete(destination);
            return true;
        }
        check(!retired.Resolve(stale,PreviewDepartureChoice.Save,StaleClose) &&
            retired.NeedsConfirmation(true) && retired.TakeDestination() is null &&
            settings.Read().Revision==3 && settings.Read().Theme==1 &&
            !settings.Read().Protection.Thumbnails,
            "stale revision save preserves newer preferences and does not detach or navigate");
        var closing=retired.Begin(true,null)!;
        retired.Complete(null); // real forced teardown, never a save decision
        check(!retired.Resolve(closing,PreviewDepartureChoice.Save,Called) && calls==0 &&
            retired.Begin(true,"About") is null && retired.TakeDestination() is null,
            "closing or retiring the page invalidates the in-flight prompt");

        var en=PreviewDepartureCopy.ForCulture(CultureInfo.GetCultureInfo("en-US"));
        var ar=PreviewDepartureCopy.ForCulture(CultureInfo.GetCultureInfo("ar-MA"));
        check(en.Hint.Contains("Save before switching pages") && en.Body.Contains("all protection edits") &&
            en.Body.Contains("does not delete") && en.Body.Contains("immediate") &&
            en.Save=="Save changes" && en.Discard=="Discard changes" && en.Keep=="Keep editing",
            "English explicitly describes all-draft save, nondeletion, immediate actions and choices");
        check(ar.Hint.Contains("احفظ قبل تبديل الصفحات") && ar.Body.Contains("جميع تعديلات الحماية") &&
            ar.Body.Contains("لا يحذفها") && ar.Body.Contains("الفورية") &&
            ar.Save=="حفظ التغييرات" && ar.Discard=="تجاهل التغييرات" && ar.Keep=="متابعة التحرير",
            "Arabic carries the same save-before-switch and explicit decision semantics");
    }
}
