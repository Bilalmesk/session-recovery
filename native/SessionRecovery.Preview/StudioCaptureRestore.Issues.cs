using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCaptureRestore
{
    private void ExplainBlockedItems(int[] selected,IReadOnlyDictionary<int,RestoreIssue> issues)
    {
        // Never change the scope of a review ticket. Drop it before suggesting a new selection.
        ReturnToChoices("");
        var rows=RestoreChoices.Items.OfType<LocalRestoreRow>().Select(row=>row with
        {
            Problem=issues.TryGetValue(row.Index,out var issue)?issue switch
            {
                RestoreIssue.Missing=>"Missing [R11] · Reopen the app or folder and save a new snapshot.",
                RestoreIssue.Access=>"Access denied [R12] · Open this app from Start or check folder access.",
                RestoreIssue.Busy=>"In use [R13] · Wait for the app or its updater to finish, then retry.",
                RestoreIssue.Duplicate=>"Duplicate [R14] · The same target is already selected.",
                RestoreIssue.Large=>"Unsupported size [R15] · Choose a nonempty application up to 512 MiB.",
                RestoreIssue.Linked=>"Linked or unavailable [R16] · Use a direct, locally available location.",
                _=>"Unsupported target [R17] · Open it manually and capture again."
            }:null
        }).ToArray();
        RestoreChoices.SelectedItems.Clear();
        RestoreChoices.ItemsSource=rows;
        var remaining=rows.Where(r=>selected.Contains(r.Index) && r.Problem==null).ToArray();
        foreach(var row in remaining) RestoreChoices.SelectedItems.Add(row);
        Present();
        RestoreStatus.Text=remaining.Length==0
            ?"Nothing opened. Check the reason beside each unavailable item. Select again to retry."
            :$"Nothing opened. {issues.Count} unavailable or duplicate. Review the {remaining.Length} remaining items to continue.";
        var first=rows.FirstOrDefault(row=>row.Problem!=null);
        if(first!=null) RestoreChoices.ScrollIntoView(first);
    }
}
