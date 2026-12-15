using System.Buffers.Binary;
using System.Security.Cryptography;
using SessionRecovery.Core;

internal static class EnvelopeContracts
{
    internal static async Task RunAsync(string fixtures, Action<bool, string> check)
    {
        // Independent portable golden-format producer. Its inner bytes use a
        // disposable authenticated test cipher, never Windows DPAPI or app data.
        byte[] json = """
            {"schemaVersion":1,"capturedAt":"2026-12-14T16:00:00Z","stateHash":"fixture",
            "apps":[],"explorer":[],"browsers":[],"extra":{"body":["fictional-sample",null]}}
            """u8.ToArray();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] packed = new byte[12 + 16 + json.Length];
        using var cipher = new AesGcm(key, tagSizeInBytes: 16);
        try
        {
            RandomNumberGenerator.Fill(packed.AsSpan(0, 12));
            cipher.Encrypt(packed.AsSpan(0, 12), json, packed.AsSpan(28), packed.AsSpan(12, 16));
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        byte[] fixture = MakeFrame(packed);
        check(SnapshotEnvelopeV2.Inspect(fixture, out var body) == EnvelopeStatus.ProtectedPayload &&
            body.Span.SequenceEqual(packed), "v2: portable envelope and opaque payload");
        byte[] unpacked = new byte[json.Length];
        try
        {
            cipher.Decrypt(body.Span[..12], body.Span[28..], body.Span.Slice(12, 16), unpacked);
            check(unpacked.SequenceEqual(json), "v2: portable synthetic byte-for-byte body round trip");
        }
        finally { CryptographicOperations.ZeroMemory(unpacked); }

        check(fixture.AsSpan().IndexOf("fictional-sample"u8) < 0, "v2: no readable sample data in fixture");
        check(Status("{}"u8.ToArray()) == EnvelopeStatus.NotEnvelope &&
            Status("SRDP1\u0000"u8.ToArray()) == EnvelopeStatus.NotEnvelope, "v2: legacy inputs not mistaken for envelope");

        foreach (int point in new[] { 8, 10, 16, 24, fixture.Length - 33, fixture.Length - 1 })
        {
            var corrupted = fixture.ToArray();
            corrupted[point] ^= 0x01;
            check(SnapshotEnvelopeV2.Inspect(corrupted, out var rejected) == EnvelopeStatus.Corrupt && rejected.IsEmpty,
                "v2: bitrot in header, authenticated body, or digest rejected");
        }
        check(Status(fixture[..23]) == EnvelopeStatus.Corrupt && Status(fixture[..^1]) == EnvelopeStatus.Corrupt
            && Status([..fixture, 1]) == EnvelopeStatus.Corrupt, "v2: truncated and trailing bytes refused");
        check(Status(MakeFrame(packed, version: 3)) == EnvelopeStatus.UnsupportedVersion, "v2: unsupported future framing");
        check(Status(MakeFrame(packed, protection: 0)) == EnvelopeStatus.UnsupportedProtection,
            "v2: no unprotected flag or downgrade");
        check(Status(MakeFrame(packed, protection: 2)) == EnvelopeStatus.UnsupportedProtection,
            "v2: unsupported protection mode cannot silently fall back");
        check(Status(MakeFrame(packed, header: 25)) == EnvelopeStatus.Corrupt, "v2: fixed header length");
        check(Status(MakeFrame(packed, declaredLength: 0)) == EnvelopeStatus.Corrupt, "v2: refuse empty payload");
        check(Status(MakeFrame(packed, declaredLength: 1000)) == EnvelopeStatus.Corrupt,
            "v2: refuse mismatch between encoded and actual length");
        check(Status(MakeFrame(packed, declaredLength: ulong.MaxValue)) == EnvelopeStatus.SizeLimit,
            "v2: absurd declared length rejected without allocation");

        if (OperatingSystem.IsWindows())
        {
            var dpapi = SnapshotEnvelopeV2.Seal(json);
            check(Status(dpapi) == EnvelopeStatus.ProtectedPayload &&
                dpapi.AsSpan().IndexOf("fictional-sample"u8) < 0, "v2: actual CurrentUser DPAPI envelope");
            var result = SnapshotEnvelopeV2.Open(dpapi, out var plaintext);
            try
            {
                check(result == EnvelopeStatus.Opened && plaintext is not null && plaintext.SequenceEqual(json),
                    "v2: actual Windows DPAPI recovered exact JSON bytes");
            }
            finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }

            var otherPurpose = ProtectedData.Protect(json.AsSpan(), DataProtectionScope.CurrentUser,
                "SessionRecovery.Snapshot.v1"u8);
            try
            {
                check(SnapshotEnvelopeV2.Open(MakeFrame(otherPurpose), out var blocked) == EnvelopeStatus.CannotUnprotect
                    && blocked is null, "v2: unrelated DPAPI purpose cannot release contents even with good checksum");
            }
            finally { CryptographicOperations.ZeroMemory(otherPurpose); }

            try
            {
                SnapshotEnvelopeV2.Seal("[]"u8);
                throw new InvalidOperationException("Expected non-object JSON to be rejected.");
            }
            catch (ArgumentException) { check(true, "v2: writing a non-object body is rejected"); }
        }
        else
        {
            check(SnapshotEnvelopeV2.Open(fixture, out var clear) == EnvelopeStatus.PlatformUnavailable && clear is null,
                "v2: no substitute decryptor on non-Windows");
            try
            {
                SnapshotEnvelopeV2.Seal(json);
                throw new InvalidOperationException("Expected sealing to require Windows.");
            }
            catch (PlatformNotSupportedException) { check(true, "v2: no unprotected encoder on non-Windows"); }
            Console.WriteLine("SKIP: v2 Windows DPAPI seal/open requires Windows.");
        }

