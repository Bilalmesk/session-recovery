using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Unicode;

namespace SessionRecovery.Core;

internal enum EnvelopeStatus
{
    NotEnvelope, Corrupt, UnsupportedVersion, UnsupportedProtection, SizeLimit,
    ProtectedPayload, PlatformUnavailable, CannotUnprotect, Opened
}

/// <summary>
/// Prototype only; no callers in the application. Frames a UTF-8 JSON object
/// using mandatory Windows CurrentUser DPAPI and an independent stored digest.
/// An open envelope does not prove trusted provenance or authorize restoration.
/// </summary>
internal static class SnapshotEnvelopeV2
{
    private static ReadOnlySpan<byte> Magic => "SRSE\r\n\u001a\n"u8;
    private static ReadOnlySpan<byte> Entropy => "SessionRecovery.Snapshot.v2"u8;
    internal const int MaxPayloadBytes = 64 * 1024 * 1024;
    internal const int HeaderBytes = 24;
    internal const int DigestBytes = 32;

    internal static byte[] Seal(ReadOnlySpan<byte> json)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!IsJsonObject(json)) throw new ArgumentException("Expected a bounded UTF-8 JSON object.");
        var protectedBody = ProtectedData.Protect(json, DataProtectionScope.CurrentUser, Entropy);
        try { return FrameProtectedBody(protectedBody); }
        finally { CryptographicOperations.ZeroMemory(protectedBody); }
    }

    // Caller owns and must clear the output. No decrypted body ever reaches disk.
    internal static EnvelopeStatus Open(ReadOnlyMemory<byte> stored, out byte[]? json)
    {
        json = null;
        var status = Inspect(stored, out var body);
        if (status != EnvelopeStatus.ProtectedPayload) return status;
        if (!OperatingSystem.IsWindows()) return EnvelopeStatus.PlatformUnavailable;

        byte[] clear;
        try { clear = ProtectedData.Unprotect(body.Span, DataProtectionScope.CurrentUser, Entropy); }
        catch (CryptographicException) { return EnvelopeStatus.CannotUnprotect; }

        if (!IsJsonObject(clear))
        {
            CryptographicOperations.ZeroMemory(clear);
            return EnvelopeStatus.Corrupt;
        }

        json = clear;
        return EnvelopeStatus.Opened;
    }

    // Only Seal can frame an actual capture. It supplies DPAPI output, not JSON.
    private static byte[] FrameProtectedBody(ReadOnlySpan<byte> protectedBody)
    {
        if (protectedBody.Length is <= 0 or > MaxPayloadBytes)
            throw new ArgumentException("Invalid protected body size.");
        var result = new byte[HeaderBytes + protectedBody.Length + DigestBytes];
        var frame = result.AsSpan();
        Magic.CopyTo(frame);
        BinaryPrimitives.WriteUInt16LittleEndian(frame[8..], 2); // envelope version
        BinaryPrimitives.WriteUInt16LittleEndian(frame[10..], HeaderBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(frame[12..], 1); // CurrentUser DPAPI
        BinaryPrimitives.WriteUInt64LittleEndian(frame[16..], (ulong)protectedBody.Length);
        protectedBody.CopyTo(frame[HeaderBytes..]);
        SHA256.HashData(frame[..^DigestBytes], frame[^DigestBytes..]);
        return result;
    }

    internal static EnvelopeStatus Inspect(ReadOnlyMemory<byte> stored, out ReadOnlyMemory<byte> protectedBody)
    {
        protectedBody = default;
        var frame = stored.Span;
        if (!frame.StartsWith(Magic)) return EnvelopeStatus.NotEnvelope;
        if (frame.Length < HeaderBytes + DigestBytes + 1) return EnvelopeStatus.Corrupt;
        if (frame.Length > HeaderBytes + DigestBytes + MaxPayloadBytes) return EnvelopeStatus.SizeLimit;

        Span<byte> expected = stackalloc byte[DigestBytes];
        SHA256.HashData(frame[..^DigestBytes], expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, frame[^DigestBytes..]))
            return EnvelopeStatus.Corrupt;

        if (BinaryPrimitives.ReadUInt16LittleEndian(frame[8..]) != 2)
            return EnvelopeStatus.UnsupportedVersion;
        if (BinaryPrimitives.ReadUInt16LittleEndian(frame[10..]) != HeaderBytes)
            return EnvelopeStatus.Corrupt;
        if (BinaryPrimitives.ReadUInt32LittleEndian(frame[12..]) != 1)
            return EnvelopeStatus.UnsupportedProtection;
        var length = BinaryPrimitives.ReadUInt64LittleEndian(frame[16..]);
        if (length > MaxPayloadBytes) return EnvelopeStatus.SizeLimit;
        if (length == 0 || length != (ulong)(frame.Length - HeaderBytes - DigestBytes))
            return EnvelopeStatus.Corrupt;

        protectedBody = stored.Slice(HeaderBytes, (int)length);
        return EnvelopeStatus.ProtectedPayload;
    }

    private static bool IsJsonObject(ReadOnlySpan<byte> json)
    {
        if (json.Length is <= 0 or > MaxPayloadBytes || !Utf8.IsValid(json) ||
            json.StartsWith(System.Text.Encoding.UTF8.Preamble))
            return false;

        // Read validation only; do not build or retain a second plaintext buffer.
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 64 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
            reader.Skip();
            return reader.TokenType == JsonTokenType.EndObject && !reader.Read();
        }
        catch (JsonException) { return false; }
    }
}
