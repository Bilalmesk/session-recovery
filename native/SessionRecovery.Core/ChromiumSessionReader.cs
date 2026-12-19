using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;

namespace SessionRecovery.Core;

internal enum ChromiumSessionScope
{
    Unknown,
    RegularSessionService,
    EdgeRegularSessionService,
    PrivateOrOther
}

/// <summary>Projects open tabs from a caller-admitted cleartext Chromium SessionService SNSS v3 byte buffer.</summary>
internal static class ChromiumSessionReader
{
    internal const int MaxFileBytes = 8 * 1024 * 1024;
    internal const int MaxCommands = 32_768;
    internal const int MaxWindows = 128;
    internal const int MaxTabs = 4_096;
    internal const int MaxNavigationsPerTab = 256;
    private const int Version = 3;
    private const int HeaderBytes = 8;
    private const byte InitialStateMarker = 255;

    // SNSS v3 authenticates neither its provider nor window privacy. Future input
    // admission must establish this context independently; it is not a file flag.
    public static BrowserSessionReadResult Read(ReadOnlySpan<byte> file, ChromiumSessionScope scope)
    {
        if (scope is not (ChromiumSessionScope.RegularSessionService or ChromiumSessionScope.EdgeRegularSessionService)) return Empty(BrowserSessionReadStatus.Unsupported);
        if (file.Length > MaxFileBytes) return Empty(BrowserSessionReadStatus.LimitExceeded);
        if (file.Length < HeaderBytes) return Empty(BrowserSessionReadStatus.Invalid);
        if (!file[..4].SequenceEqual("SNSS"u8) || I32(file[4..]) != Version)
            return Empty(BrowserSessionReadStatus.Unsupported);

        var state = new ReplayState();
        bool foundMarker = false;
        int pos = HeaderBytes, commandCount = 0;
        while (pos < file.Length)
        {
            if (++commandCount > MaxCommands) return Empty(BrowserSessionReadStatus.LimitExceeded);
            if (file.Length - pos < 3) return Empty(BrowserSessionReadStatus.Invalid);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(file[pos..]);
            if (length < 1 || length > file.Length - pos - 2)
                return Empty(BrowserSessionReadStatus.Invalid);

            byte command = file[pos + 2];
            var body = file.Slice(pos + 3, length - 1);
            if (command == InitialStateMarker)
            {
                if (foundMarker || !body.IsEmpty) return Empty(BrowserSessionReadStatus.Invalid);
                foundMarker = true;
            }
            else if (scope == ChromiumSessionScope.EdgeRegularSessionService && command is 131 or 132 && body.Length <= 64)
            {
                // Edge-specific metadata seen on regular windows in the hosted fixture.
                // Never use opaque records as a source of tab membership or URLs.
            }
            else
            {
                var status = state.Apply(command, body, pos + 3);
                if (status != BrowserSessionReadStatus.Parsed) return Empty(status);
            }

            pos += length + 2;
        }

        return foundMarker ? state.Project(file) : Empty(BrowserSessionReadStatus.Invalid);
    }

    private static BrowserSessionReadResult Empty(BrowserSessionReadStatus status) =>
        new(status, Array.Empty<BrowserSessionTab>());

    private static int I32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32LittleEndian(data);

    // Store offsets only, so older or rejected entries never become decoded URLs.
    private readonly record struct Navigation(int Index, int Start, int Bytes, bool CanProject);

    private sealed class Tab
    {
        public int WindowId;
        public int VisualIndex = -1;
        public int SelectedIndex = -1;
        public bool Pinned;
        public bool Excluded;
        public bool Closed;
        public List<Navigation> Entries { get; } = new();

        public BrowserSessionReadStatus SetNavigation(Navigation nav)
        {
            if (Closed) return BrowserSessionReadStatus.Parsed;
            for (int i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Index != nav.Index) continue;
                Entries[i] = nav;
                return BrowserSessionReadStatus.Parsed;
            }
            if (Entries.Count == MaxNavigationsPerTab) return BrowserSessionReadStatus.LimitExceeded;
            Entries.Add(nav);
            return BrowserSessionReadStatus.Parsed;
        }

        public void Prune(int first, int count)
        {
            // A removed active page has no exact selection until a later
            // selection command. Never substitute a nearby history entry.
            long end = (long)first + count;
            if (SelectedIndex >= first)
                SelectedIndex = SelectedIndex < end ? -1 : SelectedIndex - count;
            for (var i = Entries.Count - 1; i >= 0; i--)
            {
                var item = Entries[i];
                if (item.Index < first) continue;
                if (item.Index < end) Entries.RemoveAt(i);
                else Entries[i] = item with { Index = item.Index - count };
            }
        }

