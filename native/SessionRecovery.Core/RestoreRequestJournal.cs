using System.Text.Json;

namespace SessionRecovery.Core;

// Two append-only frames per target. A short/malformed claim is still a claim,
// so a crash during write cannot unblock a possibly dispatched target.
internal sealed class RestoreRequestJournal(string root)
{
    private sealed record Frame(int Version, string ReviewId, Guid SnapshotId, string SourceSha256,
        int Index, ApprovedRestoreKind Kind, DateTimeOffset RecordedAt, bool Acknowledged);
    private static readonly JsonSerializerOptions JsonOptions = new() { AllowDuplicateProperties = false };
    private static string FileFor(string root, ApprovedRestorePlan plan, int index, bool acknowledge) =>
        Path.Combine(root, $"{plan.ClaimId(index)}.{(acknowledge ? "accepted" : "intent")}.json");

    internal IReadOnlyDictionary<int, PriorRestoreOutcome> Observe(ApprovedRestorePlan plan)
    {
        var outcomes = new Dictionary<int, PriorRestoreOutcome>();
        foreach (var target in plan.Bindings)
        {
            string intent = FileFor(root, plan, target.View.Index, false);
            string accepted = FileFor(root, plan, target.View.Index, true);
            try
            {
                RejectLinks(root);
                var result = PriorRestoreOutcome.Unknown;
                var claimExists = Exists(intent);
                var acceptedExists = Exists(accepted);
                if (!claimExists && !acceptedExists) result = PriorRestoreOutcome.NotRequested;
                else if (claimExists && acceptedExists && ReadFrame(intent, false) is { } claim &&
                     ReadFrame(accepted, true) is { } ack && ack.ReviewId == claim.ReviewId &&
                     ack.RecordedAt >= claim.RecordedAt) result = PriorRestoreOutcome.RequestAcknowledged;
                outcomes.Add(target.View.Index, result);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            { outcomes.Add(target.View.Index, PriorRestoreOutcome.Unknown); }

            Frame? ReadFrame(string path, bool acknowledged)
            {
                RejectLink(path);
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (input.Length is <= 0 or > 4096) return null;
                byte[] bytes = new byte[(int)input.Length];
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) return null;
                var frame = JsonSerializer.Deserialize<Frame>(bytes, JsonOptions);
                return frame is { Version: 1 } && frame.SnapshotId == plan.SnapshotId &&
                    frame.SourceSha256 == plan.SourceSha256 && frame.Index == target.View.Index &&
                    frame.Kind == target.View.Kind && frame.RecordedAt != default && frame.Acknowledged == acknowledged &&
                    ApprovedRestore.IsSha256(frame.ReviewId) ? frame : null;
            }
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int, PriorRestoreOutcome>(outcomes);
    }

    internal Run Open()
    {
        RejectLinks(root);
        Directory.CreateDirectory(root);
        RejectLinks(root);
        string path = Path.Combine(root, ".restore-writer.lock");
        RejectLink(path);
        return new(root, new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
    }

    internal sealed class Run(string root, FileStream held) : IDisposable
    {
        internal bool HasClaim(ApprovedRestorePlan plan, int index)
        {
            RejectLinks(root);
            return Exists(FileFor(root, plan, index, false)) || Exists(FileFor(root, plan, index, true));
        }

        internal void Claim(ApprovedRestorePlan plan, ApprovedRestorePlan.Binding target) => Append(plan, target, false);
        internal void Acknowledge(ApprovedRestorePlan plan, ApprovedRestorePlan.Binding target) => Append(plan, target, true);

        private void Append(ApprovedRestorePlan plan, ApprovedRestorePlan.Binding target, bool acknowledged)
        {
            RejectLinks(root);
            string path = FileFor(root, plan, target.View.Index, acknowledged);
            RejectLink(path);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                bufferSize: 4096, FileOptions.WriteThrough);
            // Store no executable path, folder path, command, PID, URL, or launcher error.
            JsonSerializer.Serialize(stream, new Frame(1, plan.ReviewId, plan.SnapshotId, plan.SourceSha256,
                target.View.Index, target.View.Kind, DateTimeOffset.UtcNow, acknowledged), JsonOptions);
            stream.Flush(flushToDisk: true);
        }

        public void Dispose() => held.Dispose();
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static void RejectLinks(string path)
    {
        for (string? here = path; here is not null; here = Path.GetDirectoryName(here)) RejectLink(here);
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("A restore receipt location is linked or offline.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
    }
}
