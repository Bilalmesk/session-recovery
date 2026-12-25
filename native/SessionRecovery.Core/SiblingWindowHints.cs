namespace SessionRecovery.Core;

// Transient window identities only. Capture still emits one target per executable, never captions or counts.
internal sealed class SiblingWindowHints
{
    private readonly Dictionary<string,(uint Pid,List<nint> Windows)> groups = new(StringComparer.OrdinalIgnoreCase);

    internal void Track(LocalCaptureTarget target,nint window,uint pid,DesktopPreferences? preferences,
        Func<nint,uint,string,bool> pin)
    {
        if (preferences?.Protection.Unsaved==true && target.Kind==LocalCaptureTargetKind.Application &&
            !BrowserProfiles.Supported(target.Path) && !preferences.Excludes(target) && pin(window,pid,target.Path))
            groups.Add(target.Path,(pid,[window]));
    }
    internal void AddIfTracked(string image,nint window,uint pid)
    {
        // Same spelling across distinct editor instances is not proof of the same document or arguments.
        if (groups.TryGetValue(image,out var group) && group.Pid==pid) group.Windows.Add(window);
    }

    internal LocalCaptureTarget Apply(LocalCaptureTarget target,Func<nint,uint,string,bool> read,CancellationToken token)
    {
        if (target.Context is not {} context || !groups.TryGetValue(target.Path,out var group)) return target;
        foreach (var window in group.Windows)
        {
            token.ThrowIfCancellationRequested();
            if (read(window,group.Pid,target.Path)) return target with {Context=context with {Unsaved=true}};
        }
        return target;
    }

    internal void Complete(List<LocalCaptureTarget> targets,List<(int Index,nint Window,uint Pid)> thumbnails,
        Func<nint,uint,string,bool> read,Action<LocalCaptureTarget,nint,uint> attach,CancellationToken token)
    {
        for (int i=0;i<targets.Count;i++) targets[i]=Apply(targets[i],read,token);
        // Thumbnail weak-table keys are reference identities: attach only to the final reviewed target,
        // but always use the first reviewed window, never the window that supplied a later hint.
        foreach (var (index,window,pid) in thumbnails) attach(targets[index],window,pid);
    }

    internal static bool ReadVerified(string expectedImage,string? ownedImage,Func<bool> current,Func<bool> hasMarker)
        => string.Equals(expectedImage,ownedImage,StringComparison.OrdinalIgnoreCase) && current() && hasMarker() && current();

    // The existing reader provides at most 1023 UTF-16 code units. At the limit a trailing marker
    // may actually be in the middle of the real caption; decline that ambiguous observation.
    internal static bool CompleteMarker(string text) => text.Length is > 0 and < 1023 && WindowRecovery.HasMarker(text);
}
