using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

public sealed record DesktopAnnotation(bool Pinned, string Workspace, string Note);
public sealed record DesktopPreferences(int Revision, int Theme, Dictionary<string, DesktopAnnotation> Items)
{
    public DesktopProtection Protection { get; init; } = new();
    public int Palette { get; init; }
    public int Language { get; init; }
    public string[] SleepKeys { get; init; } = [];
    public string? UndoKey { get; init; }
    public string[] Exclusions { get; init; } = [];
    public static DesktopPreferences Fresh() => new(0, 0, new()) { Protection=new DesktopProtection { Browser=1 } };
    public static string Key(Guid id, string digest) => $"{id:N}-{digest.ToUpperInvariant()}";
    public DesktopPreferences Edit(int theme, string? key, DesktopAnnotation? annotation, string[]? exclusions = null)
    {
        var items = new Dictionary<string, DesktopAnnotation>(Items);
        if (key is not null && annotation is not null)
        {
            if (annotation == new DesktopAnnotation(false, "", "")) items.Remove(key);
            else items[key] = annotation;
        }
        var next = this with { Revision = checked(Revision + 1), Theme = theme, Items = items,
            Exclusions = (exclusions ?? Exclusions).ToArray() };
        next.Validate();
        return next;
    }

    internal void Validate()
    {
        if (Palette is < 0 or > 14 || Language is < 0 or > 9 || SleepKeys is not {Length: <= 3} ||
            SleepKeys.Any(key=>key is not {Length:97})) throw new InvalidDataException();
        if (Protection is null || !Protection.Valid || UndoKey is not null &&
            (UndoKey.Length != 97 || UndoKey[32] != '-' || !Guid.TryParseExact(UndoKey[..32], "N", out var undo) ||
            !UndoKey[33..].All(char.IsAsciiHexDigit) || Key(undo, UndoKey[33..]) != UndoKey))
            throw new InvalidDataException();
        if (Revision is < 1 or > 4096 || Theme is < 0 or > 2 || Items is null || Items.Count > 256)
            throw new InvalidDataException();
        if (Exclusions is null || Exclusions.Length > 64 ||
            Exclusions.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Exclusions.Length ||
            Exclusions.Any(x => !Valid(x, 1024) || !ValidRule(x)))
            throw new InvalidDataException();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, item) in Items)
        {
            if (key.Length != 97 || key[32] != '-' || !Guid.TryParseExact(key[..32], "N", out var id) ||
                id == Guid.Empty || !key[33..].All(char.IsAsciiHexDigit) || Key(id, key[33..]) != key ||
                item is null || !Valid(item.Workspace, 64) || !Valid(item.Note, 500) ||
                (item.Workspace.Length != 0 && !names.Add(item.Workspace)))
                throw new InvalidDataException();
        }
    }

    private static bool ValidRule(string rule) =>
        LocalCapturePath.IsLocalSyntax(rule, LocalCaptureTargetKind.Folder) ||
        (!rule.Contains('\\') && rule.Length > 4 &&
            LocalCapturePath.IsLocalSyntax(@"C:\" + rule, LocalCaptureTargetKind.Application));

    internal bool Excludes(LocalCaptureTarget target)
    {
        const StringComparison match = StringComparison.OrdinalIgnoreCase;
        foreach (var rule in Exclusions)
        {
            if (rule.Contains('\\'))
            {
                if (target.Path.Equals(rule, match) ||
                    target.Path.StartsWith(rule.EndsWith('\\') ? rule : rule + "\\", match)) return true;
            }
            else if (target.Kind == LocalCaptureTargetKind.Application &&
                target.Path[(target.Path.LastIndexOf('\\') + 1)..].Equals(rule, match)) return true;
        }
        return false;
    }

    private static bool Valid(string? value, int limit) => value is not null && value.Length <= limit &&
        value.Trim() == value && !value.Any(c => char.IsControl(c) ||
            char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator);
}

public sealed class StaleDesktopPreferencesException : IOException
{
    internal StaleDesktopPreferencesException() : base("Stale preferences.") { }
}

// Every revision is a new, current-user protected file. No fallback to another channel.
public sealed class DesktopPreferenceStore
{
    private const string Purpose = "SessionRecovery.DesktopTest.Preferences.v1";
    private sealed record Frame(string Scope, DesktopPreferences Data);
    private const int Limit = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 8, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly string root;
    private readonly Func<byte[], byte[]> protect;
    private readonly Func<byte[], byte[]?> unprotect;

    internal DesktopPreferenceStore(string directory, Func<byte[], byte[]> seal, Func<byte[], byte[]?> open) =>
        (root, protect, unprotect) = (directory, seal, open);

    public static DesktopPreferenceStore ForCurrentUser()
    {
        var paths = CaptureProfilePaths.ForCurrentWindowsUser(CaptureDataProfile.DesktopTest);
        return new(Path.Combine(Path.GetDirectoryName(paths.Captures)!, "Preferences"),
            clear => SnapshotEnvelopeV2.Seal(clear),
            frame => SnapshotEnvelopeV2.Open(frame, out var clear) == EnvelopeStatus.Opened ? clear : null);
    }

    private string FileName(int revision) => Path.Combine(root, FormattableString.Invariant($"preferences-{revision:D4}.srp"));

    public DesktopPreferences Read()
    {
        LocalCapturePath.CheckOrdinaryPath(root, true);
        if (!Directory.Exists(root)) return DesktopPreferences.Fresh();
        int last = 0, count = 0;
        foreach (var file in Directory.EnumerateFiles(root, "preferences-*.srp"))
        {
            if (++count > 4096 || !int.TryParse(Path.GetFileNameWithoutExtension(file).AsSpan(12), out int n) ||
                n < 1 || n > 4096 || file != FileName(n)) throw new InvalidDataException();
            last = Math.Max(last, n);
        }
        if (count != last) throw new InvalidDataException();
        if (last == 0) return DesktopPreferences.Fresh();
        var path = FileName(last);
        LocalCapturePath.CheckOrdinaryPath(path, false);
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > Limit) throw new InvalidDataException();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        var plain = unprotect(bytes) ?? throw new InvalidDataException();
        try
        {
            var frame = JsonSerializer.Deserialize<Frame>(plain, Options);
            if (frame?.Scope != Purpose || frame.Data?.Revision != last) throw new InvalidDataException();
            frame.Data!.Validate();
            return frame.Data;
        }
        catch (JsonException) { throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    // A caller coordinating another explicit settings side effect may
    // preflight this exact proposed revision while holding the writer lease.
    // This does not reserve or write anything; Write checks again.
    public void VerifyWriteCandidate(DesktopPreferences next)
    {
        next.Validate();
        if (Read().Revision != next.Revision - 1) throw new StaleDesktopPreferencesException();
    }

    public void Write(DesktopPreferences next)
    {
        VerifyWriteCandidate(next);
        Directory.CreateDirectory(root);
        LocalCapturePath.CheckOrdinaryPath(root, false);
        var path = FileName(next.Revision);
        var temp = Path.Combine(root, $"{Guid.NewGuid():N}.partial");
        var plain = JsonSerializer.SerializeToUtf8Bytes(new Frame(Purpose, next), Options);
        byte[] sealedBytes;
        try { sealedBytes = protect(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        if (sealedBytes.Length is < 1 or > Limit) throw new InvalidDataException();
        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(sealedBytes);
            output.Flush(true);
        }
        LocalCapturePath.CheckOrdinaryPath(temp, false);
        File.Move(temp, path, overwrite: false);
    }
}