        public void PruneBack(int first)
        {
            if (SelectedIndex >= first) SelectedIndex = -1;
            Entries.RemoveAll(item => item.Index >= first);
        }

        public void Close()
        {
            Closed = true;
            Entries.Clear();
        }
    }

    private sealed class Window
    {
        public bool Ordinary;
        public bool Excluded;
        public bool Closed;
    }

    private sealed class ReplayState
    {
        private readonly Dictionary<int, Tab> _tabs = new();
        private readonly Dictionary<int, Window> _windows = new();

        public BrowserSessionReadStatus Apply(byte command, ReadOnlySpan<byte> body, int offset)
        {
            const BrowserSessionReadStatus parsed = BrowserSessionReadStatus.Parsed;
            const BrowserSessionReadStatus invalid = BrowserSessionReadStatus.Invalid;
            const BrowserSessionReadStatus limit = BrowserSessionReadStatus.LimitExceeded;

            switch (command)
            {
                case 0: // Tab → window association.
                    if (body.Length != 8 || I32(body) <= 0 || I32(body[4..]) <= 0) return invalid;
                    var tab = GetTab(I32(body[4..]));
                    var windowId = I32(body);
                    var window = GetWindow(windowId);
                    if (tab is null || window is null) return limit;
                    if (window.Closed || (tab.WindowId != 0 && _windows[tab.WindowId].Closed)) tab.Close();
                    if (!tab.Closed) tab.WindowId = windowId;
                    return parsed;

                case 6: // Navigation pickle.
                    if (!TryNavigation(body, offset, out var tabId, out var navigation)) return invalid;
                    return GetTab(tabId)?.SetNavigation(navigation) ?? limit;

                case 13: // Extension tab identifier.
                case 15: // App window name.
                    if (!TryStringTag(body, out var taggedId, out var hasValue)) return invalid;
                    if (command == 13)
                    {
                        tab = GetTab(taggedId);
                        if (tab is null) return limit;
                        tab.Excluded |= hasValue;
                    }
                    else
                    {
                        window = GetWindow(taggedId);
                        if (window is null) return limit;
                        window.Excluded |= hasValue;
                    }
                    return parsed;

                case 9: // Window type.
                    if (body.Length != 8 || I32(body) <= 0) return invalid;
                    window = GetWindow(I32(body));
                    if (window is null) return limit;
                    window.Ordinary = I32(body[4..]) == 0;
                    return parsed;

                case 17: // Closed window. Windows x64 layout: id, ABI padding, time.
                    if (body.Length != 16 || I32(body) <= 0) return invalid;
                    window = GetWindow(I32(body));
                    if (window is null) return limit;
                    window.Closed = true;
                    return parsed;

                case 2: // Visual index.
                case 5: // Legacy prune from back.
                case 7: // Selected navigation index.
                case 11: // Legacy prune from front.
                case 12: // Pinned; one-byte boolean in eight-byte Windows x64 payload.
                case 16: // Closed tab; same shape as closed window.
                case 24: // Current prune, index and count.
                    var size = command == 16 ? 16 : command == 24 ? 12 : 8;
                    if (body.Length != size || I32(body) <= 0) return invalid;
                    var value = I32(body[4..]);
                    // A known command with malformed state is not safe to ignore.
                    if (((command is 2 or 7) && value < -1) || (command == 5 && value < 0)
                        || (command == 11 && value <= 0) || (command == 12 && body[4] > 1)
                        || (command == 24 && (value < 0 || I32(body[8..]) <= 0)))
                        return invalid;
                    tab = GetTab(I32(body));
                    if (tab is null) return limit;
                    if (tab.Closed) return parsed;
                    switch (command)
                    {
                        case 2: tab.VisualIndex = value; break;
                        case 5: tab.PruneBack(value); break;
                        case 7: tab.SelectedIndex = value; break;
                        case 11: tab.Prune(0, value); break;
                        case 12: tab.Pinned = body[4] == 1; break;
                        case 16: tab.Close(); break;
                        case 24: tab.Prune(value, I32(body[8..])); break;
                    }
                    return parsed;

                // Reviewed commands unrelated to current navigation/ordinary
                // window membership: geometry, focus, tab groups/splits, opaque
                // application/session state and titles. Never decode payloads.
                case 8 or 10 or 14 or 18 or 19 or 20 or 21 or 23 or 25
                    or 27 or 28 or 29 or 30 or 31 or 32 or 33 or 34 or 35 or 36 or 37:
                    return parsed;
                default:
                    // The SNSS version can stay v3 when a new command is added.
                    // Do not recover stale state around an unaudited command.
                    return BrowserSessionReadStatus.Unsupported;
            }
        }

        public BrowserSessionReadResult Project(ReadOnlySpan<byte> file)
        {
            var collection = new List<BrowserSessionTab>();
            int lastWindowId = 0, windowOrdinal = 0, tabOrdinal = 0;
            foreach (var (_, tab) in _tabs.OrderBy(item => item.Value.WindowId)
                         .ThenBy(item => item.Value.VisualIndex).ThenBy(item => item.Key))
            {
                if (tab.Closed || tab.Excluded || tab.VisualIndex < 0 || tab.SelectedIndex < 0
                    || !_windows.TryGetValue(tab.WindowId, out var window)
                    || window.Closed || window.Excluded || !window.Ordinary)
                    continue;
                foreach (var entry in tab.Entries)
                {
                    if (entry.Index != tab.SelectedIndex) continue;
                    if (!entry.CanProject || entry.Bytes == 0 || entry.Bytes > BrowserSessionUrl.MaxUrlLength * 4)
                        break;
                    var bytes = file.Slice(entry.Start, entry.Bytes);
                    if (!Utf8.IsValid(bytes) || !BrowserSessionUrl.TryProject(Encoding.UTF8.GetString(bytes), out var url))
                        break;
                    if (lastWindowId != tab.WindowId)
                    {
                        lastWindowId = tab.WindowId;
                        windowOrdinal++;
                        tabOrdinal = 0;
                    }

                    collection.Add(new BrowserSessionTab(windowOrdinal, ++tabOrdinal, tab.Pinned, url));
                    break;
                }
            }

            return new BrowserSessionReadResult(BrowserSessionReadStatus.Parsed, collection.AsReadOnly());
        }

        private Tab? GetTab(int id)
        {
            if (_tabs.TryGetValue(id, out var entry)) return entry;
            if (_tabs.Count == MaxTabs) return null;
            _tabs.Add(id, entry = new Tab());
            return entry;
        }

        private Window? GetWindow(int id)
        {
            if (_windows.TryGetValue(id, out var entry)) return entry;
            if (_windows.Count == MaxWindows) return null;
            _windows.Add(id, entry = new Window());
            return entry;
        }
    }

    private static bool TryNavigation(ReadOnlySpan<byte> bytes, int offset, out int tabId, out Navigation entry)
    {
        tabId = 0;
        entry = default;
        if (!IsExactPickle(bytes) || bytes.Length < 28) return false;
        tabId = I32(bytes[4..]);
        var index = I32(bytes[8..]);
        if (tabId <= 0 || index < 0) return false;

        int pos = 12;
        if (!TrySkipPickleField(bytes, ref pos, 1, out var start, out var length)
            || !TrySkipPickleField(bytes, ref pos, 2, out _, out _) // UTF-16 title, not decoded.
            || !TrySkipPickleField(bytes, ref pos, 1, out _, out _) // Page state, not decoded.
            || bytes.Length - pos < 4) // Transition value.
            return false;

        pos += 4;
        // Chromium added the type mask after the required fields. Its only
        // defined bit is POST data, which this projection does not represent.
        if (bytes.Length != pos)
        {
            if (bytes.Length - pos < 4) return false;
            var mask = I32(bytes[pos..]);
            if (mask is not (0 or 1)) return false;
            entry = new Navigation(index, offset + start, length, mask == 0);
        }
        else entry = new Navigation(index, offset + start, length, true);

        return true;
    }

    private static bool TryStringTag(ReadOnlySpan<byte> bytes, out int id, out bool hasValue)
    {
        id = 0;
        hasValue = false;
        if (!IsExactPickle(bytes) || bytes.Length < 12) return false;
        id = I32(bytes[4..]);
        int pos = 8;
        if (id <= 0 || !TrySkipPickleField(bytes, ref pos, 1, out _, out var size) || pos != bytes.Length)
            return false;
        hasValue = size > 0;
        return true;
    }

    private static bool IsExactPickle(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 4 && bytes.Length % 4 == 0
        && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == (uint)(bytes.Length - 4);

    private static bool TrySkipPickleField(ReadOnlySpan<byte> bytes, ref int pos, int width, out int start, out int size)
    {
        start = 0;
        size = 0;
        if (bytes.Length - pos < 4) return false;
        var length = I32(bytes[pos..]);
        pos += 4;
        if (length < 0 || length > (bytes.Length - pos) / width) return false;
        size = length * width;
        var padded = (size + 3) & ~3;
        if (padded > bytes.Length - pos) return false;
        start = pos;
        pos += padded;
        return true;
    }
}
