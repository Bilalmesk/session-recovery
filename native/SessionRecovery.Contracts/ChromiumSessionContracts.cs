using System.Buffers.Binary;
using System.Text;
using SessionRecovery.Core;

internal static class ChromiumSessionContracts
{
    private const ChromiumSessionScope Regular = ChromiumSessionScope.RegularSessionService;

    public static void Run(Action<bool, string> check)
    {
        var live = File(Window(1),Marker(),Open(1,1,0,0,"https://docs.test/item?secret=removed"),
            Open(2,1,1,0,"https://docs.test/item"),Open(3,1,2,0,"https://private.test/hidden"));
        foreach(var image in new[]{"chrome.exe","msedge.exe","brave.exe","opera.exe","opera_gx.exe","vivaldi.exe","chromium.exe"})
        {
            var found=BrowserProfiles.Collect(image,["private.test"],true,["synthetic"],(_,_)=>live);
            check(DesktopPreferences.Fresh().Protection.Browser==1 && BrowserProfiles.Supported(image) &&
                found=="0\thttps://docs.test/item","Smart browser profile projection for "+image);
        }
        var strictInput = Read(File(Window(1), Marker(),
            Open(1, 1, 0, 2, "https://docs.test/section/../lesson"),
            Nav(1, 1, "https://never.test/previous"),
            Open(2, 1, 1, 2, "https://docs.test/ملف?synthetic-secret=removed"),
            Open(3, 1, 2, 2, "https://docs.test/next%5Clesson"),
            Open(4, 1, 3, 2, "https://192.0.2.12:8443/path%20name")));
        check(strictInput.Status == BrowserSessionReadStatus.Parsed &&
            strictInput.Tabs.Select(tab => (tab.TabOrdinal, tab.Url)).SequenceEqual(new[]
            {
                (1, "https://docs.test/%D9%85%D9%84%D9%81"),
                (2, "https://192.0.2.12:8443/path%20name")
            }), "Chromium excludes repaired selected URLs without substituting earlier navigation and preserves valid projected order");
        var fixture = File(
            Window(20), Window(10), Window(30, 1), Window(40, 4), Window(50, 99),
            Window(60), Window(70), Tag(15, 70, "fictional app"), Marker(),
            Open(1, 20, 3, 4, "https://never.test/earlier"),
            Nav(1, 9, "https://never.test/obsolete"), Pair(7, 1, 9),
            Nav(1, 9, "HTTPS://Browser.test:443/current?secret=discard#omit"),
            Triplet(24, 1, 2, 3), Pin(1),
            Open(2, 10, 4, 0, "https://docs.test/second"),
            Open(3, 10, 1, 2, "http://docs.test:8080/first"),
            Close(16, 4), Open(4, 10, 0, 0, "https://never.test/tab-closed-before-records"),
            Open(5, 60, 1, 0, "https://never.test/window-closed"), Close(17, 60),
            Window(60), Pair(0, 10, 5), Pair(7, 5, 0),
            Open(6, 20, 6, 0, "https://never.test/previous"), Pair(7, 6, 1),
            Open(7, 20, 7, 0, "https://user:test-secret@never.test/wrong"),
            Open(8, 20, 8, 0, "https://never.test/post", mask: 1),
            Open(9, 20, 9, 0, "https://never.test/extension"), Tag(13, 9, "ext"),
            Open(10, 70, 1, 0, "https://never.test/app-name"),
            Open(11, 80, 1, 0, "https://never.test/no-window-type"),
            Open(12, 30, 1, 0, "https://never.test/popup"),
            Open(13, 40, 1, 0, "https://never.test/app-popup"),
            Open(14, 50, 1, 0, "https://never.test/unknown-type"),
            Open(15, 20, 5, 0, "https://never.test/tab-closed"), Close(16, 15), Nav(15, 0, "https://never.test/late"),
            Open(16, 20, 8, 0, "https://never.test/also-closed"), Pair(7, 16, -1),
            Tag(19, 3, "https://never.test/opaque-session-storage-token"),
            Tag(31, 20, "https://never.test/opaque-window-title"));
        var result = Read(fixture);
        check(result.Status == BrowserSessionReadStatus.Parsed
            && result.Tabs.Select(t => (t.WindowOrdinal, t.TabOrdinal, t.Pinned, t.Url)).SequenceEqual(new[]
            {
                (1, 1, false, "http://docs.test:8080/first"),
                (1, 2, false, "https://docs.test/second"),
                (2, 1, true, "https://browser.test/current")
            }), "Chromium replays the supported SNSS v3 scope, with exactly three ordered ordinary tabs");
        check(!result.ToString().Contains("browser.test", StringComparison.Ordinal)
            && !result.Tabs[2].ToString()!.Contains("browser.test", StringComparison.Ordinal),
            "Chromium projection URLs are absent from default diagnostic strings");

        // Independently constructed using Python struct.pack from audited
        // upstream byte positions, with pin written after the initial marker.
        const string upstreamShape = "U05TUwMAAAAJAAkWAAAAAAAAAAkAABYAAAARAAAACQACEQAAAAIAAAB1AAZwAAAAEQAAAAUAAAAvAAAAaHR0cHM6Ly9yZWFkZXIudGVzdC9wYWdlP2Rpc2NhcmQ9dmFsdWUjZnJhZ21lbnQADQAAAGYAaQB4AHQAdQByAGUAIAB0AGkAdABsAGUAAAAGAAAAdW51c2VkAAAAAAAAAAAAAAkABxEAAAAFAAAAAQD/CQAMEQAAAAEAAAA=";
        var independent = Convert.FromBase64String(upstreamShape);
        var other = Read(independent);
        check(other.Status == BrowserSessionReadStatus.Parsed && other.Tabs.Count == 1
            && other.Tabs[0].Url == "https://reader.test/page" && other.Tabs[0].Pinned,
            "Chromium decodes a separately built framed/padded v3 fixture");
        int markerEnd = independent.Length - 11;
        for (int i = 0; i < independent.Length; i++)
        {
            if (i == markerEnd) continue; // Already complete, only its optional appended pin is absent.
            var truncated = ChromiumSessionReader.Read(independent.AsSpan(0, i), Regular);
            check(truncated.Status != BrowserSessionReadStatus.Parsed && truncated.Tabs.Count == 0,
                $"Chromium does not project an incomplete initial state or partial frame ({i} bytes)");
        }
        var checkpoint = ChromiumSessionReader.Read(independent.AsSpan(0, markerEnd), Regular);
        check(checkpoint.Status == BrowserSessionReadStatus.Parsed && checkpoint.Tabs.Count == 1 && !checkpoint.Tabs[0].Pinned,
            "Chromium recognizes a complete initial snapshot without any appended commands");

        Verify(ChromiumSessionReader.Read(fixture, ChromiumSessionScope.PrivateOrOther), BrowserSessionReadStatus.Unsupported,
            "Chromium refuses private and recently-closed Tabs service scopes before reading any commands", check);
        Verify(ChromiumSessionReader.Read(fixture, ChromiumSessionScope.Unknown), BrowserSessionReadStatus.Unsupported,
            "Chromium never treats unidentified bytes as regular-profile provenance", check);
        foreach (int version in new[] { 1, 2, 4, 5, 99 })
            Verify(Read(FileWithVersion(version, Marker())), BrowserSessionReadStatus.Unsupported,
                $"Chromium refuses legacy, encrypted or unknown version {version} without falling back", check);
        Verify(Read(File(Frame(254), Marker())), BrowserSessionReadStatus.Unsupported,
            "Chromium refuses an unaudited command ID despite the recognized header", check);
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "https://never.test/"), Marker(), Frame(71))),
            BrowserSessionReadStatus.Unsupported, "Chromium never returns partial results around an unknown command", check);
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "https://never.test/"))), BrowserSessionReadStatus.Invalid,
            "Chromium requires an initial-state marker", check);
        Verify(Read(File(Marker(), Marker())), BrowserSessionReadStatus.Invalid,
            "Chromium rejects unexpected repeated initial-state markers", check);
        Verify(Read(File(Frame(255, [1]))), BrowserSessionReadStatus.Invalid,
            "Chromium rejects an initial-state marker with unexpected contents", check);
        Verify(Read([.. File(Marker()), 0, 0, 0]), BrowserSessionReadStatus.Invalid, "Chromium rejects a zero-sized frame", check);
        Verify(Read(File(Marker(), Frame(17, new byte[12]))), BrowserSessionReadStatus.Invalid,
            "Chromium rejects a non-Windows-x64 close layout instead of restoring a dead window", check);
        Verify(Read(File(Marker(), Pin(1, 2))), BrowserSessionReadStatus.Invalid, "Chromium rejects an invalid pin byte", check);
        Verify(Read(File(Marker(), Nav(1, 0, "https://never.test/", mask: 2))), BrowserSessionReadStatus.Invalid,
            "Chromium rejects unknown navigation type flags", check);
        Verify(Read(File(Marker(), Pair(2, 0, 1))), BrowserSessionReadStatus.Invalid, "Chromium rejects zero tab IDs", check);
        Verify(Read(File(Marker(), Pair(7, 1, -2))), BrowserSessionReadStatus.Invalid,
            "Chromium rejects negative selected indices except the explicit no-selection sentinel", check);
        Verify(Read(File(Marker(), Triplet(24, 1, -1, 1))), BrowserSessionReadStatus.Invalid,
            "Chromium rejects negative prune start", check);
        Verify(Read(File(Marker(), Triplet(24, 1, 0, 0))), BrowserSessionReadStatus.Invalid,
            "Chromium rejects a zero prune count", check);

        var wrongLength = NavBody(1, 0, "https://never.test/");
        BinaryPrimitives.WriteUInt32LittleEndian(wrongLength, UInt32.MaxValue);
        Verify(Read(File(Marker(), Frame(6, wrongLength))), BrowserSessionReadStatus.Invalid,
            "Chromium validates the Pickle payload size", check);
        var wrongString = NavBody(1, 0, "https://never.test/");
        BinaryPrimitives.WriteInt32LittleEndian(wrongString.AsSpan(12), Int32.MaxValue);
        Verify(Read(File(Marker(), Frame(6, wrongString))), BrowserSessionReadStatus.Invalid,
            "Chromium validates length and alignment of navigation fields", check);
        var nonUtf8 = NavBody(1, 0, "https://never.test/");
        nonUtf8[16] = 0xff;
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "https://never.test/"), Frame(6, nonUtf8), Marker())),
            BrowserSessionReadStatus.Parsed, "Chromium does not project malformed UTF-8 or revive the overwritten URL", check);
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "file:///C:/Never.txt"), Marker())),
            BrowserSessionReadStatus.Parsed, "Chromium skips non-HTTP(S) locations", check);
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "https://never.test/"), Pair(5, 1, 0), Marker())),
            BrowserSessionReadStatus.Parsed, "Chromium legacy prune-back removes the selected navigation", check);
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "https://never.test/"), Triplet(24, 1, 0, int.MaxValue), Marker())),
            BrowserSessionReadStatus.Parsed, "Chromium huge prune range cannot overflow or reclassify the selected page", check);
        var rebased = Read(File(Window(1), Open(1, 1, 0, 2, "https://good.test/exact"),
            Pair(11, 1, 2), Marker()));
        check(rebased.Status == BrowserSessionReadStatus.Parsed && rebased.Tabs.Count == 1
            && rebased.Tabs[0].Url == "https://good.test/exact", "Chromium legacy prune-front shifts exact selection with its entry");
        Verify(Read(File(Window(1), Open(1, 1, 0, 0, "https://never.test/"), Marker(), Close(17, 1))),
            BrowserSessionReadStatus.Parsed, "Chromium suppresses tab URLs after the final window is closed", check);
        var moved = Read(File(Window(1), Window(2), Open(1, 1, 0, 0, "https://moved.test/"),
            Pair(0, 2, 1), Close(17, 1), Marker()));
        check(moved.Status == BrowserSessionReadStatus.Parsed && moved.Tabs.Count == 1
            && moved.Tabs[0].Url == "https://moved.test/", "Chromium preserves a tab moved before its old window closes");
        Verify(Read(File(Marker())), BrowserSessionReadStatus.Parsed, "Chromium complete empty case is not a parse error", check);

        Verify(Read(File([Marker(), .. Enumerable.Range(1, ChromiumSessionReader.MaxWindows + 1).Select(i => Window(i))])),
            BrowserSessionReadStatus.LimitExceeded, "Chromium caps window state", check);
        Verify(Read(File([Marker(), .. Enumerable.Range(1, ChromiumSessionReader.MaxTabs + 1).Select(i => Pair(7, i, -1))])),
            BrowserSessionReadStatus.LimitExceeded, "Chromium caps per-file tab state", check);
        Verify(Read(File([Marker(), .. Enumerable.Range(0, ChromiumSessionReader.MaxNavigationsPerTab + 1)
                .Select(i => Nav(1, i, "https://example.test/"))])),
            BrowserSessionReadStatus.LimitExceeded, "Chromium caps recorded navigation slots per tab", check);
        Verify(Read(File([Marker(), .. Enumerable.Repeat(Frame(8), ChromiumSessionReader.MaxCommands)])),
            BrowserSessionReadStatus.LimitExceeded, "Chromium caps per-file framed commands", check);
        Verify(Read(new byte[ChromiumSessionReader.MaxFileBytes + 1]), BrowserSessionReadStatus.LimitExceeded,
            "Chromium caps total supplied bytes before decoding", check);
    }

    private static BrowserSessionReadResult Read(byte[] bytes) => ChromiumSessionReader.Read(bytes, Regular);
    private static void Verify(BrowserSessionReadResult value, BrowserSessionReadStatus status, string label,
        Action<bool, string> check) => check(value.Status == status && value.Tabs.Count == 0, label);

    internal static byte[] BrowserFixture() => File(Window(1),Marker(),Open(1,1,0,0,"https://reader.test/item?discard=1"));
    private static byte[] File(params byte[][] commands) => FileWithVersion(3, commands);
    private static byte[] FileWithVersion(int version, params byte[][] commands) =>
        [.. "SNSS"u8, .. Ints(version), .. commands.SelectMany(x => x)];
    private static byte[] Open(int tabId, int windowId, int position, int index, string url, int mask = 0) =>
        [.. Pair(0, windowId, tabId), .. Pair(2, tabId, position), .. Nav(tabId, index, url, mask), .. Pair(7, tabId, index)];
    private static byte[] Frame(byte command, byte[]? contents = null)
    {
        var source = contents ?? [];
        var result = new byte[source.Length + 3];
        BinaryPrimitives.WriteUInt16LittleEndian(result, checked((ushort)(source.Length + 1)));
        result[2] = command;
        source.CopyTo(result, 3);
        return result;
    }

    private static byte[] Marker() => Frame(255);
    private static byte[] Pair(byte command, int id, int value) => Frame(command, Ints(id, value));
    private static byte[] Triplet(byte command, int id, int a, int b) => Frame(command, Ints(id, a, b));
    private static byte[] Window(int id, int type = 0) => Pair(9, id, type);
    private static byte[] Pin(int id, byte flag = 1) => Frame(12, [.. Ints(id), flag, 0, 0, 0]);
    private static byte[] Close(byte command, int id) => Frame(command, Ints(id, 0, 42, 0));
    private static byte[] Tag(byte command, int id, string value) => Frame(command, Pickle([.. Ints(id), .. Field(value)]));

    private static byte[] Nav(int id, int index, string url, int mask = 0) => Frame(6, NavBody(id, index, url, mask));
    private static byte[] NavBody(int id, int index, string url, int mask = 0) =>
        Pickle([.. Ints(id, index), .. Field(url), .. Field("opaque-title", utf16: true), .. Field("opaque-page-state"), .. Ints(0, mask)]);
    private static byte[] Pickle(byte[] body) => [.. Ints(body.Length), .. body];

    private static byte[] Field(string text, bool utf16 = false)
    {
        var data = (utf16 ? Encoding.Unicode : Encoding.UTF8).GetBytes(text);
        var result = new byte[4 + ((data.Length + 3) & ~3)];
        BinaryPrimitives.WriteInt32LittleEndian(result, utf16 ? text.Length : data.Length);
        data.CopyTo(result, 4);
        return result;
    }

    private static byte[] Ints(params int[] nums)
    {
        var bytes = new byte[nums.Length * 4];
        for (var i = 0; i < nums.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), nums[i]);
        return bytes;
    }
}
