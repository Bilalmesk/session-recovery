using System.Buffers;
using System.Globalization;
using System.Text;

namespace SessionRecovery.Core;

internal enum BrowserSessionReadStatus { Parsed, Unsupported, Invalid, LimitExceeded }

// Deliberately not a record: the default diagnostic string must not contain URLs.
internal sealed class BrowserSessionTab(int windowOrdinal, int tabOrdinal, bool pinned, string url)
{
    public int WindowOrdinal { get; } = windowOrdinal;
    public int TabOrdinal { get; } = tabOrdinal;
    public bool Pinned { get; } = pinned;
    public string Url { get; } = url;
}

internal sealed record BrowserSessionReadResult(BrowserSessionReadStatus Status, IReadOnlyList<BrowserSessionTab> Tabs);

internal static class BrowserSessionUrl
{
    internal const int MaxUrlLength = 4096;

    // A conservative comparison/review candidate for the byte readers. This
    // is not a launch allowlist and makes no network or trust decision.
    public static bool TryProject(string? input, out string url)
    {
        url = "";
        if (input is null || input.Length == 0 || input.Length > MaxUrlLength) return false;
        var source = input.AsSpan();
        var cut = source.IndexOfAny('?', '#');
        if (cut >= 0) source = source[..cut];
        var pathUrl = source.ToString();
        var schemeEnd = pathUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
            : pathUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
        if (schemeEnd == 0 || source.Length <= schemeEnd) return false;

        foreach (var c in source)
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '"' or '<' or '>') return false;

        var tail = source[schemeEnd..];
        int slash = tail.IndexOf('/');
        var authority = slash < 0 ? tail : tail[..slash];
        var path = slash < 0 ? "/" : tail[slash..];
        if (authority.IsEmpty || authority.IndexOfAny('@', '%') >= 0 ||
            !Uri.TryCreate(pathUrl, UriKind.Absolute, out var candidate) || !candidate.IsWellFormedOriginalString() ||
            !string.IsNullOrEmpty(candidate.UserInfo) || !OrdinaryAuthority(authority, candidate) ||
            !PreservesPath(path, candidate.AbsolutePath))
            return false;

