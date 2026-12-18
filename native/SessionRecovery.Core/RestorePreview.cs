using System.Globalization;
using System.Text.Json;
using static SessionRecovery.Core.SnapshotProjection;

namespace SessionRecovery.Core;

public enum TabMode { Smart, Captured, Native, None }
public enum PreviewStatus { Available, SourceChanged, SourceUnavailable }
public enum TargetKind { App, Folder, Browser, Workspace, Remote }

public sealed record PreviewOptions
{
    public bool RestoreBrowsers { get; init; } = true;
    public TabMode TabMode { get; init; } = TabMode.Smart;
    public bool ForceRunningApps { get; init; }
    public bool DeduplicateTabs { get; init; } = true;
    public bool RestoreWindowPositions { get; init; } = true;
    public bool RestoreVirtualDesktops { get; init; } = true;
    public bool SavePreRestoreSnapshot { get; init; } = true;
    public IReadOnlyList<string> LaunchOrder { get; init; } = [];
}

public readonly record struct WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>Display metadata only. SourceIndex belongs to its category in this exact snapshot.</summary>
public sealed class PreviewTarget
{
    public required TargetKind Kind { get; init; }
    public required int SourceIndex { get; init; }
    public required string Label { get; init; }
    public int UnsavedWindows { get; init; }
    public int ArgumentCount { get; init; }
    public int DocumentCount { get; init; }
    public int FolderCount { get; init; }
    public int ProfileCount { get; init; }
    public int TabCount { get; init; }
    public bool StartMinimized { get; init; }
    public bool HasMedia { get; init; }
    public bool HasVirtualDesktop { get; init; }
    public WindowPlacement? Placement { get; init; }
}

/// <summary>
/// Never an executable launch plan. Status describes only whether the reviewed
/// bytes are still available. No filesystem, running-process or URL resolution
/// is performed on targets. A future executor needs independent validation and
/// user review of exact targets and arguments before doing anything.
/// </summary>
public sealed class RestorePreview
{
    public PreviewStatus Status { get; }
    public bool RequiresConfirmation { get; }
    public IReadOnlyList<PreviewTarget> Targets { get; }
    public int MonitorCount { get; }
    public PreviewOptions Options { get; }
    internal SnapshotComparisonProjection? Comparison { get; }

    internal RestorePreview(PreviewStatus status, PreviewOptions options, bool confirmation = true,
        PreviewTarget[]? targets = null, int monitors = 0, SnapshotComparisonProjection? comparison = null)
    {
        Status = status;
        Options = options;
        RequiresConfirmation = confirmation;
        Targets = Array.AsReadOnly(targets ?? []);
        MonitorCount = monitors;
        Comparison = comparison;
    }

    internal static RestorePreview Project(JsonElement root, PreviewOptions options,
        bool confirmation, CancellationToken token, SnapshotComparisonProjection? comparison = null)
    {
        var priority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < options.LaunchOrder.Count; i++)
            if (!string.IsNullOrWhiteSpace(options.LaunchOrder[i]))
                priority.TryAdd(options.LaunchOrder[i], i);

        // Duplicated preferences may match the name and executable of the same
        // capture. Rank it once. Preserve original order for equal priority.
        var apps = new List<(int Rank, PreviewTarget Target)>();
        foreach (var (app, index) in Entries(Get(root, "apps")))
        {
            token.ThrowIfCancellationRequested();
            if (app.ValueKind != JsonValueKind.Object) continue;
            var appName = Text(Get(app, "name")) ?? "";
            var leaf = Leaf(Text(Get(app, "exe")));
            int rank = Math.Min(priority.GetValueOrDefault(appName, int.MaxValue),
                                priority.GetValueOrDefault(leaf, int.MaxValue));
            var minimized = Get(app, "startMinimized").ValueKind == JsonValueKind.True;
            apps.Add((rank, new PreviewTarget
            {
                Kind = TargetKind.App,
                SourceIndex = index,
                Label = string.IsNullOrWhiteSpace(appName) ? leaf : appName,
                UnsavedWindows = Math.Max(0, Number(app, "unsavedWindows") ?? 0),
                ArgumentCount = Count(Get(app, "args")),
                DocumentCount = Count(Get(app, "documents")),
                HasMedia = Get(app, "media").ValueKind == JsonValueKind.Object,
                StartMinimized = minimized,
                HasVirtualDesktop = options.RestoreVirtualDesktops &&
                    Guid.TryParse(Text(Get(app, "desktopId")), out var desktop) && desktop != Guid.Empty,
                Placement = options.RestoreWindowPositions && !minimized ? PlacementOf(Get(app, "restore")) : null
            }));
        }