        // A recovery directory is created only under the contract runner's new
        // temporary root. This writer is a fault simulator, not product code.
        var root = Directory.CreateDirectory(Path.Combine(fixtures, "v2")).FullName;
        var legacy = Path.Combine(root, "session-legacy.json");
        File.WriteAllBytes(legacy, json);
        var protectedTarget = Path.Combine(root, "session-next.srs2");
        var half = Stage(root, fixture.AsSpan(0, fixture.Length / 2));
        check(!File.Exists(protectedTarget) && Status(File.ReadAllBytes(half)) == EnvelopeStatus.Corrupt,
            "v2: interruption during staging leaves no visible capture");
        var staged = Stage(root, fixture);
        check(!File.Exists(protectedTarget) && Status(File.ReadAllBytes(staged)) == EnvelopeStatus.ProtectedPayload &&
            !Directory.EnumerateFiles(root, "session-*.srs2").Any(), "v2: fully flushed orphan is not adopted");
        File.Move(staged, protectedTarget, overwrite: false);
        check(!File.Exists(staged) && fixture.SequenceEqual(File.ReadAllBytes(protectedTarget)),
            "v2: complete stage becomes visible after commit only");

        var alternative = MakeFrame([..packed[..^1], (byte)(packed[^1] ^ 1)]);
        var collision = Stage(root, alternative);
        check(!TryCommit(collision, protectedTarget) && File.Exists(collision) &&
            fixture.SequenceEqual(File.ReadAllBytes(protectedTarget)), "v2: filename collision preserves earlier snapshot");
        var left = Stage(root, fixture);
        var right = Stage(root, alternative);
        var race = Path.Combine(root, "session-race.srs2");
        bool[] contenders = await Task.WhenAll(Task.Run(() => TryCommit(left, race)), Task.Run(() => TryCommit(right, race)));
        var committed = File.ReadAllBytes(race);
        check(contenders.Count(x => x) == 1 && committed.SequenceEqual(contenders[0] ? fixture : alternative),
            "v2: concurrent same-name commits have one exact winner");
        var baseline = await new SnapshotReader().LoadAsync(root);
        check(baseline.Rows.Count == 1 && baseline.Rows[0].FileName == "session-legacy.json" &&
            json.SequenceEqual(File.ReadAllBytes(legacy)), "v2: legacy reader and original bytes remain unchanged");
    }

    private static EnvelopeStatus Status(byte[] bytes) => SnapshotEnvelopeV2.Inspect(bytes, out _);

    private static byte[] MakeFrame(ReadOnlySpan<byte> opaque, ushort version = 2, ushort header = 24,
        uint protection = 1, ulong? declaredLength = null)
    {
        var frame = new byte[24 + opaque.Length + 32];
        "SRSE\r\n\u001a\n"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), version);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(10), header);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), protection);
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(16), declaredLength ?? (ulong)opaque.Length);
        opaque.CopyTo(frame.AsSpan(24));
        SHA256.HashData(frame.AsSpan(0, frame.Length - 32)).CopyTo(frame, frame.Length - 32);
        return frame;
    }

    private static string Stage(string root, ReadOnlySpan<byte> body)
    {
        var temporary = Path.Combine(root, $".pending-{Guid.NewGuid():N}.tmp");
        using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(body);
        stream.Flush(flushToDisk: true);
        return temporary;
    }

    private static bool TryCommit(string stage, string destination)
    {
        try { File.Move(stage, destination, overwrite: false); return true; }
        catch (IOException) when (File.Exists(destination)) { return false; }
    }
}
