# Retained browser URLs

Both byte-only browser readers use the same HTTP(S) projection. They discard
the whole query and fragment before validating the remaining origin and path.
An unsupported current URL emits no tab URL. Neither reader substitutes another
navigation entry. This step does not admit a profile, approve a target, look
up a host, visit a URL, start a browser or write anything.

The retained input must be a well-formed absolute URL. The authority uses
ordinary ASCII DNS (including round-tripping IDN A-labels), dotted-decimal
IPv4, or bracketed IPv6 without a zone ID. A mixed IPv6 literal's original
dotted tail must be four canonical decimal octets without zero padding, as
in [RFC 3986's IPv4/IPv6 grammar](https://www.rfc-editor.org/rfc/rfc3986.html#section-3.2.2).
An explicit port must use ordinary
decimal digits from 1 to 65535, without leading zeroes. The output can use the
usual lowercase scheme/host, compressed IPv6, omit a default port, or add a
missing root slash. Alternate numeric host spellings, raw Unicode in an
authority, and numeric-looking DNS suffixes are outside this policy.

Paths keep case, repeated slashes and the same retained characters or escaped
bytes. Ordinary raw Unicode paths can become their UTF-8 escapes. Existing
UTF-8 escapes, escaped spaces, and encoded query/fragment characters in a
path can remain. The projector accepts an escaped unreserved character and
its literal spelling as equivalent. It rejects dot segments, unfinished
escapes, and encoded slashes, backslashes, or ASCII control bytes in the
retained path instead of accepting a repaired location.

This is deliberately narrower than the syntaxes accepted by
[the URL Standard](https://url.spec.whatwg.org/#concept-url-parser) or
[RFC 3986](https://www.rfc-editor.org/rfc/rfc3986.html#section-2.3). In
particular, the numeric-host and path exclusions are Session Recovery policy,
not requirements of generic URI syntax. The
[.NET well-formedness check](https://learn.microsoft.com/en-us/dotnet/api/system.uri.iswellformedoriginalstring?view=net-10.0)
is necessary but not sufficient for this projection.

A retained host or path can still be private. Do not log, send, or treat it as
trusted merely because it is well formed. A future restore still needs an
independently admitted source and a fresh review of the exact selected
redacted targets. It must revalidate at the launch boundary and account for
requests and outcomes separately. No browser or restore integration is enabled
by this policy. See the internal [exact protected review contract](Browser-Exact-Review.md).
