# Reading current Firefox tabs

This Core increment accepts caller-supplied bytes containing a Mozilla
SessionStore v1 raw LZ4 block. It does not find a Firefox installation/profile,
read a file, export a session, or open a browser or network connection. This is
not a user-facing capture/restore feature and does not make Chromium, Firefox
derivatives, profile selection or the v4.0.1 browser workflows complete.

Mozilla's [SessionStore source](https://searchfox.org/firefox-main/source/browser/components/sessionstore/SessionStore.sys.mjs)
defines format version 1, the open windows and each tab's 1-based current
navigation index. [SessionFile source](https://searchfox.org/firefox-main/source/browser/components/sessionstore/SessionFile.sys.mjs)
uses compressed session I/O; Mozilla's [IOUtils contract](https://searchfox.org/firefox-main/source/dom/chrome-webidl/IOUtils.webidl#959)
documents LZ4 and byte input. The [v4.0.1 reader](https://github.com/Bilalmesk/session-recovery/blob/b4fb7e4be4018389e5ed0174831fc64894f48d0e/src/SessionRecovery.psm1#L707-L772)
confirms the Mozilla container header; the [LZ4 block specification](https://github.com/lz4/lz4/blob/dev/doc/lz4_Block_format.md)
defines raw block behavior. Encrypted or older non-v1 session files are unsupported here. The fixture encodings are all synthetic.

## Projection and intentional limits

- Input and advertised decoded sizes are bounded before decompression, then
  LZ4 lengths, offsets, end-of-block conditions, strict UTF-8, JSON depth,
  duplicate properties, supported format version and window/tab/navigation
  counts are checked. A malformed container or exceeded collection limit
  never returns partial results. Valid empty sessions are distinct from bad
  input, unsupported versions or a limit error. Unusable individual tabs are
  skipped without substituting another page.
- The only per-tab result is window ordinal, tab ordinal, pin flag and a
  restricted HTTP(S) URL. Missing current index means the last entry, as in
  Firefox; an invalid explicit index is not treated as missing. The reader
  refuses records marked private (including ambiguous private flags) or
  closed, skips non-default containers rather than reclassifying them, and
  never visits closed-window lists, saved groups, or unrelated field values
  for URLs. It never reports titles, cookies, form data, referrers,
  raw session content, paths to data files, or profile names.
- The URI's whole query and fragment are removed before URI normalization;
  credential-bearing or ambiguous authorities and file/internal/script/data
  schemes are rejected. See the shared [retained URL policy](Browser-URL-Projection.md). Origins and paths can still be sensitive: keep
  projections in memory until an explicitly scoped storage policy is enabled.
  This is not a guarantee that an arbitrary web path contains no sensitive
  data. Do not log or transmit projected URLs. The reader clears its temporary
  decoded buffer; the caller remains responsible for its input bytes.
- Compared with the legacy version, this slice deliberately omits raw URL
  scanning, history-based fallback, tab restoration, local file URLs, Safe
  (selective query) redaction and profile discovery. The Firefox file reader
  and a future explicit redaction policy must remain separate from launch,
  data storage and profile admission. Validate any eventual launch target
  again at the launch boundary using a fresh user review.

Run the ordinary portable verification at the repository root:
`pwsh -NoProfile -File native/Verify-Preview.ps1 -Mode Portable`. The
contract suite verifies a liblz4-compressed synthetic fixture, malformed and
truncated blocks, ordinals and fields, forbidden origins/schemes and metadata
exclusion. A fresh disposable Windows browser/profile fixture remains required
before integration; no real browser data or live browser is used by these tests.