        var rows = apps.OrderBy(pair => pair.Rank)
            .ThenByDescending(pair => pair.Rank == int.MaxValue && pair.Target.UnsavedWindows > 0)
            .Select(pair => pair.Target).ToList();
        foreach (var (folder, index) in Entries(Get(root, "explorer")))
        {
            token.ThrowIfCancellationRequested();
            if (Text(folder) is not { Length: > 0 } path || string.IsNullOrWhiteSpace(path)) continue;
            rows.Add(new PreviewTarget { Kind = TargetKind.Folder, SourceIndex = index, Label = Leaf(path) });
        }

        if (options.RestoreBrowsers && options.TabMode != TabMode.None)
        {
            foreach (var (browser, index) in Entries(Get(root, "browsers")))
            {
                token.ThrowIfCancellationRequested();
                if (browser.ValueKind != JsonValueKind.Object) continue;
                var profiles = Get(browser, "profiles");
                int tabs = 0;
                foreach (var (profile, _) in Entries(profiles))
                {
                    token.ThrowIfCancellationRequested();
                    tabs += Count(Get(profile, "tabs"));
                }
                rows.Add(new PreviewTarget
                {
                    Kind = TargetKind.Browser,
                    SourceIndex = index,
                    Label = Text(Get(browser, "name")) ?? "",
                    ProfileCount = Count(profiles),
                    TabCount = tabs
                });
            }
        }

        foreach (var (workspace, index) in Entries(Get(root, "devWorkspaces")))
        {
            token.ThrowIfCancellationRequested();
            if (workspace.ValueKind != JsonValueKind.Object) continue;
            var folders = Count(Get(workspace, "folders"));
            var tabs = Count(Get(workspace, "tabs"));
            if (tabs == 0 && string.Equals(Text(Get(workspace, "kind")), "terminal", StringComparison.OrdinalIgnoreCase))
                tabs = folders;
            rows.Add(new PreviewTarget
            {
                Kind = TargetKind.Workspace, SourceIndex = index,
                Label = Text(Get(workspace, "tool")) ?? "",
                TabCount = tabs, FolderCount = folders
            });
        }

        foreach (var (remote, index) in Entries(Get(root, "remote")))
        {
            token.ThrowIfCancellationRequested();
            if (remote.ValueKind != JsonValueKind.Object) continue;
            // Avoid displaying hostnames, session names or saved remote targets.
            rows.Add(new PreviewTarget
            {
                Kind = TargetKind.Remote, SourceIndex = index,
                Label = Text(Get(remote, "kind"))?.ToLowerInvariant() switch
                {
                    "rdp" => "RDP",
                    "putty" => "PuTTY",
                    _ => ""
                }
            });
        }

