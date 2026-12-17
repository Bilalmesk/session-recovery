using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static SessionRecovery.Core.SnapshotProjection;

namespace SessionRecovery.Core;

// Internal contract only. References are fixed fixture identifiers, not paths,
// URLs, executable arguments, or instructions understood by Windows.
internal enum DemoTarget { None, Editor, Terminal, Draft, Outline, Project, Archive, Browser, ProfileA, ProfileB, Atlas, Timetable }
internal enum DemoKind { App, Document, Folder, BrowserProfile, BrowserTab }
internal enum DemoPlanStatus { Ready, Unavailable, Changed, Untrusted, InvalidScope, NotAllowed }
internal enum DemoRunStatus { Completed, NotAccepted, ApprovalUsed, SourceChanged, Paused, Cancelled, Failed }
internal enum DemoOperation { Application, Document, Folder, CapturedBrowser, CapturedTab, NativeBrowser }

internal readonly record struct DemoSelection(DemoKind Kind, int Index, int Child = -1, int Tab = -1);
internal readonly record struct DemoStep(DemoOperation Operation, DemoTarget Target, DemoTarget Parent = DemoTarget.None);
internal readonly record struct DemoRun(DemoRunStatus Status, int Completed, int Attempted);
internal readonly record struct DemoReview(DemoPlanStatus Status, DryRestorePlan? Plan = null);

internal sealed class DryRestorePlan
{
    private readonly Func<CancellationToken, Task<bool>> sameSource;
    internal IReadOnlyList<DemoStep> Steps { get; }
    internal string ReviewId { get; }
    // Historical capture state is informational. It does not authorize
    // starting capture, clearing the marker, or disabling manual review.
    internal PauseState CaptureState { get; }

    internal DryRestorePlan(DemoStep[] steps, string id, PauseState pause, Func<CancellationToken, Task<bool>> validate)
    {
        Steps = Array.AsReadOnly((DemoStep[])steps.Clone());
        ReviewId = id;
        CaptureState = pause;
        sameSource = validate;
    }

    internal interface IApproval { }

    private sealed class Approval : IApproval
    {
        internal DryRestorePlan Plan { get; }
        private int used;
        internal Approval(DryRestorePlan plan) => Plan = plan;
        internal bool Consume() => Interlocked.Exchange(ref used, 1) == 0;
    }

    internal IApproval? Accept(string displayedReviewId) =>
        string.Equals(ReviewId, displayedReviewId, StringComparison.Ordinal) ? new Approval(this) : null;

    // The only consumer is the synthetic contract harness. There is no real
    // device/restore adapter. Never retry or advance after a failed step.
    internal async Task<DemoRun> SimulateAsync(IApproval? acceptance, Func<bool> simulationPaused,
        Func<DemoStep, CancellationToken, ValueTask<bool>> recorder, CancellationToken token = default)
    {
        int complete = 0, attempted = 0;
        DemoRun Finish(DemoRunStatus status) => new(status, complete, attempted);
        if (acceptance is not Approval approval || !ReferenceEquals(approval.Plan, this))
            return Finish(DemoRunStatus.NotAccepted);
        if (!approval.Consume()) return Finish(DemoRunStatus.ApprovalUsed);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!await sameSource(token).ConfigureAwait(false)) return Finish(DemoRunStatus.SourceChanged);
            foreach (var step in Steps)
            {
                token.ThrowIfCancellationRequested();
                if (simulationPaused()) return Finish(DemoRunStatus.Paused);
                attempted++;
                if (!await recorder(step, token).ConfigureAwait(false)) return Finish(DemoRunStatus.Failed);
                complete++; // Completed is truthful even if cancelled immediately afterwards.
            }
            token.ThrowIfCancellationRequested();
            return Finish(DemoRunStatus.Completed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return Finish(DemoRunStatus.Cancelled); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return Finish(DemoRunStatus.Failed); } // Do not retain exception text or private values.
    }
}

internal static class DryRestorePlanner
{
    private const string FixtureMarker = "restore-dry-run-v1";
    private const int MaxSelections = 256;

