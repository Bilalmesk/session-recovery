using System.Buffers.Binary;
using System.Text;
using SessionRecovery.Core;

internal static class FirefoxSessionContracts
{
    private static void CheckSharedUrlPolicy(Action<bool, string> check)
    {
        string[] unsupported = [
            "https://reader.test:/lesson", "https://reader.test:00443/lesson", "https://reader.test:0/lesson",
            "https://reader.test:65536/lesson", "https://192.0.2/lesson", "https://192.000.2.1/lesson",
            "https://course.123/lesson", "https://reader..test/lesson", "https://reader_.test/lesson",
            "https://reader.test/lesson%2", "https://reader.test/lesson%GG", "https://reader.test/part/../lesson",
            "https://reader.test/%2e/lesson", "https://reader.test/part%2Flesson", "https://reader.test/part%5Clesson",
            "https://reader.test/part%00lesson", "https://reader.test/part%7Flesson",
            "https://reader.test/pasted space", "https://bücher.test/lesson", "https://xn--.test/lesson"
        ];
        for (int i = 0; i < unsupported.Length; i++)
            check(!BrowserSessionUrl.TryProject(unsupported[i], out var omitted) && omitted.Length == 0,
                $"browser URL fixture {i} refuses malformed or ambiguous retained components");

        string[] invalidMixedTails = [
            "http://[::ffff:192.0.2.010]/lesson", "http://[::ffff:192.0.2.01]:8080/lesson",
            "http://[2001:db8::192.0.2.010]/lesson", "http://[::ffff:192.0.02.10]/lesson",
            "http://[::ffff:192.0.2.256]/lesson", "http://[::ffff:192.0.2]/lesson",
            "http://[::ffff:192.0.2.1.0]/lesson"
        ];
        for (int i = 0; i < invalidMixedTails.Length; i++)
            check(!BrowserSessionUrl.TryProject(invalidMixedTails[i], out var omitted) && omitted.Length == 0,
                $"browser mixed IPv6 URL fixture {i} refuses a noncanonical dotted tail");

        foreach (var (input, expected) in new[]
        {
            ("HTTPS://Reader.TEST:443/a%20b?sensitive=1#frag", "https://reader.test/a%20b"),
            ("http://reader.test?candidate=redacted#data", "http://reader.test/"),
            ("https://192.0.2.1:8443/a%3Fb%23c", "https://192.0.2.1:8443/a%3Fb%23c"),
            ("http://[2001:0db8::5]:8080/Guide", "http://[2001:db8::5]:8080/Guide"),
            ("http://[::ffff:192.0.2.10]/lesson", "http://[::ffff:192.0.2.10]/lesson"),
            ("http://[::ffff:192.0.2.0]/lesson", "http://[::ffff:192.0.2.0]/lesson"),
            ("http://[2001:db8::192.0.2.255]:8080/lesson", "http://[2001:db8::c000:2ff]:8080/lesson"),
            ("https://xn--bcher-kva.test/ملف", "https://xn--bcher-kva.test/%D9%85%D9%84%D9%81"),
            ("https://reader.test/%D9%85%D9%84%D9%81", "https://reader.test/%D9%85%D9%84%D9%81"),
            ("https://reader.test/می‌رود", "https://reader.test/%D9%85%DB%8C%E2%80%8C%D8%B1%D9%88%D8%AF"),
            ("https://reader.test/%41%7E", "https://reader.test/A~"),
            ("https://reader.test/Folder//Leaf", "https://reader.test/Folder//Leaf")
        })
        {
            check(BrowserSessionUrl.TryProject(input, out var output) && output == expected &&
                BrowserSessionUrl.TryProject(output, out var repeated) && repeated == output,
                "browser URL preserves an ordinary reviewed origin/path and is stable after redaction");
        }
    }

