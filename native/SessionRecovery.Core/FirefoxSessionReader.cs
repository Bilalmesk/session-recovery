using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Unicode;

namespace SessionRecovery.Core;

/// <summary>Projects current web tabs from caller-supplied Firefox SessionStore v1 bytes only.</summary>
internal static class FirefoxSessionReader
{
    internal const int MaxDecodedBytes = 8 * 1024 * 1024;
    internal const int MaxFileBytes = 12 + MaxDecodedBytes + MaxDecodedBytes / 255 + 32;
    internal const int MaxWindows = 64;
    internal const int MaxTabsPerWindow = 1024;
    internal const int MaxTabs = 4096;
    internal const int MaxEntriesPerTab = 512;
    internal const int MaxUrlLength = BrowserSessionUrl.MaxUrlLength;
    internal const int MaxJsonDepth = 48;

    public static BrowserSessionReadResult Read(ReadOnlySpan<byte> packed)
    {
        if (packed.Length > MaxFileBytes)
            return Fail(BrowserSessionReadStatus.LimitExceeded);
        if (packed.Length < 8)
            return Fail(BrowserSessionReadStatus.Invalid);
        if (!packed[..8].SequenceEqual("mozLz40\0"u8))
            return Fail(BrowserSessionReadStatus.Unsupported);
        if (packed.Length < 13)
            return Fail(BrowserSessionReadStatus.Invalid);

        var size = BinaryPrimitives.ReadUInt32LittleEndian(packed[8..12]);
        if (size > MaxDecodedBytes)
            return Fail(BrowserSessionReadStatus.LimitExceeded);
        if (size == 0 || size > (long)(packed.Length - 12) * 255)
            return Fail(BrowserSessionReadStatus.Invalid);

        var decoded = new byte[(int)size];
        try
        {
            if (!TryDecodeBlock(packed[12..], decoded) || !Utf8.IsValid(decoded))
                return Fail(BrowserSessionReadStatus.Invalid);
            return Project(decoded);
        }
        catch (JsonException)
        {
            return Fail(BrowserSessionReadStatus.Invalid);
        }
        catch (InvalidOperationException)
        {
            // System.Text.Json may reject an invalid surrogate while decoding a
            // consumed string even after the containing JSON document was parsed.
            return Fail(BrowserSessionReadStatus.Invalid);
        }
        finally
        {
            // The Firefox file can carry unrelated state. Never persist it or
            // keep the decompressed copy after the projection is complete.
            CryptographicOperations.ZeroMemory(decoded);
        }
    }

