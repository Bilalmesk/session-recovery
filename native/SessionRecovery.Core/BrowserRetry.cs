namespace SessionRecovery.Core;

public sealed partial class LocalCaptureService
{
    public static string DesktopSnapshotsFolder()
    {
        var folder=CaptureProfilePaths.ForCurrentWindowsUser(CaptureDataProfile.DesktopTest).Captures;
        if(!LocalCapturePath.VerifyLocalTarget(new(LocalCaptureTargetKind.Folder,folder))) throw new IOException();
        return folder;
    }

    public Task<LocalCaptureDraft> RetryBrowserTabsAsync(LocalCaptureDraft draft,int[] selection,CancellationToken token)
    {
        if(!ReferenceEquals(draft.Owner,this) || preferences==null || !store.IsDesktopTest)
            throw new InvalidOperationException();
        return Task.Run(() =>
        {
            var rules=preferences();
            var policy=rules.Protection;
            var targets=draft.Targets.ToArray();
            for(int i=0;i<targets.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                var target=targets[i];
                if(!selection.Contains(i) || target.Context is not {Browser:1 or 2,Resources.Length:0} original ||
                    original.Browser!=policy.Browser || rules.Excludes(target) ||
                    !BrowserProfiles.Supported(target.Path) || !verify(target)) continue;
                var live=OperatingSystem.IsWindows()?NativeBrowserTabs.Read(target.Path,policy.BlockedSites,policy.DeduplicateTabs,token):"";
                var tabs=live.Length>0?live:BrowserProfiles.Collect(target.Path,policy.BlockedSites,policy.DeduplicateTabs,
                    BrowserProfiles.Sessions(target.Path,retrySince:draft.InspectedUtc),BrowserProfiles.ReadBounded);
                tabs=BrowserProfiles.ApplyPrivacy(tabs,policy);
                if(tabs.Length==0) continue;
                var details=original with {Resources=tabs, KeepDuplicates=!policy.DeduplicateTabs};
                if(details.Valid(target.Path) && details.Allowed(rules,target.Path)) targets[i]=target with {Context=details};
            }
            return new LocalCaptureDraft(this,targets,draft.Limited,draft.Excluded) {InspectedUtc=draft.InspectedUtc};
        },token);
    }
}
