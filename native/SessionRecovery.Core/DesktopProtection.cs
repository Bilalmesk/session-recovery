namespace SessionRecovery.Core;

public sealed record DesktopProtection
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DesktopTuning? Tuning { get; init; }
    public bool ProtectAfterExit { get; init; }
    public bool AutomaticUpdates { get; init; }
    public bool CloseToTray { get; init; }
    public string BackupFolder { get; init; } = "";
    public bool Layout { get; init; } = true;
    public bool Media { get; init; }
    public bool SiteOnly { get; init; }
    public bool Documents { get; init; }
    public bool Unsaved { get; init; } = true;
    public bool DeduplicateTabs { get; init; } = true;
    public int Browser { get; init; }
    public string[] BlockedSites { get; init; } = [];
    public bool Enabled { get; init; }
    public bool HibernateGuard { get; init; }
    public bool Changes { get; init; } = true;
    public bool Tray { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool VirtualDesktops { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Compress { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Thumbnails { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PauseIdle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PauseFullscreen { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CaptureHotkey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool NotifySaved { get; init; }
    public bool ReviewEverySignIn { get; init; }
    public bool CrashPrompt { get; init; }
    public int MaxAgeHours { get; init; } = 24;
    public bool OfferLatest { get; init; } = true;
    public int Minutes { get; init; } = 3;
    public DateTimeOffset? PauseUntil { get; init; }
    public bool Archive { get; init; }
    public int Keep { get; init; } = 48;
    public bool BeforeRestore { get; init; }
    public bool Paused(DateTimeOffset now) => PauseUntil is { } until && until > now;
    internal bool Valid => BackupFolder is {Length:<=240} && (BackupFolder.Length==0 || LocalCapturePath.IsLocalSyntax(BackupFolder,LocalCaptureTargetKind.Folder)) && Tuning?.IsValid()!=false && Browser is >= 0 and <= 3 && (Browser != 3 || BlockedSites is {Length: 0}) &&
        BlockedSites is { Length: <= 64 } && BlockedSites.All(host => host is { Length: > 0 and <= 253 } &&
            BrowserProfiles.ValidRule(host)) &&
        MaxAgeHours is >=1 and <=8760 && Minutes is >=1 and <=240 && Keep is >=1 and <=1000 &&
        (PauseUntil is null || PauseUntil.Value.Offset == TimeSpan.Zero);
}

public sealed record ProtectionHealth(int Readable, int Unavailable, int Apps, int Folders,
    int Pins, DateTimeOffset? Latest, int Archived, bool CanRecord);

public sealed partial class LocalCaptureStore
{
    internal static HashSet<Guid> ArchivePlan(IEnumerable<LocalCaptureSummary> records, DesktopPreferences prefs,
        DateTimeOffset now)
    {
        var plan = new HashSet<Guid>();
        if (!prefs.Protection.Archive) return plan;
        var tuning=prefs.Protection.Tuning??new DesktopTuning();
        var hours = new HashSet<long>();
        var days = new HashSet<long>();
        int rank = 0;
        foreach (var row in records.OrderByDescending(row => row.CapturedAt))
        {
            if (row.Status != LocalCaptureStatus.Ready || row.SourceSha256 is null ||
                row.CapturedAt is not { } date || date > now) continue;
            var key = DesktopPreferences.Key(row.Id, row.SourceSha256);
            if (key == prefs.UndoKey || prefs.Items.ContainsKey(key)) continue;
            var age = now - date;
            bool hourly = age < TimeSpan.FromDays(tuning.HourlyDays) && hours.Add(date.UtcTicks / TimeSpan.TicksPerHour);
            bool daily = age < TimeSpan.FromDays(tuning.DailyDays) && days.Add(date.UtcTicks / TimeSpan.TicksPerDay);
            if (++rank > prefs.Protection.Keep && age >= TimeSpan.FromDays(tuning.KeepDays) && !hourly && !daily) plan.Add(row.Id);
        }
        return plan;
    }

    internal int ArchiveOlder(DesktopPreferences prefs, DateTimeOffset now, CancellationToken token)
    {
        if (!IsDesktopTest || !prefs.Protection.Archive) return 0;
        var records = List(token);
        var plan = ArchivePlan(records, prefs, now);
        if (plan.Count == 0) return 0;
        var archive = Path.Combine(root, "Archive");
        LocalCapturePath.CheckOrdinaryPath(archive, true);
        Directory.CreateDirectory(archive);
        LocalCapturePath.CheckOrdinaryPath(archive, false);
        int count = 0;
        foreach (var row in records.Where(r => plan.Contains(r.Id)))
        {
            token.ThrowIfCancellationRequested();
            if (ReadRecord(row.Id, row.SourceSha256) is not { Intent: WriterIntent.DesktopPeriodic }) continue;
            string destination = Path.Combine(archive, Name(row.Id));
            LocalCapturePath.CheckOrdinaryPath(destination, true);
            File.Move(Path.Combine(root, Name(row.Id)), destination, overwrite: false);
            count++;
        }
        return count;
    }

    public ProtectionHealth Health(CancellationToken token)
    {
        if (!IsDesktopTest) throw new NotSupportedException();
        var prefs = DesktopPreferenceStore.ForCurrentUser().Read();
        var records = List(token);
        var valid = records.Where(x => x.Status == LocalCaptureStatus.Ready).ToArray();
        var archive = Path.Combine(root, "Archive");
        LocalCapturePath.CheckOrdinaryPath(archive, true);
        int old = Directory.Exists(archive) ? Directory.EnumerateFiles(archive, "capture-*.srse").Count() : 0;
        return new(valid.Length, records.Count - valid.Length, valid.Sum(x => x.Apps), valid.Sum(x => x.Folders),
            prefs.Items.Values.Count(x => x.Pinned), valid.FirstOrDefault()?.CapturedAt, old,
            records.Count < MaxCaptures - ManualCaptureReserve && DesktopConditions.MayCapture(prefs.Protection.Tuning));
    }

    // Authorization must use the preference revision read while holding the same
    // writer lease used through discovery and checkpoint publication.
    internal static (CheckpointResult Result, IDisposable? Lease, DesktopPreferences? Preferences) BeginProtection(
        ICheckpointWriteLease writers, DesktopPreferenceStore settings, bool safety, bool hibernate,
        bool background, CancellationToken token)
    {
        var held = writers.TryAcquire(token);
        if (held is null) return (CheckpointResult.LeaseBusy, null, null);
        try
        {
            var prefs = settings.Read();
            var policy = prefs.Protection;
            var now = DateTimeOffset.UtcNow;
            // Background suspend notifications are automatic too, not explicit
            // Studio hibernate/restore commands. Never bypass a background opt-out.
            if (background && (safety || !policy.Enabled || !policy.ProtectAfterExit || policy.Paused(now)) ||
                (hibernate ? !policy.HibernateGuard : safety ? !policy.BeforeRestore : !policy.Enabled || policy.Paused(now)))
                return (CheckpointResult.Blocked, null, null);
            var permission = (CheckpointResult.None, held, prefs);
            held = null;
            return permission;
        }
        finally { held?.Dispose(); }
    }

    public static async Task<CheckpointResult> ProtectWorkspaceAsync(bool safety, CancellationToken token,
        bool hibernate = false, bool background = false)
    {
        var store = OpenProfile(CaptureDataProfile.DesktopTest);
        var settings = DesktopPreferenceStore.ForCurrentUser();
        var permission = BeginProtection(store.CreateCheckpointWriteLease(), settings, safety, hibernate, background, token);
        using var held = permission.Lease;
        if (permission.Preferences is not { } prefs) return permission.Result;
        var policy = prefs.Protection;
        var now = DateTimeOffset.UtcNow;
        if (!DesktopConditions.MayCapture(prefs.Protection.Tuning))
            return CheckpointResult.Blocked;
        var service = safety || hibernate ? LocalCaptureService.OpenProfile(CaptureDataProfile.DesktopTest) : LocalCaptureService.OpenForProtection();
        var current = await service.DiscoverAsync(token).ConfigureAwait(false);
        if (current.Targets.Count == 0) return CheckpointResult.Unchanged;
        if (!current.Targets.All(LocalCapturePath.VerifyLocalTarget) || !DesktopConditions.MayCapture(prefs.Protection.Tuning))
            return CheckpointResult.Blocked;
        if (hibernate)
        {
            var checkpoint = store.Save(current.Targets,now,token);
            if (store.Read(checkpoint.Id,checkpoint.SourceSha256) == null) return CheckpointResult.Unknown;
            string key = DesktopPreferences.Key(checkpoint.Id,checkpoint.SourceSha256);
            var next = prefs.Edit(prefs.Theme,key,new DesktopAnnotation(true,"","Hibernate checkpoint"));
            var automatic = new[]{key}.Concat(prefs.SleepKeys).Distinct().ToArray();
            foreach (var previous in automatic.Skip(policy.Tuning?.SleepCount??3))
                if (next.Items.GetValueOrDefault(previous) == new DesktopAnnotation(true,"","Hibernate checkpoint"))
                    next.Items.Remove(previous);
            settings.Write(next with {SleepKeys=automatic.Take(policy.Tuning?.SleepCount??3).ToArray()});
            return CheckpointResult.Saved;
        }
        if (safety)
        {
            var saved = store.Save(current.Targets, now, token);
            if (store.Read(saved.Id, saved.SourceSha256) is null) return CheckpointResult.Unknown;
            settings.Write(prefs.Edit(prefs.Theme, null, null) with {
                UndoKey = DesktopPreferences.Key(saved.Id, saved.SourceSha256) });
            return CheckpointResult.Saved;
        }
        // A pause or updated exclusion while reading tabs invalidates this scan.
        if(settings.Read().Revision != prefs.Revision || policy.Paused(DateTimeOffset.UtcNow))
            return CheckpointResult.Blocked;
        // A periodic checkpoint is also proof of freshness when the desktop is unchanged.
        store.ArchiveOlder(prefs, now, token);
        return store.SaveDesktopCheckpoint(current.Targets, now, token);
    }
}
