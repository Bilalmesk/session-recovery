using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SessionRecovery.Core;

public sealed partial class LocalCaptureStore
{
    private sealed record Packed(int StudioBrotli,byte[] Content);
    internal static byte[] Pack(byte[] source)
    {
        if(source.Length>MaxStored) throw new IOException();
        byte[] buffer=new byte[source.Length];
        try
        {
            if(!BrotliEncoder.TryCompress(source,buffer,out int count,4,20)) return source;
            var portion=buffer.AsSpan(0,count).ToArray();
            try
            {
                var candidate=JsonSerializer.SerializeToUtf8Bytes(new Packed(source.Length,portion),Json);
                if(candidate.Length<source.Length) return candidate;
                CryptographicOperations.ZeroMemory(candidate);
                return source;
            }
            finally { CryptographicOperations.ZeroMemory(portion); }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }
    internal static byte[] Unpack(byte[] input)
    {
        if(!input.AsSpan().StartsWith("{\"StudioBrotli\":"u8)) return input;
        var packed=JsonSerializer.Deserialize<Packed>(input,Json);
        if(packed is not {StudioBrotli:>0 and <=MaxStored,Content.Length:>0 and <=MaxStored}) throw new IOException();
        var output=new byte[packed.StudioBrotli];
        try
        {
            using var decoder=new BrotliDecoder();
            if(decoder.Decompress(packed.Content,output,out int used,out int written)!=System.Buffers.OperationStatus.Done ||
                written!=output.Length || used!=packed.Content.Length) throw new IOException();
            return output;
        }
        catch { CryptographicOperations.ZeroMemory(output); throw; }
        finally {CryptographicOperations.ZeroMemory(packed.Content);}
    }

    private byte[] SealRecord(byte[] source)
    {
        if(!IsDesktopTest || !OperatingSystem.IsWindows() ||
            !string.Equals(root,CaptureProfilePaths.ForCurrentWindowsUser(CaptureDataProfile.DesktopTest).Captures,StringComparison.OrdinalIgnoreCase) ||
            !DesktopPreferenceStore.ForCurrentUser().Read().Protection.Compress) return seal(source);
        var packed=Pack(source);
        try { return seal(packed); }
        finally { if(!ReferenceEquals(packed,source)) CryptographicOperations.ZeroMemory(packed); }
    }
}
