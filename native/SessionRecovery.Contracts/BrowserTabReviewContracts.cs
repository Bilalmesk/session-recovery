using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SessionRecovery.Core;

internal static class BrowserTabReviewContracts
{
    internal static void Run(Action<bool, string> check)
    {
        Guid capture = Guid.Parse("ea05fb53-24cf-4ac0-bd4a-9969b869c340");
        Guid scope = Guid.Parse("d88540af-bef8-4834-b749-d6cc50e2bf11");
        DateTimeOffset at = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        using var crypto = new AesGcm(key, 16);
        CryptographicOperations.ZeroMemory(key);

        JsonObject Tab(int window, int tab, bool pinned, string url) => new()
        {
            ["Window"] = window, ["Tab"] = tab, ["Pinned"] = pinned, ["Url"] = url
        };
        JsonObject Fixture() => new()
        {
            ["Scope"] = "SessionRecovery.Preview.BrowserTabs.v1",
            ["CaptureId"] = capture, ["SourceScopeId"] = scope, ["CapturedAt"] = at.ToString("O"),
            ["Tabs"] = new JsonArray(Tab(1, 2, true, "https://reader.test/First"),
                Tab(1, 4, false, "https://reader.test/First"),
                Tab(3, 1, false, "https://library.test/%D9%85%D9%84%D9%81"))
        };

        byte[] Protect(JsonObject record)
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(record);
            try
            {
                // Independent synthetic SRSE producer, not product DPAPI or input
                // from any browser. Bytes 24..51 hold this test cipher nonce/tag.
                var frame = new byte[24 + 28 + plain.Length + 32];
                "SRSE\r\n\u001a\n"u8.CopyTo(frame);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), 2);
                BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(10), 24);
                BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), 1);
                BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(16), (ulong)plain.Length + 28);
                RandomNumberGenerator.Fill(frame.AsSpan(24, 12));
                crypto.Encrypt(frame.AsSpan(24, 12), plain, frame.AsSpan(52, plain.Length), frame.AsSpan(36, 16));
                SHA256.HashData(frame.AsSpan(0, frame.Length - 32), frame.AsSpan(frame.Length - 32));
                return frame;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }

        int reads = 0, opens = 0;
        byte[] good = Protect(Fixture());
        byte[]? current = good;
        byte[]? lastClear = null;
        Action? afterOpening = null;
        var asked = new List<BrowserTabSource>();
        ReadOnlyMemory<byte>? Read(BrowserTabSource reference, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            reads++;
            asked.Add(reference);
            return current is null ? null : new ReadOnlyMemory<byte>(current);
        }
        byte[]? Open(ReadOnlyMemory<byte> frame)
        {
            opens++;
            var body = frame.Span[24..^32];
            lastClear = new byte[body.Length - 28];
            try { crypto.Decrypt(body[..12], body[28..], body.Slice(12, 16), lastClear); }
            catch { CryptographicOperations.ZeroMemory(lastClear); throw; }
            afterOpening?.Invoke();
            return lastClear;
        }

        BrowserTabSource Pin(byte[] bytes) => new(capture, scope, at, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var source = Pin(good);
        var service = BrowserTabReviewReader.ForContracts(Read, Open);
        var unavailable = service.Preview(source with { SourceScopeId = Guid.Empty });
        check(unavailable.Status == BrowserTabReviewStatus.Unavailable && unavailable.Preview is null &&
            service.Preview(source with { StoredSha256 = source.StoredSha256.ToUpperInvariant() }).Preview is null &&
            service.Preview(source with { CapturedAtUtc = at.ToOffset(TimeSpan.FromHours(2)) }).Preview is null && reads == 0,
            "incomplete source ID, exact digest spelling or explicit UTC deny before provider or opener");

        var shown = service.Preview(source);
        var preview = shown.Preview!;
        check(shown.Status == BrowserTabReviewStatus.Available && preview.Choices.Count == 3 &&
            preview.Choices.Select(x => (x.Window, x.Tab, x.Pinned)).SequenceEqual([(1, 2, true), (1, 4, false), (3, 1, false)]) &&
            preview.Choices[0].ExactUrlForReview() == "https://reader.test/First" && reads == 1 && opens == 1 &&
            asked.Single() == source && lastClear!.All(x => x == 0),
            "exact admitted synthetic preview exposes deliberate canonical review values and clears opened bytes");
        string ordinary = shown.ToString() + JsonSerializer.Serialize(preview) + JsonSerializer.Serialize(preview.Choices)
            + string.Join(" ", preview.Choices.Select(choice => choice.ToString()));
        check(!ordinary.Contains("reader.test", StringComparison.Ordinal) && !ordinary.Contains(source.StoredSha256, StringComparison.Ordinal),
            "ordinary preview diagnostics and serialization do not expose URL or binding metadata");

        var other = service.Preview(source).Preview!;
        var differentReader = BrowserTabReviewReader.ForContracts(Read, Open);
        var forged = new BrowserTabPreview(new object(), source, preview.Choices.ToArray());
        int before = reads;
        check(service.RevalidateSelection(preview, []).Status == BrowserTabReviewStatus.InvalidSelection &&
            service.RevalidateSelection(preview, [preview.Choices[0], preview.Choices[0]]).Selection is null &&
            service.RevalidateSelection(preview, [other.Choices[0]]).Selection is null &&
            differentReader.RevalidateSelection(preview, [preview.Choices[0]]).Selection is null &&
            service.RevalidateSelection(forged, [forged.Choices[0]]).Selection is null && reads == before,
            "empty, duplicate and foreign rows or preview owners deny without re-reading");

        var selection = service.RevalidateSelection(preview, [preview.Choices[2], preview.Choices[1], preview.Choices[0]]);
        check(selection.Status == BrowserTabReviewStatus.Available && selection.Selection is { } exact &&
            exact.Choices.Select(x => (x.Window, x.Tab, x.ExactUrlForReview())).SequenceEqual([
                (3, 1, "https://library.test/%D9%85%D9%84%D9%81"), (1, 4, "https://reader.test/First"),
                (1, 2, "https://reader.test/First")]) && reads == before + 1 && asked[^1] == source &&
            !JsonSerializer.Serialize(exact).Contains("reader.test", StringComparison.Ordinal) &&
            !selection.ToString().Contains("reader.test", StringComparison.Ordinal),
            "selection reopens exact bytes, preserves picks/order and same URL at different ordinals, remains inert");

        check(new BrowserTabReviewReader(Read).Preview(source) is { Status: BrowserTabReviewStatus.Unavailable, Preview: null },
            "default protected opener does not accept the portable test cipher");

        // A deliberately inconsistent synthetic opener is defense-in-depth
        // coverage: production DPAPI is not claimed to behave this way.
        afterOpening = () =>
        {
            int offset = lastClear!.AsSpan().IndexOf("First"u8);
            "Other"u8.CopyTo(lastClear.AsSpan(offset, 5));
        };
        var inconsistent = service.RevalidateSelection(preview, [preview.Choices[2]]);
        afterOpening = null;
        check(inconsistent is { Status: BrowserTabReviewStatus.SourceChanged, Selection: null } && lastClear!.All(x => x == 0),
            "a changed unpicked row from an inconsistent synthetic opener invalidates the entire exact review");
        var changed = Fixture();
        changed["Tabs"]![0]!["Url"] = "https://reader.test/Replaced";
        current = Protect(changed);
        int lastOpen = opens;
        var stale = service.RevalidateSelection(preview, [preview.Choices[0]]);
        check(stale.Status == BrowserTabReviewStatus.SourceChanged && stale.Selection is null &&
            !stale.ToString().Contains("reader.test", StringComparison.Ordinal) && opens == lastOpen,
            "fresh valid replacement with the same capture/scope/time fails before opening and emits no old metadata");
        current = null;
        check(service.RevalidateSelection(preview, [preview.Choices[0]]) is
            { Status: BrowserTabReviewStatus.Unavailable, Selection: null },
            "missing readback returns no prior selection or preview");

        var excessPrecision = Fixture();
        excessPrecision["CapturedAt"] = "2026-12-01T17:00:00.00000001Z";
        byte[] excessFrame = Protect(excessPrecision);
        current = excessFrame;
        check(service.Preview(Pin(excessFrame)) is { Status: BrowserTabReviewStatus.Unavailable, Preview: null },
            "protected capture time must not be rounded or truncated to the admitted UTC instant");

        foreach (var variant in new Action<JsonObject>[]
        {
            record => record["Scope"] = "SessionRecovery.Preview.LocalCapture.v1",
            record => record["CaptureId"] = Guid.Empty,
            record => record["SourceScopeId"] = Guid.Parse("680162ca-7c06-4070-bfb2-7f60f18eb7b3"),
            record => record["CapturedAt"] = "2026-12-01T17:00:00",
            record => record["CapturedAt"] = "2026-12-01T17:00:00-00:00",
            record => record["CapturedAt"] = "2026-12-01T18:00:00+01:00",
            record => record["CapturedAt"] = at.AddTicks(1).ToString("O"),
            record => record["Tabs"]![0]!["Url"] = "https://reader.test/First?synthetic-secret=discard#fragment",
            record => record["Tabs"]![0]!["Url"] = "https://reader.test/one/../First",
            record => record["Tabs"]![0]!["Url"] = "HTTPS://READER.test:443/First",
            record => record["Tabs"]![0]!["Url"] = "file:///C:/NoFile",
            record => record["Tabs"]![0]!["Title"] = "not an allowed protected field",
            record => ((JsonObject)record["Tabs"]![0]!).Remove("Pinned"),
            record => record["Tabs"]![0]!["Window"] = 0,
            record => record["Tabs"]![0]!["Tab"] = 4,
            record => record["Tabs"]![0] = null,
            record => record["Tabs"] = new JsonArray(Enumerable.Range(1, 257)
                .Select<int, JsonNode?>(i => Tab(1, i, false, "https://reader.test/Unchanged")).ToArray())
        })
        {
            var malformed = Fixture();
            variant(malformed);
            byte[] frame = Protect(malformed);
            current = frame;
            var result = service.Preview(Pin(frame));
            check(result is { Status: BrowserTabReviewStatus.Unavailable, Preview: null } &&
                !result.ToString().Contains("reader.test", StringComparison.Ordinal) && lastClear!.All(x => x == 0),
                "protected but wrong-scope, ambiguous, unprojected or over-limit capture emits no partial preview");
        }

        var zero = Fixture();
        zero["Tabs"] = new JsonArray();
        var emptyFrame = Protect(zero);
        current = emptyFrame;
        var empty = service.Preview(Pin(emptyFrame));
        check(empty is { Status: BrowserTabReviewStatus.Available, Preview.Choices.Count: 0 } &&
            service.RevalidateSelection(empty.Preview!, []).Status == BrowserTabReviewStatus.InvalidSelection,
            "explicit empty protected scope is readable but never grants an empty selection");
        var more = Fixture();
        more["Tabs"] = new JsonArray(Enumerable.Range(1, 33)
            .Select<int, JsonNode?>(i => Tab(1, i, false, "https://reader.test/First")).ToArray());
        byte[] moreFrame = Protect(more);
        current = moreFrame;
        var many = service.Preview(Pin(moreFrame)).Preview!;
        before = reads;
        check(many.Choices.Count == 33 && service.RevalidateSelection(many, many.Choices).Selection is null &&
            reads == before && service.RevalidateSelection(many, Array.AsReadOnly(many.Choices.Take(32).ToArray()))
                .Selection?.Choices.Count == 32,
            "selection cap is 32, never silently truncates and validates the exact cap");

        current = good.ToArray();
        current[52] ^= 1;
        SHA256.HashData(current.AsSpan(0, current.Length - 32), current.AsSpan(current.Length - 32));
        check(service.Preview(Pin(current)) is { Status: BrowserTabReviewStatus.Unavailable, Preview: null },
            "matching outer frame/digest cannot stand in for authenticated inner payload");
        current = JsonSerializer.SerializeToUtf8Bytes(Fixture());
        lastOpen = opens;
        check(service.Preview(Pin(current)).Preview is null && opens == lastOpen,
            "matched plaintext never enters a protected opener");
        current = new byte[2 * 1024 * 1024 + 1];
        check(service.Preview(Pin(current)).Preview is null && opens == lastOpen,
            "oversized stored source is rejected before the protected opener");

        current = good;
        before = reads;
        using var alreadyCancelled = new CancellationTokenSource();
        alreadyCancelled.Cancel();
        try { _ = service.Preview(source, alreadyCancelled.Token); check(false, "pre-cancelled browser preview"); }
        catch (OperationCanceledException) { check(reads == before, "cancelled before lookup calls neither source nor opener"); }

        using var during = new CancellationTokenSource();
        afterOpening = during.Cancel;
        try
        {
            _ = service.RevalidateSelection(preview, [preview.Choices[0]], during.Token);
            check(false, "cancelled before browser selection publishing");
        }
        catch (OperationCanceledException)
        {
            check(lastClear!.All(x => x == 0), "cancellation after protected open clears bytes and publishes no selection");
        }
        finally { afterOpening = null; }
        check(Pin(good) == source, "the exact review never changes caller-owned synthetic protected bytes");
    }
}
