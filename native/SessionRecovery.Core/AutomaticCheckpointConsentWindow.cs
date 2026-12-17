namespace SessionRecovery.Core;

/// <summary>The independently reviewed plan for one store. The digest binds exact scope and behavior.</summary>
internal readonly record struct AutomaticCheckpointConsentBinding(Guid StoreId, Guid PlanId, string? PlanSha256)
{
    internal bool IsWellFormed => StoreId != Guid.Empty && PlanId != Guid.Empty &&
        PlanSha256 is { Length: 64 } && PlanSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>
/// Checks the binding and UTC lifetime of a candidate window, not its authority.
/// This does not establish user consent, provenance, revocation, or clock trust.
/// </summary>
internal readonly record struct AutomaticCheckpointConsentWindow(
    AutomaticCheckpointConsentBinding Binding, DateTimeOffset IssuedAtUtc, DateTimeOffset ExpiresAtUtc)
{
    private static readonly TimeSpan MaximumSupportedLifetime = TimeSpan.FromHours(24);

    internal bool Matches(AutomaticCheckpointConsentBinding expected, DateTimeOffset nowUtc, TimeSpan maximumLifetime)
    {
        if (!Binding.IsWellFormed || Binding != expected ||
            maximumLifetime <= TimeSpan.Zero || maximumLifetime > MaximumSupportedLifetime ||
            !IsExplicitUtc(IssuedAtUtc) || !IsExplicitUtc(ExpiresAtUtc) || !IsExplicitUtc(nowUtc) ||
            ExpiresAtUtc <= IssuedAtUtc || ExpiresAtUtc - IssuedAtUtc > maximumLifetime)
            return false;

        return nowUtc >= IssuedAtUtc && nowUtc < ExpiresAtUtc;
    }

    private static bool IsExplicitUtc(DateTimeOffset value) => value != default && value.Offset == TimeSpan.Zero;
}
