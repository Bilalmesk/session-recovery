using System.Globalization;
using System.Text;
using System.Text.Json;
using static SessionRecovery.Core.SnapshotProjection;

namespace SessionRecovery.Core;

public enum PauseState { NotPaused, Active, Expired, Invalid }

/// <summary>
/// Pure interpretation of paused.json. A paused capture may be old; it does not
/// disable reviewing existing snapshots. Never creates, migrates or removes a marker.
/// </summary>
public readonly record struct CapturePause(PauseState State, DateTimeOffset? PausedAt = null,
    DateTimeOffset? ResumeAt = null, bool InvalidTimestamp = false)
{
    public bool IsPaused => State == PauseState.Active;

    public static CapturePause Parse(ReadOnlyMemory<byte>? marker, DateTimeOffset now)
    {
        if (marker is not { } bytes) return default;
        if (bytes.Span.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        try
        {
            using var data = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(PauseState.Invalid);
            RejectAliases(root);
            var paused = Get(root, "paused").ValueKind;
            if (paused == JsonValueKind.False) return default;
            if (paused != JsonValueKind.True) return new(PauseState.Invalid);
            bool invalid = false;
            DateTimeOffset? ParseTime(string key)
            {
                var field = Get(root, key);
                if (field.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
                var raw = Text(field);
                if (raw != null && string.IsNullOrWhiteSpace(raw)) return null;
                if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var result))
                    return result;
                invalid = true;
                return null;
            }

            var since = ParseTime("pausedAt");
            var until = ParseTime("resumeAt");
            return new(until <= now ? PauseState.Expired : PauseState.Active, since, until, invalid);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new(PauseState.Invalid);
        }
    }
}