    // This is called only with test-created roots. No trusted-root discovery,
    // target filesystem probes, environment, registry or browser interaction.
    internal static Task<DemoReview> ReviewAsync(string syntheticHome, SnapshotSummary selected,
        Guid installationId, DateTimeOffset now, PreviewOptions options, CapturePause capturePause,
        IReadOnlyList<DemoSelection> scope, CancellationToken token = default)
    {
        if (scope.Count is <= 0 or > MaxSelections || !Enum.IsDefined(options.TabMode) ||
            options.ForceRunningApps || options.LaunchOrder.Count > MaxSelections ||
            selected.FileName.IndexOfAny(['/', '\\', ':']) >= 0 || selected.FileName is "." or "..")
            return Task.FromResult(new DemoReview(DemoPlanStatus.InvalidScope));
        var requested = scope.Take(MaxSelections + 1).ToArray();
        var launchOrder = options.LaunchOrder.Take(MaxSelections + 1).ToArray();
        if (requested.Length is <= 0 or > MaxSelections || launchOrder.Length > MaxSelections)
            return Task.FromResult(new DemoReview(DemoPlanStatus.InvalidScope));
        var requestOptions = options with { LaunchOrder = Array.AsReadOnly(launchOrder) };
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!selected.IsReadable || selected.StoredSha256.Length != 64 || installationId == Guid.Empty)
                return new DemoReview(DemoPlanStatus.Unavailable);
            if (selected.Status != SnapshotStatus.Verified || selected.RequiresConfirmation)
                return new DemoReview(DemoPlanStatus.Untrusted);
            var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(syntheticHome));
            if (!RealDirectory(home)) return new DemoReview(DemoPlanStatus.Unavailable);
            string path = Path.Combine(home, selected.FileName);

            var reader = new SnapshotReader();
            var review = new DemoReview(DemoPlanStatus.Unavailable);
            Task<bool> Unchanged(CancellationToken currentToken) => Task.Run(() =>
            {
                currentToken.ThrowIfCancellationRequested();
                if (!RealDirectory(home)) return false;
                var current = reader.Read(path, installationId, now, currentToken);
                return current.Status == SnapshotStatus.Verified && !current.RequiresConfirmation &&
                    current.StoredSha256 == selected.StoredSha256;
            }, currentToken);

            var row = reader.Read(path, installationId, now, token, (evidence, source) =>
            {
                if (evidence.StoredSha256 != selected.StoredSha256) return;
                var format = Get(Get(source, "provenance"), "format");
                if (evidence.Status != SnapshotStatus.Verified || evidence.RequiresConfirmation ||
                    format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out int v) || v != 1 ||
                    Text(Get(source, "syntheticFixture")) != FixtureMarker)
                {
                    review = new DemoReview(DemoPlanStatus.Untrusted);
                    return;
                }
                review = Project(source, selected.StoredSha256, requestOptions, requested, capturePause.State, Unchanged, token);
            });
            token.ThrowIfCancellationRequested();
            return row.StoredSha256.Length > 0 && row.StoredSha256 != selected.StoredSha256
                ? new DemoReview(DemoPlanStatus.Changed) : review;
        }, token);
    }

    private static DemoReview Project(JsonElement source, string fingerprint, PreviewOptions options,
        DemoSelection[] requested, PauseState pause, Func<CancellationToken, Task<bool>> validate, CancellationToken token)
    {
        var desired = requested.ToHashSet();
        if (desired.Count != requested.Length) return new(DemoPlanStatus.InvalidScope);
        var seen = new HashSet<DemoStep>();
        var steps = new List<DemoStep>();
        bool denied = false;
        void Add(DemoOperation op, DemoTarget item, DemoTarget parent = DemoTarget.None)
        {
            if (item == DemoTarget.None) { denied = true; return; }
            var action = new DemoStep(op, item, parent);
            if (seen.Add(action) || (op == DemoOperation.CapturedTab && !options.DeduplicateTabs))
                steps.Add(action);
        }

        // Reuse the existing display ordering and its approved option handling.
        var rows = RestorePreview.Project(source, options, confirmation: false, token).Targets;
        foreach (var preview in rows)
        {
            token.ThrowIfCancellationRequested();
            int i = preview.SourceIndex;
            switch (preview.Kind)
            {
                case TargetKind.App when desired.Remove(new(DemoKind.App, i)):
                    var app = At(Get(source, "apps"), i);
                    var appId = Resolve(DemoKind.App, AliasSafeProperty(app, "exe"));
                    Add(DemoOperation.Application, appId);
                    var documents = Get(app, "documents");
                    foreach (var pick in requested.Where(x => x.Kind == DemoKind.Document && x.Index == i)
                                 .OrderBy(x => x.Child))
                    {
                        token.ThrowIfCancellationRequested();
                        if ((uint)pick.Child < (uint)Length(documents) && pick.Tab == -1 && desired.Remove(pick))
                            Add(DemoOperation.Document, Resolve(DemoKind.Document, At(documents, pick.Child)), appId);
                    }
                    break;
                case TargetKind.Folder when desired.Remove(new(DemoKind.Folder, i)):
                    Add(DemoOperation.Folder, Resolve(DemoKind.Folder, At(Get(source, "explorer"), i)));
                    break;
                case TargetKind.Browser when desired.Any(x => x.Kind == DemoKind.BrowserProfile && x.Index == i):
                    var browser = At(Get(source, "browsers"), i);
                    var browserId = Resolve(DemoKind.BrowserProfile, AliasSafeProperty(browser, "exe"));
                    var profiles = Get(browser, "profiles");
                    foreach (var pick in requested.Where(x => x.Kind == DemoKind.BrowserProfile && x.Index == i)
                                 .OrderBy(x => x.Child))
                    {
                        token.ThrowIfCancellationRequested();
                        int j = pick.Child;
                        if ((uint)j >= (uint)Length(profiles) || pick.Tab != -1 || !desired.Remove(pick)) continue;
                        var profile = At(profiles, j);
                        var id = Resolve(DemoKind.BrowserProfile, AliasSafeProperty(profile, "directory"));
                        if (browserId != DemoTarget.Browser || id is not (DemoTarget.ProfileA or DemoTarget.ProfileB))
                        { denied = true; continue; }
                        if (options.TabMode == TabMode.Native)
                        {
                            Add(DemoOperation.NativeBrowser, id, browserId);
                            continue; // Named native profile must be the entire accepted scope.
                        }

                        // Smart uses accepted captured tabs, but this deliberately
                        // never silently reopens a wider native session.
                        var tabs = Get(profile, "tabs");
                        bool hasChosenTab = false;
                        foreach (var item in requested.Where(x => x.Kind == DemoKind.BrowserTab && x.Index == i && x.Child == j)
                                     .OrderBy(x => x.Tab))
                        {
                            token.ThrowIfCancellationRequested();
                            if ((uint)item.Tab >= (uint)Length(tabs) || !desired.Remove(item)) continue;
                            if (!hasChosenTab) Add(DemoOperation.CapturedBrowser, id, browserId);
                            Add(DemoOperation.CapturedTab, Resolve(DemoKind.BrowserTab,
                                AliasSafeProperty(At(tabs, item.Tab), "url")), id);
                            hasChosenTab = true;
                        }
                        if (!hasChosenTab) return new(DemoPlanStatus.InvalidScope);
                    }
                    break;
            }
        }

        if (denied) return new(DemoPlanStatus.NotAllowed);
        if (desired.Count != 0 || steps.Count == 0) return new(DemoPlanStatus.InvalidScope);
        // Bind acceptance to the exact selected indices, mode and immutable
        // execution order; even two sets collapsing to the same list differ.
        var review = new StringBuilder(fingerprint).Append('|').Append((int)options.TabMode)
            .Append('|').Append(options.DeduplicateTabs).Append('|').Append((int)pause);
        foreach (var item in requested.OrderBy(x => x.Kind).ThenBy(x => x.Index).ThenBy(x => x.Child).ThenBy(x => x.Tab))
            review.Append(CultureInfo.InvariantCulture, $"|{(int)item.Kind},{item.Index},{item.Child},{item.Tab}");
        foreach (var step in steps)
            review.Append(CultureInfo.InvariantCulture, $"|{(int)step.Operation},{(int)step.Target},{(int)step.Parent}");
        var idHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(review.ToString())));
        return new(DemoPlanStatus.Ready, new DryRestorePlan(steps.ToArray(), idHash, pause, validate));
    }

    private static JsonElement AliasSafeProperty(JsonElement obj, string field)
    {
        if (obj.ValueKind != JsonValueKind.Object) return default;
        RejectAliases(obj);
        return Get(obj, field);
    }

    private static int Length(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0;
    private static JsonElement At(JsonElement value, int index) => (uint)index < (uint)Length(value) ? value[index] : default;

    private static DemoTarget Resolve(DemoKind kind, JsonElement value) => (kind, Text(value)) switch
    {
        (DemoKind.App, "fixture://apps/editor") => DemoTarget.Editor,
        (DemoKind.App, "fixture://apps/terminal") => DemoTarget.Terminal,
        (DemoKind.Document, "fixture://docs/draft") => DemoTarget.Draft,
        (DemoKind.Document, "fixture://docs/outline") => DemoTarget.Outline,
        (DemoKind.Folder, "fixture://folders/project") => DemoTarget.Project,
        (DemoKind.Folder, "fixture://folders/archive") => DemoTarget.Archive,
        (DemoKind.BrowserProfile, "fixture://apps/browser") => DemoTarget.Browser,
        (DemoKind.BrowserProfile, "fixture://profiles/a") => DemoTarget.ProfileA,
        (DemoKind.BrowserProfile, "fixture://profiles/b") => DemoTarget.ProfileB,
        (DemoKind.BrowserTab, "fixture://tabs/atlas") => DemoTarget.Atlas,
        (DemoKind.BrowserTab, "fixture://tabs/timetable") => DemoTarget.Timetable,
        _ => DemoTarget.None
    };

    private static bool RealDirectory(string home)
    {
        try
        {
            return (File.GetAttributes(home) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