    private static BrowserSessionReadResult Project(ReadOnlyMemory<byte> decoded)
    {
        using var json = JsonDocument.Parse(decoded, new JsonDocumentOptions
        {
            MaxDepth = MaxJsonDepth,
            AllowDuplicateProperties = false
        });

        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return Fail(BrowserSessionReadStatus.Invalid);
        if (!root.TryGetProperty("version"u8, out var version)
            || version.ValueKind != JsonValueKind.Array || version.GetArrayLength() != 2
            || version[0].ValueKind != JsonValueKind.String || !version[0].ValueEquals("sessionrestore"u8)
            || version[1].ValueKind != JsonValueKind.Number || !version[1].TryGetInt32(out var major) || major != 1)
            return Fail(BrowserSessionReadStatus.Unsupported);
        if (!CanProject(root))
            return Fail(BrowserSessionReadStatus.Parsed);
        if (!root.TryGetProperty("windows"u8, out var windows) || windows.ValueKind != JsonValueKind.Array)
            return Fail(BrowserSessionReadStatus.Invalid);
        if (windows.GetArrayLength() > MaxWindows)
            return Fail(BrowserSessionReadStatus.LimitExceeded);

        var tabs = new List<BrowserSessionTab>();
        int windowOrdinal = 0, totalTabs = 0;
        foreach (var window in windows.EnumerateArray())
        {
            windowOrdinal++;
            if (window.ValueKind != JsonValueKind.Object)
                return Fail(BrowserSessionReadStatus.Invalid);
            if (!CanProject(window)) continue;
            if (!window.TryGetProperty("tabs"u8, out var windowTabs) || windowTabs.ValueKind != JsonValueKind.Array)
                return Fail(BrowserSessionReadStatus.Invalid);
            var windowTabCount = windowTabs.GetArrayLength();
            if (windowTabCount > MaxTabsPerWindow || (totalTabs += windowTabCount) > MaxTabs)
                return Fail(BrowserSessionReadStatus.LimitExceeded);

            int tabOrdinal = 0;
            foreach (var tab in windowTabs.EnumerateArray())
            {
                tabOrdinal++;
                if (tab.ValueKind != JsonValueKind.Object || !CanProject(tab) || !IsDefaultContainer(tab)
                    || !tab.TryGetProperty("entries"u8, out var entries)
                    || entries.ValueKind != JsonValueKind.Array)
                    continue;
                var count = entries.GetArrayLength();
                if (count > MaxEntriesPerTab) return Fail(BrowserSessionReadStatus.LimitExceeded);
                if (count == 0) continue;

                // Mozilla's documented one-based index; a missing index implies
                // the last entry. Invalid explicit indices never select another page.
                int selected = count;
                if (tab.TryGetProperty("index"u8, out var index)
                    && (index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out selected)
                        || selected < 1 || selected > count))
                    continue;

                var entry = entries[selected - 1];
                if (entry.ValueKind != JsonValueKind.Object || !CanProject(entry)
                    || !entry.TryGetProperty("url"u8, out var urlElement) || urlElement.ValueKind != JsonValueKind.String
                    || !BrowserSessionUrl.TryProject(urlElement.GetString(), out var url))
                    continue;

                var pinned = tab.TryGetProperty("pinned"u8, out var pin) && pin.ValueKind == JsonValueKind.True;
                tabs.Add(new BrowserSessionTab(windowOrdinal, tabOrdinal, pinned, url));
            }
        }

        return new(BrowserSessionReadStatus.Parsed, tabs.AsReadOnly());
    }

    private static bool CanProject(JsonElement value) =>
        (!value.TryGetProperty("isPrivate"u8, out var flag) || flag.ValueKind == JsonValueKind.False)
        && !value.TryGetProperty("closedAt"u8, out _)
        && !value.TryGetProperty("closedId"u8, out _);

    private static bool IsDefaultContainer(JsonElement tab) =>
        !tab.TryGetProperty("userContextId"u8, out var id)
        || (id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) && value == 0);

    private static BrowserSessionReadResult Fail(BrowserSessionReadStatus status) =>
        new(status, Array.Empty<BrowserSessionTab>());

    private static bool TryDecodeBlock(ReadOnlySpan<byte> source, Span<byte> output)
    {
        // Mozilla uses a raw LZ4 block after its own header, not an LZ4 frame.
        int input = 0, written = 0;
        bool hasMatch = false;
        while (input < source.Length)
        {
            var token = source[input++];
            if (!TryLength(source, ref input, token >> 4, output.Length - written, out var literals)
                || literals > source.Length - input)
                return false;
            source.Slice(input, literals).CopyTo(output[written..]);
            input += literals;
            written += literals;
            if (input == source.Length)
                return written == output.Length && (!hasMatch || literals >= 5);

            // A valid block must end with a literal-only sequence. The last
            // match starts at least 12 bytes before the end of the output.
            if (source.Length - input < 2 || output.Length - written < 12) return false;
            var offset = BinaryPrimitives.ReadUInt16LittleEndian(source[input..]);
            input += 2;
            if (offset == 0 || offset > written
                || !TryLength(source, ref input, token & 15, output.Length - written - 4, out var match))
                return false;
            var end = written + match + 4;
            hasMatch = true;
            // A match can overlap its source; newly written bytes then repeat.
            while (written < end)
            {
                output[written] = output[written - offset];
                written++;
            }
        }

        return false;
    }

    private static bool TryLength(ReadOnlySpan<byte> source, ref int index, int nibble, int max, out int length)
    {
        length = nibble;
        if (length > max) return false;
        if (nibble != 15) return true;
        while (index < source.Length)
        {
            int extra = source[index++];
            if (extra > max - length) return false;
            length += extra;
            if (extra != 255) return true;
        }
        return false;
    }
}
