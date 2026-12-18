using System.Buffers.Binary;
using System.Security.Cryptography;
using SessionRecovery.Core;

internal static class BrowserOwnedPublisherContracts
{
    private static readonly DateTimeOffset Utc = new(2026, 12, 18, 8, 0, 0, TimeSpan.Zero);
    private static ReadOnlySpan<byte> Canonical =>
        """[{"Window":1,"Tab":2,"Pinned":true,"Url":"https://owned.test/First"},{"Window":1,"Tab":3,"Pinned":false,"Url":"https://owned.test/First"}]"""u8;

    internal static void Run(string scratch, Action<bool, string> check)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP: browser publication fixture requires native Linux or Windows no-replace.");
            return;
        }

        string DirectoryFor(string name)
        {
            string root = Path.Combine(scratch, "browser-publisher-" + name);
            return Directory.CreateDirectory(root).FullName;
        }

        using var cipher = new FixtureCipher();
        string publishedRoot = DirectoryFor("one");
        using var writer = BrowserCapturePublisher.ForContracts(publishedRoot, cipher.Seal, cipher.Open);
        int seals = cipher.SealCount;
        foreach (byte[] invalid in new[]
        {
            """[{"Window":1,"Tab":1,"Pinned":false,"Url":"https://owned.test/path?keep=secret"}]"""u8.ToArray(),
            """[{"Window":1,"Tab":1,"Pinned":false,"Url":"HTTPS://OWNED.TEST/path"}]"""u8.ToArray(),
            """[{"Window":1,"Tab":1,"Pinned":false,"Url":"https://user@owned.test/path"}]"""u8.ToArray(),
            """[{"Window":1,"Tab":1,"Pinned":false,"Url":"https://owned.test/path","Profile":"do not read"}]"""u8.ToArray(),
            """[{"Window":1,"Tab":1,"Pinned":false,"Url":"https://owned.test/path","Url":"https://foreign.test/path"}]"""u8.ToArray(),
            """[{"Window":0,"Tab":1,"Pinned":false,"Url":"https://owned.test/path"}]"""u8.ToArray(),
            """[{"Window":1,"Tab":1,"Pinned":false,"Url":"https://owned.test/A"},{"Window":1,"Tab":1,"Pinned":true,"Url":"https://owned.test/B"}]"""u8.ToArray(),
            """{"BrowserProfile":"actual inputs are out of scope"}"""u8.ToArray(),
            new byte[2 * 1024 * 1024 + 1]
        })
        {
            check(writer.Publish(invalid, Utc).Status == BrowserCapturePublicationStatus.InvalidInput,
                "noncanonical, ambiguous, imported-shaped, or over-budget source bytes are not published");
        }
        check(writer.Publish(Canonical, Utc.ToOffset(TimeSpan.FromHours(2))).Status == BrowserCapturePublicationStatus.InvalidInput &&
            cipher.SealCount == seals && !Directory.EnumerateFileSystemEntries(publishedRoot).Any(),
            "malformed input and implicit UTC conversion stop before any seal or file");
        var published = writer.Publish(Canonical, Utc);
        check(published is { Status: BrowserCapturePublicationStatus.Published, Receipt: not null },
            "owned source receives an exact readback receipt after publication");
        var receipt = published.Receipt!;
        string name = $"browser-capture-{receipt.Source.CaptureId:N}.srse";
        string path = Path.Combine(publishedRoot, name);
        byte[] exactFrame = File.ReadAllBytes(path);
        check(Directory.GetFiles(publishedRoot).Select(Path.GetFileName).SequenceEqual([name]) &&
            receipt.Source.CaptureId != Guid.Empty && receipt.Source.SourceScopeId != Guid.Empty &&
            receipt.Source.CapturedAtUtc == Utc &&
            receipt.Source.StoredSha256 == Convert.ToHexStringLower(SHA256.HashData(exactFrame)) &&
            SnapshotEnvelopeV2.Inspect(exactFrame, out _) == EnvelopeStatus.ProtectedPayload &&
            exactFrame.AsSpan().IndexOf("https://"u8) < 0 && cipher.LastSealInput!.All(b => b == 0) &&
            cipher.LastClear!.All(b => b == 0),
            "only the newly named exact protected frame remains; clear serialization and readback buffers are zeroed");

        var reader = writer.OpenReview(receipt);
        var preview = reader?.Preview(receipt.Source).Preview;
        var selected = preview is not null ? reader!.RevalidateSelection(preview, [preview.Choices[1], preview.Choices[0]]) : default;
        check(preview?.Choices.Count == 2 && selected.Selection?.Choices.Select(x => (x.Window,x.Tab,x.Pinned,x.ExactUrlForReview())).SequenceEqual(
            [(1,3,false,"https://owned.test/First"), (1,2,true,"https://owned.test/First")]) == true &&
            reader!.Preview(receipt.Source with { SourceScopeId = Guid.NewGuid() }).Preview is null,
            "owned receipt feeds the existing exact review and revalidation without allowing any other source");

        using var reopened = BrowserCapturePublisher.ForContracts(publishedRoot, cipher.Seal, cipher.Open);
        string copyRoot = DirectoryFor("copied");
        File.Copy(path, Path.Combine(copyRoot, name));
        using var copied = BrowserCapturePublisher.ForContracts(copyRoot, cipher.Seal, cipher.Open);
        int opens = cipher.OpenCount;
        check(reopened.OpenReview(receipt) is null && copied.OpenReview(receipt) is null &&
            writer.OpenReview(new BrowserCapturePublicationReceipt(receipt.Source)) is null &&
            cipher.OpenCount == opens && writer.Publish(Canonical, Utc).Status == BrowserCapturePublicationStatus.Unavailable,
            "equal ciphertext, reopened directory, forged metadata and another attempt are not publication authority");

        byte[] bad = exactFrame.ToArray();
        bad[bad.Length / 2] ^= 1;
        File.WriteAllBytes(path,bad);
        check(reader!.Preview(receipt.Source).Status == BrowserTabReviewStatus.SourceChanged &&
            reader.RevalidateSelection(preview!, [preview!.Choices[0]]).Selection is null,
            "a later changed record cannot reuse this owned preview or selection");
        File.WriteAllBytes(path,exactFrame);
        writer.Dispose();
        check(reader.Preview(receipt.Source).Preview is null && writer.OpenReview(receipt) is null,
            "disposing the producer retires even an already-issued pinned reader");

        string collidedRoot = DirectoryFor("collision");
        Guid collidedId = Guid.NewGuid();
        string collided = Path.Combine(collidedRoot,$"browser-capture-{collidedId:N}.srse");
        File.WriteAllBytes(collided,exactFrame);
        using var collidingWriter = BrowserCapturePublisher.ForContracts(
            collidedRoot,cipher.Seal,cipher.Open,() => collidedId);
        var collision = collidingWriter.Publish(Canonical,Utc);
        check(collision is { Status: BrowserCapturePublicationStatus.Collision, Receipt: null } &&
            File.ReadAllBytes(collided).SequenceEqual(exactFrame) &&
            collidingWriter.Publish(Canonical,Utc).Status == BrowserCapturePublicationStatus.Unavailable,
            "create-new publication neither adopts nor overwrites a preexisting exact filename and does not retry");

        string cancelledRoot = DirectoryFor("cancel");
        using var cancel = new CancellationTokenSource();
        using var preCommit = BrowserCapturePublisher.ForContracts(cancelledRoot, bytes =>
        {
            var frame = cipher.Seal(bytes);
            cancel.Cancel();
            return frame;
        },cipher.Open);
        bool stopped = false;
        try { preCommit.Publish(Canonical,Utc,cancel.Token); }
        catch (OperationCanceledException) { stopped = true; }
        check(stopped && !Directory.EnumerateFileSystemEntries(cancelledRoot).Any() &&
            cipher.LastSealInput!.All(b=>b==0),
            "cancellation during sealing stops before publication and clears plaintext");

        string lateRoot = DirectoryFor("late");
        using var late = new CancellationTokenSource();
        using var lateWriter = BrowserCapturePublisher.ForContracts(lateRoot,cipher.Seal, frame =>
        {
            late.Cancel();
            return cipher.Open(frame);
        });
        var completed = lateWriter.Publish("[]"u8,Utc,late.Token);
        check(late.IsCancellationRequested && completed is { Status: BrowserCapturePublicationStatus.Published, Receipt: not null } &&
            lateWriter.OpenReview(completed.Receipt)?.Preview(completed.Receipt.Source).Preview?.Choices.Count == 0,
            "known publication readback after cancellation remains exact; authentic empty capture is not failure");

        string uncertainRoot = DirectoryFor("uncertain");
        using var uncertain = BrowserCapturePublisher.ForContracts(uncertainRoot,cipher.Seal,_ => null);
        check(uncertain.Publish(Canonical,Utc) is { Status: BrowserCapturePublicationStatus.Unconfirmed, Receipt: null } &&
            Directory.GetFiles(uncertainRoot,"browser-capture-*.srse").Length == 1 &&
            uncertain.Publish(Canonical,Utc).Status == BrowserCapturePublicationStatus.Unavailable,
            "unavailable postpublication readback does not erase the encrypted file, issue a receipt or retry");

        string substituteRoot = DirectoryFor("substitute");
        using var substituted = BrowserCapturePublisher.ForContracts(substituteRoot, clear =>
        {
            // Same purpose, scope, ID, clock and valid canonical output but
            // deliberately different rows from those supplied to Seal.
            byte[] different = System.Text.Encoding.UTF8.GetBytes(
                System.Text.Encoding.UTF8.GetString(clear).Replace("/First","/Other",StringComparison.Ordinal));
            try { return cipher.Seal(different); }
            finally { CryptographicOperations.ZeroMemory(different); }
        },cipher.Open);
        check(substituted.Publish(Canonical,Utc) is { Status: BrowserCapturePublicationStatus.Unconfirmed, Receipt: null },
            "valid but different protected content cannot receive a receipt for the caller's selected rows");

        var lateResults = new (BrowserTabReviewStatus Status, bool HasPayload)[2];
        for (int mode = 0; mode < lateResults.Length; mode++)
        {
            using var entered = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            bool pause = false;
            using var retiring = BrowserCapturePublisher.ForContracts(DirectoryFor("retiring-" + mode),
                cipher.Seal, frame =>
                {
                    byte[] clear = cipher.Open(frame);
                    if (pause)
                    {
                        entered.Set();
                        if (!resume.Wait(TimeSpan.FromSeconds(8)))
                        {
                            CryptographicOperations.ZeroMemory(clear);
                            throw new TimeoutException("synthetic protected opener was not released");
                        }
                    }
                    return clear;
                });
            var publishedForReview = retiring.Publish(Canonical, Utc);
            var exactReceipt = publishedForReview.Receipt!;
            var delayedReader = retiring.OpenReview(exactReceipt)!;
            bool revalidating = mode == 1;
            var priorReview = revalidating ? delayedReader.Preview(exactReceipt.Source).Preview! : null;
            pause = true;
            var lateResult = Task.Run(() =>
            {
                if (revalidating)
                {
                    var lateChoice = delayedReader.RevalidateSelection(priorReview, [priorReview!.Choices[0]]);
                    return (lateChoice.Status, lateChoice.Selection is not null);
                }
                var latePreview = delayedReader.Preview(exactReceipt.Source);
                return (latePreview.Status, latePreview.Preview is not null);
            });
            try
            {
                check(entered.Wait(TimeSpan.FromSeconds(8)), "protected opener is blocked after exact bytes were already read");
                var retire = Task.Run(retiring.Dispose);
                check(retire.Wait(TimeSpan.FromSeconds(8)),
                    "retiring owned publication does not wait for an in-flight protected opener");
            }
            finally { resume.Set(); }
            lateResults[mode] = lateResult.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            check(cipher.LastClear!.All(x => x == 0), "late protected open does not retain its clear byte buffer");
        }
        check(lateResults[0] == (BrowserTabReviewStatus.Unavailable, false),
            "retiring the owner during protected open prevents late preview publication");
        check(lateResults[1] == (BrowserTabReviewStatus.Unavailable, false),
            "retiring the owner during protected re-open prevents late selection publication");

        // Real competing native calls, not a BCL move or model lock. All paths
        // are generated directly inside a fresh, runner-owned scratch folder.
        string raceRoot = DirectoryFor("race");
        byte[] alternate = cipher.Seal("Another synthetic protected frame"u8.ToArray());
        for (int pair = 0; pair < 24; pair++)
        {
            string left = Path.Combine(raceRoot, $"{pair}-left.part");
            string right = Path.Combine(raceRoot, $"{pair}-right.part");
            string winner = Path.Combine(raceRoot, $"{pair}-winner.srse");
            File.WriteAllBytes(left, exactFrame);
            File.WriteAllBytes(right, alternate);
            using var simultaneous = new Barrier(2);
            Task<BrowserCaptureNoReplace.Result> Try(string staged) => Task.Factory.StartNew(() =>
            {
                if (!simultaneous.SignalAndWait(TimeSpan.FromSeconds(8)))
                    throw new TimeoutException("synthetic native rename contenders did not meet");
                return BrowserCaptureNoReplace.Move(staged, winner);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var outcomes = Task.WhenAll(Try(left), Try(right)).GetAwaiter().GetResult();
            bool leftWon = outcomes[0] == BrowserCaptureNoReplace.Result.Published;
            check(outcomes.Count(x => x == BrowserCaptureNoReplace.Result.Published) == 1 &&
                outcomes.Count(x => x == BrowserCaptureNoReplace.Result.Collision) == 1 &&
                !File.Exists(leftWon ? left : right) &&
                File.ReadAllBytes(winner).SequenceEqual(leftWon ? exactFrame : alternate) &&
                File.ReadAllBytes(leftWon ? right : left).SequenceEqual(leftWon ? alternate : exactFrame),
                "two concurrent native no-replace contenders retain one exact winner and an unchanged encrypted loser");
        }

        if (OperatingSystem.IsLinux())
        {
            string foreign = DirectoryFor("foreign");
            string link = Path.Combine(scratch, "browser-publisher-root-link");
            Directory.CreateSymbolicLink(link, foreign);
            using var nonOrdinary = BrowserCapturePublisher.ForContracts(link,cipher.Seal,cipher.Open);
            check(nonOrdinary.Publish(Canonical,Utc).Status == BrowserCapturePublicationStatus.NotPublished &&
                !Directory.EnumerateFileSystemEntries(foreign).Any(),
                "a linked producer root is refused without writing anything in the foreign directory");
        }
    }

    private sealed class FixtureCipher : IDisposable
    {
        private readonly AesGcm crypto;
        internal byte[]? LastSealInput { get; private set; }
        internal byte[]? LastClear { get; private set; }
        internal int SealCount { get; private set; }
        internal int OpenCount { get; private set; }

        internal FixtureCipher()
        {
            byte[] key=RandomNumberGenerator.GetBytes(32);
            try { crypto = new(key,16); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        internal byte[] Seal(byte[] clear)
        {
            SealCount++;
            LastSealInput=clear;
            var stored=new byte[24+28+clear.Length+32];
            "SRSE\r\n\u001a\n"u8.CopyTo(stored);
            BinaryPrimitives.WriteUInt16LittleEndian(stored.AsSpan(8),2);
            BinaryPrimitives.WriteUInt16LittleEndian(stored.AsSpan(10),24);
            BinaryPrimitives.WriteUInt32LittleEndian(stored.AsSpan(12),1);
            BinaryPrimitives.WriteUInt64LittleEndian(stored.AsSpan(16),(ulong)clear.Length+28);
            RandomNumberGenerator.Fill(stored.AsSpan(24,12));
            crypto.Encrypt(stored.AsSpan(24,12),clear,stored.AsSpan(52,clear.Length),stored.AsSpan(36,16));
            SHA256.HashData(stored.AsSpan(0,stored.Length-32),stored.AsSpan(stored.Length-32));
            return stored;
        }

        internal byte[] Open(ReadOnlyMemory<byte> stored)
        {
            OpenCount++;
            var body=stored.Span[24..^32];
            byte[] clear=new byte[body.Length-28];
            LastClear=clear;
            try { crypto.Decrypt(body[..12],body[28..],body.Slice(12,16),clear); return clear; }
            catch { CryptographicOperations.ZeroMemory(clear); throw; }
        }
        public void Dispose()=>crypto.Dispose();
    }
}
