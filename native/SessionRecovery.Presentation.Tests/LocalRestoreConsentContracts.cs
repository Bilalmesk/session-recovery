using SessionRecovery.Core;
using SessionRecovery.Presentation;

internal static class LocalRestoreConsentContracts
{
    internal static void Run(Action<bool, string> check)
    {
        RestoreIssueTextContracts.Run(check);
        var state = new LocalRestoreConsent();
        check(state.RequestReview([]) is null && state.RequestReview([2, 2]) is null &&
              state.RequestReview(Enumerable.Range(0, LocalRestoreConsent.MaxItems + 1)) is null &&
              state.Stage == LocalRestoreStage.Choosing, "restore starts unselected; empty, duplicate and excessive scopes are refused");
        int abandoned = state.RequestReview([2, 7])!.Value;
        state.Clear(); // Back, Escape, pane navigation or closing.
        int current = state.RequestReview([2, 7])!.Value;
        check(!state.Present(abandoned, "old", [2, 7]) &&
              !state.Present(current, "old", [7, 2]) &&
              !state.Present(current, "old", [2]) &&
              state.Stage == LocalRestoreStage.Reviewing, "cancelled, reordered or reduced review cannot arm execution");
        check(state.Present(current, "exact", [2, 7]) &&
              !state.BeginOpen(current, "exact", exactLocationsConfirmed: false) &&
              !state.BeginOpen(abandoned, "exact", exactLocationsConfirmed: true) &&
              !state.BeginOpen(current, "different", exactLocationsConfirmed: true),
              "review is not consent; only an explicit checked, exact review can open anything");
        var openCount = 0;
        Parallel.For(0, 40, _ =>
        {
            if (state.BeginOpen(current, "exact", exactLocationsConfirmed: true)) Interlocked.Increment(ref openCount);
        });
        check(openCount == 1 && state.Stage == LocalRestoreStage.Opening && !state.Finish(abandoned),
            "even racing open events take the exact approval once; stale callbacks cannot display success");
        check(state.Finish(current) && !state.Finish(current) &&
              !state.BeginOpen(current, "exact", exactLocationsConfirmed: true),
              "completed requests cannot be submitted again");
        int pending;
        state.Clear();
        pending = state.RequestReview([2])!.Value;
        check(state.Present(pending, "next", [2]), "new selection can still be reviewed after returning");
        state.Clear();
        check(!state.BeginOpen(pending, "next", exactLocationsConfirmed: true),
            "leaving after explicit review invalidates the old visible approval");
        int next = state.RequestReview([7])!.Value;
        check(state.Present(next, "next", [7]) &&
              state.BeginOpen(next, "next", exactLocationsConfirmed: true), "fresh exact review opens once");
        state.Clear();
        check(!state.Finish(next) && state.Stage == LocalRestoreStage.Choosing,
            "leaving during a request prevents old results from mutating the next view");

        ApprovedRestoreTarget[] scope = [new(2, ApprovedRestoreKind.Application, @"C:\synthetic\app.exe"),
            new(7, ApprovedRestoreKind.Folder, @"C:\synthetic\folder")];
        Dictionary<int, PriorRestoreOutcome> outcomes = new() { [2] = PriorRestoreOutcome.NotRequested };
        check(!LocalRestoreConsent.MayOpen(scope, outcomes), "missing receipt never implies a safe launch");
        outcomes[7] = PriorRestoreOutcome.Unknown;
        check(!LocalRestoreConsent.MayOpen(scope, outcomes), "uncertain receipt disables confirmation");
        outcomes[7] = PriorRestoreOutcome.RequestAcknowledged;
        check(!LocalRestoreConsent.MayOpen(scope, outcomes), "acknowledged request disables replay");
        outcomes[7] = PriorRestoreOutcome.NotRequested;
        check(LocalRestoreConsent.MayOpen(scope, outcomes), "only explicit all-not-requested evidence permits confirmation");
    }
}
