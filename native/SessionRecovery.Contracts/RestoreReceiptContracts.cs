using SessionRecovery.Core;

internal static class RestoreReceiptContracts
{
    internal static void Run(Action<bool, string> check)
    {
        string captured = new('a', 64);
        string checkpoint = new('b', 64);
        Guid attempt = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var app = new ReceiptSelection(0, RestoreReceiptScope.App);
        var folder = new ReceiptSelection(0, RestoreReceiptScope.Folder);
        var tab = new ReceiptSelection(0, RestoreReceiptScope.BrowserTab);
        var plan = new RestoreReceiptPlan(attempt, captured, checkpoint, [app, folder, tab]);
        ReceiptEvidence Proof(ReceiptSelection item, RestoreReceiptPhase step) => new(attempt, item, step);
        ReceiptEvidence claim = Proof(app, RestoreReceiptPhase.Claimed);
        ReceiptEvidence ack = Proof(app, RestoreReceiptPhase.LaunchAcknowledged);
        ReceiptEvidence effect = Proof(app, RestoreReceiptPhase.EffectVerified);
        check(plan.IsBoundTo(plan.ReviewId, captured, checkpoint) && !plan.IsBoundTo(plan.ReviewId, checkpoint, captured),
            "receipt approval binding requires exact capture and pre-restore checkpoint");
        check(plan.ReviewId != new RestoreReceiptPlan(attempt, captured, checkpoint, [folder, app, tab]).ReviewId &&
            plan.ReviewId != new RestoreReceiptPlan(Guid.NewGuid(), captured, checkpoint, [app, folder, tab]).ReviewId,
            "receipt binding pins reviewed order, scopes and attempt");
        var preClaim = plan.Reconcile([], captured, checkpoint);
        check(preClaim.Valid && preClaim.Items.All(x => x.Outcome == RestoreReceiptOutcome.NotStarted) &&
            preClaim.FreshReviewOnly.SequenceEqual([app, folder, tab]) && !preClaim.MayReviewUndo,
            "interrupted before claim remains not started; exact pending targets require a fresh review");
        var midClaim = plan.Reconcile([claim], captured, checkpoint);
        check(midClaim.Valid && midClaim.Items[0].Outcome == RestoreReceiptOutcome.Unknown &&
            midClaim.FreshReviewOnly.SequenceEqual([folder, tab]) && !midClaim.MayReviewUndo,
            "interrupted claimed app is unknown and excluded from resumed review regardless of launch timing");
        var requested = plan.Reconcile([claim, ack], captured, checkpoint);
        check(requested.Items[0].Outcome == RestoreReceiptOutcome.LaunchRequested &&
            !requested.FreshReviewOnly.Contains(app) && !requested.MayReviewUndo,
            "request is not a verified window or a second launch permission");
        var verified = plan.Reconcile([claim, ack, effect], null, checkpoint);
        check(verified.Items[0].Outcome == RestoreReceiptOutcome.Verified && verified.FreshReviewOnly.Count == 0 &&
            verified.MayReviewUndo, "verified effect and unchanged checkpoint permit a distinct review of undo");
        check(!plan.Reconcile([claim, ack, effect], captured, captured).MayReviewUndo &&
            plan.Reconcile([], captured, null).FreshReviewOnly.Count == 0,
            "missing or changed pre-restore checkpoint forbids undo and pending admission");
        foreach (var evidence in new ReceiptEvidence[][] { [ack], [claim, claim], [claim, effect],
            [claim, ack, effect, ack], [claim with { Attempt = Guid.Empty }],
            [Proof(new ReceiptSelection(12, RestoreReceiptScope.App), RestoreReceiptPhase.Claimed)] })
        {
            var invalid = plan.Reconcile(evidence, captured, checkpoint);
            check(!invalid.Valid && invalid.Items.All(x => x.Outcome == RestoreReceiptOutcome.Unknown) &&
                invalid.FreshReviewOnly.Count == 0 && !invalid.MayReviewUndo, "malformed receipt fails closed");
        }
    }
}
