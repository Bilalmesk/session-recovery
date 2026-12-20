using System.Security.Cryptography;
using System.Text.Json;

namespace SessionRecovery.Core;

public sealed class KitReview
{
    internal KitReview(LocalCaptureStore.Exchange transfer) => Transfer = transfer;
    internal LocalCaptureStore.Exchange Transfer { get; }
    public int Count => Transfer.Entries.Length;
    public int Rules => Transfer.Exclusions.Length + Transfer.Sites.Length;
    public int Targets => Transfer.Entries.Sum(item => item.Targets.Length);
    public string[] Examples => Transfer.Entries.SelectMany(item => item.Targets)
        .Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
}

public sealed partial class LocalCaptureStore
{
    internal sealed record ExchangeEntry(DateTimeOffset Captured, LocalCaptureTarget[] Targets, DesktopAnnotation? Note, DesktopEnvironment? EnvironmentInfo = null);
    internal sealed record Exchange(int Version, ExchangeEntry[] Entries, string[] Exclusions, string[] Sites);
    private const int KitLimit = 32 * 1024 * 1024;
    private const int HeaderSize = 8+16+12+16;

    internal static byte[] Encode(Exchange items, string? password)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(items,Json);
        if (clear.Length > KitLimit - HeaderSize) throw new InvalidDataException();
        if (password == null) return clear;
        if (password.Length is < 12 or > 256) throw new InvalidDataException();
        var output = new byte[HeaderSize + clear.Length];
        "SRKITCS1"u8.CopyTo(output);
        RandomNumberGenerator.Fill(output.AsSpan(8,28));
        var key = Rfc2898DeriveBytes.Pbkdf2(password,output.AsSpan(8,16),600000,HashAlgorithmName.SHA256,32);
        try
        {
            using var aes = new AesGcm(key,16);
            aes.Encrypt(output.AsSpan(24,12),clear,output.AsSpan(HeaderSize),output.AsSpan(36,16),output.AsSpan(0,36));
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(clear); }
    }

    internal static KitReview Decode(byte[] bytes, string? password)
    {
        if (bytes.Length is < 1 or > KitLimit) throw new InvalidDataException();
        byte[] clear = bytes;
        try
        {
            if (password != null)
            {
                if (bytes.Length <= HeaderSize || !bytes.AsSpan(0,8).SequenceEqual("SRKITCS1"u8) ||
                    password.Length is < 12 or > 256) throw new InvalidDataException();
                var key = Rfc2898DeriveBytes.Pbkdf2(password,bytes.AsSpan(8,16),600000,HashAlgorithmName.SHA256,32);
                try
                {
                    clear = new byte[bytes.Length-HeaderSize];
                    using var aes = new AesGcm(key,16);
                    aes.Decrypt(bytes.AsSpan(24,12),bytes.AsSpan(HeaderSize),bytes.AsSpan(36,16),clear,bytes.AsSpan(0,36));
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            var payload = JsonSerializer.Deserialize<Exchange>(clear,Json);
            if (payload is not { Version: 1, Entries.Length: > 0 and <= DesktopLimit, Exclusions.Length: <= 64, Sites.Length: <= 64 })
                throw new InvalidDataException();
            var review = DesktopPreferences.Fresh().Edit(0,null,null,payload.Exclusions);
            review = review with { Protection = new DesktopProtection { BlockedSites = payload.Sites } };
            review.Validate();
            foreach (var row in payload.Entries)
            {
                if (row == null || row.EnvironmentInfo?.Valid()==false || !TargetsValid(row.Targets) || row.Captured == default || row.Captured.Offset != TimeSpan.Zero ||
                    row.Captured > DateTimeOffset.UtcNow.AddMinutes(2) || row.Targets.Any(t => t.Path.Any(c =>
                        char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                            System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.LineSeparator)))
                    throw new InvalidDataException();
                if (row.Note != null)
                    _ = review.Edit(0, DesktopPreferences.Key(Guid.NewGuid(),new string('0',64)),row.Note);
            }
            return new KitReview(payload);
        }
        finally { if (password != null && !ReferenceEquals(clear,bytes)) CryptographicOperations.ZeroMemory(clear); }
    }

    public static KitReview PreviewKit(string file, string? password)
    {
        if (!LocalCapturePath.IsLocalSyntax(file,LocalCaptureTargetKind.Folder) ||
            !string.Equals(Path.GetExtension(file), password == null ? ".json" : ".srkit",StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(file[..3]).DriveType != DriveType.Fixed) throw new InvalidDataException();
        var bytes = BrowserProfiles.ReadBounded(file,KitLimit);
        try { return Decode(bytes,password); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public int ExportKit(string directory, string? password, Guid? only, string? digest, CancellationToken token)
    {
        if (!IsDesktopTest || !LocalCapturePath.IsLocalSyntax(directory,LocalCaptureTargetKind.Folder) ||
            new DriveInfo(directory[..3]).DriveType != DriveType.Fixed) throw new InvalidDataException();
        LocalCapturePath.CheckOrdinaryPath(directory,false);
        var prefs = DesktopPreferenceStore.ForCurrentUser().Read();
        var entries = new List<ExchangeEntry>();
        foreach (var row in List(token))
        {
            if (only.HasValue && row.Id != only.Value) continue;
            if (row.SourceSha256 == null || only.HasValue && digest != row.SourceSha256) throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            var saved = Read(row.Id,row.SourceSha256) ?? throw new InvalidDataException();
            entries.Add(new(saved.CapturedAt,saved.Targets.ToArray(),prefs.Items.GetValueOrDefault(
                DesktopPreferences.Key(row.Id,row.SourceSha256)),saved.EnvironmentInfo));
        }
        if (entries.Count == 0) throw new InvalidDataException();
        var bytes = Encode(new Exchange(1,entries.ToArray(),only.HasValue ? [] : prefs.Exclusions,
            only.HasValue ? [] : prefs.Protection.BlockedSites),password);
        try
        {
            var path = Path.Combine(directory,$"SessionRecovery-{Guid.NewGuid():N}." + (password == null ? "json" : "srkit"));
            token.ThrowIfCancellationRequested();
            using (var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            if (PreviewKit(path,password).Count != entries.Count) throw new InvalidDataException();
            return entries.Count;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public int ImportKit(KitReview review, bool addRules, CancellationToken token)
    {
        if (!IsDesktopTest) throw new NotSupportedException();
        using var held = CreateCheckpointWriteLease().TryAcquire(token) ?? throw new IOException();
        var settings = DesktopPreferenceStore.ForCurrentUser();
        var prefs = settings.Read();
        var rows = List(token);
        var known = new HashSet<string>();
        string Fingerprint(DateTimeOffset time, IReadOnlyList<LocalCaptureTarget> targets) =>
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { time, targets },Json)));
        foreach (var row in rows.Where(r => r.SourceSha256 != null))
        {
            token.ThrowIfCancellationRequested();
            if (Read(row.Id,row.SourceSha256) is { } saved) known.Add(Fingerprint(saved.CapturedAt,saved.Targets));
        }
        var fresh = review.Transfer.Entries.Where(item => known.Add(Fingerprint(item.Captured,item.Targets))).ToArray();
        if (fresh.Length + Names().Length > MaxCaptures) throw new InvalidDataException();
        var next = prefs.Edit(prefs.Theme,null,null);
        if (addRules)
        {
            next = next with {
                Exclusions = prefs.Exclusions.Union(review.Transfer.Exclusions,StringComparer.OrdinalIgnoreCase).ToArray(),
                Protection = prefs.Protection with { BlockedSites = prefs.Protection.BlockedSites
                    .Union(review.Transfer.Sites,StringComparer.OrdinalIgnoreCase).ToArray() } };
        }
        next.Validate();
        var used = prefs.Items.Values.Select(n => n.Workspace).ToHashSet(StringComparer.OrdinalIgnoreCase);
        token.ThrowIfCancellationRequested();
        foreach (var entry in fresh)
        {
            var result = SaveCore(entry.Targets,entry.Captured,WriterIntent.Manual,CancellationToken.None,true,entry.EnvironmentInfo)
                ?? throw new InvalidDataException();
            if (Read(result.Id,result.SourceSha256) is not { Imported: true }) throw new InvalidDataException();
            if (entry.Note is { } note)
            {
                if (!used.Add(note.Workspace)) note = note with { Workspace = "" };
                next.Items[DesktopPreferences.Key(result.Id,result.SourceSha256)] = note;
            }
        }
        if (fresh.Length > 0 || addRules) settings.Write(next);
        return fresh.Length;
    }
}
