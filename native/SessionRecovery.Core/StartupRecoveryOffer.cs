namespace SessionRecovery.Core;

/// <summary>Immutable startup selection boundary; never permission to restore.</summary>
public sealed class StartupRecoveryOffer
{
    private readonly DateTimeOffset started;
    private readonly DateTimeOffset? logon, interruption;
    private readonly TimeSpan age;

    private StartupRecoveryOffer(DateTimeOffset started,DateTimeOffset? logon,
        DateTimeOffset? interruption,TimeSpan age)
    {
        this.started=started;
        this.logon=logon;
        this.interruption=interruption;
        this.age=age;
    }

    public static StartupRecoveryOffer? Create(bool signIn,DateTimeOffset? verifiedLogon,
        DateTimeOffset? interruption,DateTimeOffset started,int maxAgeHours)
    {
        if(maxAgeHours is <1 or >8760 || interruption is { } boundary && boundary>started) return null;
        if(signIn && (verifiedLogon is not { } login || login<=DateTimeOffset.UnixEpoch || login>started)) return null;
        if(!signIn && interruption is null) return null;
        return new(started,signIn?verifiedLogon:null,interruption,TimeSpan.FromHours(maxAgeHours));
    }

    public StartupRecoveryCandidate? Select(IEnumerable<LocalCaptureSummary> rows) => Preflight(rows).Candidate;

    public StartupRecoveryPreflight Preflight(IEnumerable<LocalCaptureSummary> rows)
    {
        LocalCaptureSummary? best=null;
        bool incomplete=false;
        foreach(var row in rows)
        {
            if(row.Id==Guid.Empty || row.Status!=LocalCaptureStatus.Ready ||
                !ApprovedRestore.IsSha256(row.SourceSha256) || row.CapturedAt is not { } at)
            {
                incomplete=true;
                continue;
            }
            if(row.Imported || interruption is { } boundary && at>boundary) continue;
            bool eligible=logon is { } login ? SnapshotCatalog.IsBeforeLogon(at,login,started,age) :
                at<=started && started-at<=age;
            if(!eligible) continue;
            if(best is null || at>best.CapturedAt ||
                at==best.CapturedAt && row.Id.CompareTo(best.Id)<0) best=row;
        }
        return best is null ? new(null,!incomplete) : new(new(best.Id,best.SourceSha256!,best.CapturedAt!.Value),false);
    }
}

/// <summary>Only a complete empty preflight can acknowledge the absence of a previous workspace.</summary>
public readonly record struct StartupRecoveryPreflight(StartupRecoveryCandidate? Candidate,bool CanAcknowledgeEmpty);

/// <summary>One exact local capture selected for a review offer, not a launch plan.</summary>
public sealed class StartupRecoveryCandidate
{
    internal StartupRecoveryCandidate(Guid id,string digest,DateTimeOffset at)
    { Id=id; Digest=digest; CapturedAt=at; }

    public Guid Id { get; }
    public string Digest { get; }
    public DateTimeOffset CapturedAt { get; }

    public bool Matches(LocalCaptureSnapshot? saved) =>
        saved is { Imported:false } && saved.Id==Id && saved.CapturedAt==CapturedAt &&
        string.Equals(saved.SourceSha256,Digest,StringComparison.Ordinal);

    public bool IsAvailable(LocalCaptureStore store,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var saved=store.Read(Id,Digest);
            token.ThrowIfCancellationRequested();
            return Matches(saved);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }
}
