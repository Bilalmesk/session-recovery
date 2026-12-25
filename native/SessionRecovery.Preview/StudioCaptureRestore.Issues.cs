using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCaptureRestore
{
    private void ExplainBlockedItems(int[] selected,IReadOnlyDictionary<int,RestoreIssue> issues)
    {
        // Never change the scope of a review ticket. Drop it before suggesting a new selection.
        ReturnToChoices("");
        var rows=_choiceRows.Select(row=>row with
        {
            Problem=issues.TryGetValue(row.Index,out var issue)?NativeLanguage.RestoreIssueText(_culture,issue):null
        }).ToArray();
        RestoreChoices.ItemsSource=null;
        RestoreChoices.ItemsSource=rows;
        var remaining=rows.Where(r=>selected.Contains(r.Index) && r.Problem==null).ToArray();
        foreach(var row in remaining) RestoreChoices.SelectedItems.Add(row);
        Present();
        var first=rows.First(row=>row.Problem!=null);
        RestoreStatus.Text=NativeLanguage.BlockedRestoreStatus(_culture,first.Index+1,first.Problem!,remaining.Length);
    }
}