    public static void Run(Action<bool, string> check)
    {
        CheckSharedUrlPolicy(check);
        var strictInput = Read("""
            {"version":["sessionrestore",1],"windows":[{"tabs":[
                {"index":1,"entries":[{"url":"https://reader.test/section/../page"},{"url":"https://never.test/fallback"}]},
                {"entries":[{"url":"https://reader.test/منتج?secret=omitted#section"}]},
                {"entries":[{"url":"https://reader.test/unfinished%2"}]},
                {"entries":[{"url":"http://[2001:db8::5]:8080/guide%20space"}]}
            ]}]}
            """);
        check(strictInput.Status == BrowserSessionReadStatus.Parsed &&
            strictInput.Tabs.Select(tab => (tab.TabOrdinal, tab.Url)).SequenceEqual(new[]
            {
                (2, "https://reader.test/%D9%85%D9%86%D8%AA%D8%AC"),
                (4, "http://[2001:db8::5]:8080/guide%20space")
            }), "Firefox rejects repaired selected URLs without fallback and preserves valid UTF-8 paths and ordinal gaps");
        var sample = Read("""
            {"version":["sessionrestore",1],"windows":[
                {"tabs":[
                    {"index":2,"pinned":true,"entries":[{"url":"https://never.test/back"},{"url":"HTTPS://News.test:443/article?token=synthetic-query#synthetic-fragment","title":"synthetic-title"},{"url":"https://never.test/forward"}]},
                    {"entries":[{"url":"https://never.test/unselected"},{"url":"https://work.test/path"}]},
                    {"index":7,"entries":[{"url":"https://never.test/bad-index"}]},
                    {"isPrivate":true,"entries":[{"url":"https://never.test/private-tab"}]},
                    {"closedAt":10,"entries":[{"url":"https://never.test/closed-tab"}]},
                    {"index":1,"entries":[{"url":"about:blank"},{"url":"https://never.test/no-fallback"}]},
                    {"userContextId":3,"entries":[{"url":"https://never.test/nondefault-container"}]},
                    {"entries":[]}
                ],"_closedTabs":[{"state":{"entries":[{"url":"https://never.test/closed-list"}]}}]},
                {"isPrivate":true,"tabs":[{"entries":[{"url":"https://never.test/private-window"}]}]},
                {"tabs":[{"userContextId":0,"entries":[{"url":"http://docs.test:8080/path%20name?ordinary=omitted"}]}]}
            ],"_closedWindows":[{"tabs":[{"entries":[{"url":"https://never.test/closed-window"}]}]}],
            "cookies":[{"value":"synthetic-cookie"}],"savedGroups":[{"tabs":[{"entries":[{"url":"https://never.test/saved-group"}]}]}]}
            """);
        check(sample.Status == BrowserSessionReadStatus.Parsed && sample.Tabs.Count == 3,
            "Firefox projects only normal open current entries");
        check(sample.Tabs.Select(t => (t.WindowOrdinal, t.TabOrdinal, t.Pinned, t.Url)).SequenceEqual(new[]
            {
                (1, 1, true, "https://news.test/article"),
                (1, 2, false, "https://work.test/path"),
                (3, 1, false, "http://docs.test:8080/path%20name")
            }), "Firefox keeps window/tab ordinal, pinned flag and redacted current path");
        check(!sample.Tabs[0].ToString()!.Contains("news.test", StringComparison.Ordinal)
            && !sample.ToString().Contains("news.test", StringComparison.Ordinal),
            "Firefox projected URLs are not in default diagnostic strings");

        // Independently generated via upstream liblz4 LZ4_compress_default
        // (261 bytes of fictional JSON -> 196 bytes, plus Mozilla's header).
        const string externalFixture = "bW96THo0MAAFAQAA8AF7InZlcnNpb24iOlsic2VzCwDyDXJlc3RvcmUiLDFdLCJ3aW5kb3dzIjpbeyJ0YWIJAPIPcGlubmVkIjp0cnVlLCJpbmRleCI6MSwiZW50cmllJADxJnVybCI6Imh0dHBzOi8vcmVhZGVyLnRlc3QvdGl0bGUjc3ludGhldGljLWZyYWdtZW50IiwiGwDCIjoicmVkYWN0ZWQtEQBffV19LHteABT/A25leHQ/dG9rZW49ZGlzY2FyZFgACVB9XX1dfQ==";
        var external = Convert.FromBase64String(externalFixture);
        var matched = FirefoxSessionReader.Read(external);
        check(matched.Status == BrowserSessionReadStatus.Parsed
            && matched.Tabs.Select(t => t.Url).SequenceEqual(new[] { "https://reader.test/title", "https://reader.test/next" }),
            "Firefox reads a standard liblz4-produced block with matches");
        for (int at = 0; at < external.Length; at++)
        {
            var cut = FirefoxSessionReader.Read(external.AsSpan(0, at));
            check(cut.Status != BrowserSessionReadStatus.Parsed && cut.Tabs.Count == 0,
                $"Firefox never returns tabs from a truncated block ({at} bytes)");
        }
        var cleared = external.ToArray();
        cleared[8]++;
        VerifyStatus(FirefoxSessionReader.Read(cleared), BrowserSessionReadStatus.Invalid,
            "Firefox rejects underfilled advertised output", check);
        VerifyStatus(FirefoxSessionReader.Read([.. external, 0]), BrowserSessionReadStatus.Invalid,
            "Firefox rejects garbage after the block", check);

        // An independent literal + overlapping offset-1 match recreates JSON
        // whitespace with an extended match length.
        const string prefix = """{"version":["sessionrestore",1], """;
        const string suffix = """ "windows":[]}""";
        var overlap = Wrap([
            0xff, (byte)(prefix.Length - 15), .. Encoding.UTF8.GetBytes(prefix), 1, 0, 47,
            (byte)(suffix.Length << 4), .. Encoding.UTF8.GetBytes(suffix)
        ], prefix.Length + 66 + suffix.Length);
        VerifyStatus(FirefoxSessionReader.Read(overlap), BrowserSessionReadStatus.Parsed,
            "Firefox supports overlapping LZ4 matches and extended match lengths", check);
        foreach (byte offset in new byte[] { 0, (byte)(prefix.Length + 1) })
        {
            var badOffset = overlap.ToArray();
            badOffset[14 + prefix.Length] = offset;
            VerifyStatus(FirefoxSessionReader.Read(badOffset), BrowserSessionReadStatus.Invalid,
                $"Firefox rejects invalid LZ4 offset {offset}", check);
        }
        VerifyStatus(FirefoxSessionReader.Read(Wrap([0xf0, 255], 1024)), BrowserSessionReadStatus.Invalid,
            "Firefox rejects unfinished LZ4 literal-length extension", check);
        VerifyStatus(FirefoxSessionReader.Read(Wrap([0xf0, 255, 5], 8)), BrowserSessionReadStatus.Invalid,
            "Firefox rejects a literal that would overflow decompressed bounds", check);

        VerifyStatus(Read("""{"version":["sessionrestore",2],"windows":[]}"""),
            BrowserSessionReadStatus.Unsupported, "Firefox rejects unknown schema instead of guessing", check);
        VerifyStatus(FirefoxSessionReader.Read("""{"version":["sessionrestore",1],"windows":[]}"""u8),
            BrowserSessionReadStatus.Unsupported, "Firefox never auto-detects or raw-scans arbitrary bytes", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[]}"""),
            BrowserSessionReadStatus.Parsed, "Firefox valid empty session is distinct from a broken one", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[{"tabs":[],"isPrivate":true,"isPrivate":false}]}"""),
            BrowserSessionReadStatus.Invalid, "Firefox ignores no duplicate privacy key", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[],"w\u0069ndows":[]}"""),
            BrowserSessionReadStatus.Invalid, "Firefox rejects escaped duplicate structural keys", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[], "windows":[]}"""),
            BrowserSessionReadStatus.Invalid, "Firefox rejects duplicate structural keys", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[null]}"""),
            BrowserSessionReadStatus.Invalid, "Firefox rejects malformed windows", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[{"tabs":[{"entries":[{"url":"https://broken.test/\uD800"}]}]}]}"""),
            BrowserSessionReadStatus.Invalid, "Firefox rejects malformed consumed UTF-16 escapes", check);
        VerifyStatus(FirefoxSessionReader.Read(Pack([.. """{"version":["sessionrestore",1],"windows":[],"unused":"""u8, (byte)'"', 0xff, (byte)'"', (byte)'}'])),
            BrowserSessionReadStatus.Invalid, "Firefox rejects invalid UTF-8 even inside unused fields", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"windows":[],"unused":"""
            + new string('[', FirefoxSessionReader.MaxJsonDepth) + new string(']', FirefoxSessionReader.MaxJsonDepth) + "}"),
            BrowserSessionReadStatus.Invalid, "Firefox bounds nesting even inside unused state", check);

        var blocked = Read("""
            {"version":["sessionrestore",1],"windows":[{"tabs":[
                {"entries":[{"url":"https://user:synthetic-password@host.test/"}]},
                {"entries":[{"url":"https://@host.test/"}]},
                {"entries":[{"url":"https://example.test%40different.test/"}]},
                {"entries":[{"url":"https://example.test\\/https://different.test/"}]},
                {"entries":[{"url":"https:////host.test/"}]},
                {"entries":[{"url":"https://host.test/a^@b"}]},
                {"entries":[{"url":"file:///C:/NotRead.txt"}]},
                {"entries":[{"url":"javascript:never()"}]},
                {"entries":[{"url":"moz-extension://fake-id/options.html"}]},
                {"entries":[{"url":"data:text/plain,nothing"}]},
                {"index":"1","entries":[{"url":"https://unrecognized.test/string-index"}]},
                {"index":0,"entries":[{"url":"https://unrecognized.test/zero-index"}]},
                {"isPrivate":"false","entries":[{"url":"https://unrecognized.test/ambiguous-privacy"}]},
                {"userContextId":"0","entries":[{"url":"https://unrecognized.test/ambiguous-container"}]},
                {"entries":[{"isPrivate":true,"url":"https://unrecognized.test/private-entry"}]}
            ]}]}
            """);
        VerifyStatus(blocked, BrowserSessionReadStatus.Parsed, "Firefox omits invalid, non-web or ambiguous tabs", check);
        VerifyStatus(Read("""{"version":["sessionrestore",1],"isPrivate":true,"windows":[{"tabs":[{"entries":[{"url":"https://never.test/root-private"}]}]}]}"""),
            BrowserSessionReadStatus.Parsed, "Firefox never projects a root marked private", check);

        var tooLarge = Wrap([0], FirefoxSessionReader.MaxDecodedBytes + 1);
        VerifyStatus(FirefoxSessionReader.Read(tooLarge), BrowserSessionReadStatus.LimitExceeded,
            "Firefox rejects the advertised decoded allocation before decompressing", check);
        VerifyStatus(FirefoxSessionReader.Read(new byte[FirefoxSessionReader.MaxFileBytes + 1]),
            BrowserSessionReadStatus.LimitExceeded, "Firefox bounds compressed input", check);
        const string emptyTab = """{"entries":[]}""";
        const string goodTab = """{"entries":[{"url":"https://example.test/"}]}""";
        var maxWindow = """{"tabs":[""" + Repeated(emptyTab, FirefoxSessionReader.MaxTabsPerWindow) + "]}";
        VerifyStatus(Read(Session(Repeated("""{"tabs":[]}""", FirefoxSessionReader.MaxWindows + 1))),
            BrowserSessionReadStatus.LimitExceeded, "Firefox counts window limit before projection", check);
        VerifyStatus(Read(Session("""{"tabs":[""" + Repeated(emptyTab, FirefoxSessionReader.MaxTabsPerWindow + 1) + "]}")),
            BrowserSessionReadStatus.LimitExceeded, "Firefox checks tabs-per-window limit", check);
        VerifyStatus(Read(Session("""{"tabs":[""" + goodTab + "]}," + Repeated(maxWindow, 4))),
            BrowserSessionReadStatus.LimitExceeded, "Firefox total-tab budget never returns a partial snapshot", check);
        VerifyStatus(Read(Session("""{"tabs":[{"entries":[""" + Repeated("{}", FirefoxSessionReader.MaxEntriesPerTab + 1) + "]}]}")),
            BrowserSessionReadStatus.LimitExceeded, "Firefox bounds even navigation entry arrays", check);
        VerifyStatus(Read(Session("""{"tabs":[{"entries":[{"url":"https://limit.test/""" +
            new string('a', FirefoxSessionReader.MaxUrlLength) + "\"}]}]}")),
            BrowserSessionReadStatus.Parsed, "Firefox length-gates a projected URL", check);
    }

    private static string Session(string windows) => """{"version":["sessionrestore",1],"windows":[""" + windows + "]}";
    private static string Repeated(string text, int count) => string.Join(",", Enumerable.Repeat(text, count));
    private static BrowserSessionReadResult Read(string json) => FirefoxSessionReader.Read(Pack(Encoding.UTF8.GetBytes(json)));

    private static void VerifyStatus(BrowserSessionReadResult result, BrowserSessionReadStatus expected, string label,
        Action<bool, string> check) => check(result.Status == expected && result.Tabs.Count == 0, label);

    internal static byte[] BrowserFixture() => Pack("""
        {"version":["sessionrestore",1],"windows":[{"tabs":[{"entries":[{"url":"https://reader.test/item?discard=1"}]}]}]}
        """u8.ToArray());
    private static byte[] Pack(byte[] payload)
    {
        var block = new List<byte> { (byte)(Math.Min(payload.Length, 15) << 4) };
        if (payload.Length >= 15)
        {
            var tail = payload.Length - 15;
            while (tail >= 255)
            {
                block.Add(255);
                tail -= 255;
            }
            block.Add((byte)tail);
        }
        block.AddRange(payload);
        return Wrap(block.ToArray(), payload.Length);
    }

    private static byte[] Wrap(byte[] block, int length)
    {
        var result = new byte[12 + block.Length];
        "mozLz40\0"u8.CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)length);
        block.CopyTo(result, 12);
        return result;
    }
}