        return new RestorePreview(PreviewStatus.Available, options, confirmation, rows.ToArray(),
            Count(Get(root, "monitors")), comparison);
    }

    private static string Leaf(string? path)
    {
        var value = (path ?? "").TrimEnd('\\', '/');
        return value[(value.LastIndexOfAny(['\\', '/']) + 1)..];
    }

    private static IEnumerable<(JsonElement Value, int Index)> Entries(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var item in value.EnumerateArray()) yield return (item, i++);
        }
        else if (value.ValueKind is JsonValueKind.Object or JsonValueKind.String) yield return (value, 0);
    }

    private static int Count(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.GetArrayLength(),
        JsonValueKind.String or JsonValueKind.Object => 1,
        _ => 0
    };

    private static int? Number(JsonElement item, string key)
    {
        var value = Get(item, key);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n)) return n;
        return int.TryParse(Text(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : null;
    }

    private static WindowPlacement? PlacementOf(JsonElement obj)
    {
        if (Number(obj, "x") is not int x || Number(obj, "y") is not int y ||
            Number(obj, "width") is not int width || Number(obj, "height") is not int height ||
            width < 80 || height < 40) return null;
        return new WindowPlacement(x, y, width, height, Get(obj, "maximized").ValueKind == JsonValueKind.True);
    }
}

public sealed partial class SnapshotReader
{
    /// <summary>
    /// Project only the selected row, on demand. Never show changed data under
    /// an old selection, even if a replacement reused the same name and mtime.
    /// </summary>
    public Task<RestorePreview> ReadPreviewAsync(string snapshotDirectory, SnapshotSummary selected,
        PreviewOptions? options = null, Guid? installationId = null, DateTimeOffset? now = null,
        CancellationToken cancellationToken = default) =>
        ReadPreviewCoreAsync(snapshotDirectory, selected, false, options, installationId, now, cancellationToken);

    /// <summary>Prepare private comparison identities during one exact selected preview read.</summary>
    public Task<RestorePreview> ReadComparablePreviewAsync(string snapshotDirectory, SnapshotSummary selected,
        PreviewOptions? options = null, Guid? installationId = null, DateTimeOffset? now = null,
        CancellationToken cancellationToken = default) =>
        ReadPreviewCoreAsync(snapshotDirectory, selected, true, options, installationId, now, cancellationToken);

    private Task<RestorePreview> ReadPreviewCoreAsync(string snapshotDirectory, SnapshotSummary selected,
        bool includeComparison, PreviewOptions? options, Guid? installationId, DateTimeOffset? now,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotDirectory);
        ArgumentNullException.ThrowIfNull(selected);
        options ??= new PreviewOptions();
        if (!Enum.IsDefined(options.TabMode)) throw new ArgumentOutOfRangeException(nameof(options));
        var request = options with { LaunchOrder = Array.AsReadOnly(options.LaunchOrder.ToArray()) };
        var reference = now ?? DateTimeOffset.Now;
        string root = Path.GetFullPath(snapshotDirectory);
        return Task.Run(() =>
        {
            if (!selected.IsReadable || selected.StoredSha256.Length != 64 ||
                Path.GetFileName(selected.FileName) != selected.FileName)
                return new RestorePreview(PreviewStatus.SourceUnavailable, request);

            try
            {
                var attributes = File.GetAttributes(root);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return new RestorePreview(PreviewStatus.SourceUnavailable, request);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new RestorePreview(PreviewStatus.SourceUnavailable, request);
            }

            RestorePreview? projection = null;
            var current = Read(Path.Combine(root, selected.FileName), installationId, reference, cancellationToken,
                (row, json) =>
                {
                    if (row.StoredSha256 != selected.StoredSha256) return;
                    bool confirmation = selected.RequiresConfirmation || row.RequiresConfirmation;
                    SnapshotComparisonProjection? comparison = includeComparison && !confirmation &&
                        installationId is { } installation && row.TryGetComparableCaptureInstant(out var captured)
                        ? SnapshotComparisonProjection.Project(json, installation, captured, cancellationToken)
                        : null;
                    projection = RestorePreview.Project(json, request, confirmation, cancellationToken, comparison);
                });

            cancellationToken.ThrowIfCancellationRequested();
            if (current.StoredSha256.Length > 0 && current.StoredSha256 != selected.StoredSha256)
                return new RestorePreview(PreviewStatus.SourceChanged, request);
            return projection ?? new RestorePreview(PreviewStatus.SourceUnavailable, request);
        }, cancellationToken);
    }
}
