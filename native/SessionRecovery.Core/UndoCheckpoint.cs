namespace SessionRecovery.Core;

internal readonly record struct WorkspaceCheckpoint(CheckpointResult Result, string? UndoKey = null);

public sealed partial class LocalCaptureStore
{
    // The caller holds the checkpoint writer lease. Publish the key only after
    // both the exact capture read-back and the protected preferences write.
    internal static WorkspaceCheckpoint SaveUndoCheckpoint(LocalCaptureStore store,
        DesktopPreferenceStore settings, DesktopPreferences prefs, IReadOnlyList<LocalCaptureTarget> targets,
        DateTimeOffset now, CancellationToken token)
    {
        if (!store.IsDesktopTest) return new(CheckpointResult.Blocked);
        var saved = store.Save(targets, now, token);
        if (store.Read(saved.Id, saved.SourceSha256) is null) return new(CheckpointResult.Unknown);
        string key = DesktopPreferences.Key(saved.Id, saved.SourceSha256);
        settings.Write(prefs.Edit(prefs.Theme, null, null) with { UndoKey = key });
        return new(CheckpointResult.Saved, key);
    }

    // A null result means the required pre-restore checkpoint could not be
    // verified. The existing approval and request journal still own dispatch.
    public static Task<WindowObservation?> ExecuteDesktopRestoreAsync(ApprovedRestorePlan plan,
        ApprovedRestorePlan.IApproval? approval, CancellationToken token) =>
        RestoreWithUndoAsync(DesktopPreferenceStore.ForCurrentUser().Read().Protection.BeforeRestore,
            cancel => ProtectWorkspaceCoreAsync(true, cancel),
            cancel => plan.ExecuteAndObserveAsync(approval, cancel),
            (observation, key) => SaveOutcome(plan.SnapshotIdForReview, observation, key), token);

    internal static async Task<WindowObservation?> RestoreWithUndoAsync(bool required,
        Func<CancellationToken, Task<WorkspaceCheckpoint>> prepare,
        Func<CancellationToken, Task<WindowObservation>> execute,
        Action<WindowObservation, string?> record, CancellationToken token)
    {
        string? undo = null;
        if (required)
        {
            var checkpoint = await prepare(token).ConfigureAwait(false);
            if (checkpoint.Result != CheckpointResult.Saved || checkpoint.UndoKey is not { Length: 97 } key ||
                key[32] != '-' || !Guid.TryParseExact(key[..32], "N", out var id) || id == Guid.Empty ||
                !key[33..].All(char.IsAsciiHexDigit) || DesktopPreferences.Key(id, key[33..]) != key)
                return null;
            undo = key;
        }
        var evidence = await execute(token).ConfigureAwait(false);
        // Never read the global latest UndoKey after execution. Another
        // checkpoint or a setting change may have replaced that pointer.
        record(evidence, undo);
        return evidence;
    }
}