        var clean = candidate.GetLeftPart(UriPartial.Path);
        if (clean.Length > MaxUrlLength) return false;
        url = clean;
        return true;
    }

    private static bool OrdinaryAuthority(ReadOnlySpan<char> authority, Uri candidate)
    {
        ReadOnlySpan<char> port;
        if (authority[0] == '[')
        {
            int bracket = authority.IndexOf(']');
            if (bracket <= 1 || candidate.HostNameType != UriHostNameType.IPv6) return false;
            var literal = authority[1..bracket];
            if (literal.Contains('.'))
            {
                // Uri can silently normalize a zero-padded final octet
                // of a mixed address. Check the original dotted spelling.
                int colon = literal.LastIndexOf(':');
                if (colon < 0 || !CanonicalDottedQuad(literal[(colon + 1)..])) return false;
            }
            port = authority[(bracket + 1)..];
        }
        else
        {
            int colon = authority.IndexOf(':');
            var host = colon < 0 ? authority : authority[..colon];
            port = colon < 0 ? [] : authority[colon..];
            // The IPv4 spelling must not be interpreted as a different
            // address by accepting a legacy or abbreviated numeric form.
            if (candidate.HostNameType == UriHostNameType.IPv4)
            {
                if (!host.Equals(candidate.Host, StringComparison.Ordinal)) return false;
            }
            else if (candidate.HostNameType != UriHostNameType.Dns || !OrdinaryDns(host) ||
                !host.Equals(candidate.Host, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return port.IsEmpty ? candidate.IsDefaultPort :
            port.Length is >= 2 and <= 6 && port[0] == ':' && port[1] is >= '1' and <= '9' &&
            int.TryParse(port[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int numeric) &&
            numeric is > 0 and <= 65535 && numeric == candidate.Port;
    }

    private static bool CanonicalDottedQuad(ReadOnlySpan<char> tail)
    {
        for (int part = 0; part < 4; part++)
        {
            int dot = tail.IndexOf('.');
            if ((dot < 0) != (part == 3)) return false;
            var octet = dot < 0 ? tail : tail[..dot];
            if (octet.Length is < 1 or > 3 || (octet.Length > 1 && octet[0] == '0')) return false;
            int value = 0;
            foreach (char digit in octet)
            {
                if (!char.IsAsciiDigit(digit)) return false;
                value = value * 10 + digit - '0';
            }
            if (value > 255) return false;
            if (dot >= 0) tail = tail[(dot + 1)..];
        }
        return true;
    }

    private static bool OrdinaryDns(ReadOnlySpan<char> host)
    {
        if (host.Length is < 1 or > 253) return false;
        while (true)
        {
            int dot = host.IndexOf('.');
            var label = dot < 0 ? host : host[..dot];
            if (label.Length is < 1 or > 63 ||
                !char.IsAsciiLetterOrDigit(label[0]) || !char.IsAsciiLetterOrDigit(label[^1]))
                return false;
            foreach (char c in label)
                if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
            if (label.StartsWith("xn--", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var idn = new IdnMapping { UseStd3AsciiRules = true };
                    if (!label.Equals(idn.GetAscii(idn.GetUnicode(label.ToString())), StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                catch (ArgumentException) { return false; }
            }
            // Restrict DNS suffixes to start with a letter rather than leave
            // a numeric-looking final component to different URL parsers.
            if (dot < 0) return char.IsAsciiLetter(label[0]);
            host = host[(dot + 1)..];
        }
    }

    private static bool PreservesPath(ReadOnlySpan<char> source, ReadOnlySpan<char> escaped)
    {
        int read = 0, written = 0, dots = 0;
        bool nonDot = false;
        Span<byte> utf8 = stackalloc byte[4];
        while (read < source.Length)
        {
            char ch = source[read];
            if (ch == '%')
            {
                if (!TryEscape(source[read..], out byte value) ||
                    value is < 32 or 127 or (byte)'/' or (byte)'\\') return false;

                if (TryEscape(escaped[written..], out byte existing) && existing == value)
                    written += 3;
                else if (Unreserved(value) && written < escaped.Length && escaped[written] == (char)value)
                    written++;
                else return false;

                if (value == (byte)'.') dots++;
                else nonDot = true;
                read += 3;
            }
            else if (char.IsAscii(ch))
            {
                if (written == escaped.Length || escaped[written++] != ch) return false;
                read++;
                if (ch == '/')
                {
                    if (!nonDot && dots is 1 or 2) return false;
                    (dots, nonDot) = (0, false);
                }
                else if (ch == '.') dots++;
                else nonDot = true;
            }
            else
            {
                if (Rune.DecodeFromUtf16(source[read..], out var rune, out int used) != OperationStatus.Done)
                    return false;
                int count = rune.EncodeToUtf8(utf8);
                foreach (byte value in utf8[..count])
                {
                    if (!TryEscape(escaped[written..], out byte existing) || existing != value) return false;
                    written += 3;
                }
                nonDot = true;
                read += used;
            }
        }
        return written == escaped.Length && (nonDot || dots is not (1 or 2));
    }

    private static bool Unreserved(byte value) => value is >= (byte)'A' and <= (byte)'Z'
        or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9'
        or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~';

    private static bool TryEscape(ReadOnlySpan<char> value, out byte decoded)
    {
        static int Hex(char ch) => ch is >= '0' and <= '9' ? ch - '0'
            : ch is >= 'a' and <= 'f' ? ch - 'a' + 10
            : ch is >= 'A' and <= 'F' ? ch - 'A' + 10 : -1;
        decoded = 0;
        if (value.Length < 3 || value[0] != '%') return false;
        int high = Hex(value[1]), low = Hex(value[2]);
        if (high < 0 || low < 0) return false;
        decoded = (byte)((high << 4) | low);
        return true;
    }
}
