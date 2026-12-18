# Reading current Chromium tabs

This byte-only Core reader handles little-endian, unencrypted **SNSS v3**
written by Chromium SessionService on Windows x64. It does not discover a
browser or profile, read files, open URLs/apps, recover recently closed tabs,
look at history, handle credentials, or implement browser restoration.

## Protocol references

Chromium revision [a1b4fefb33eb90](https://github.com/chromium/chromium/commit/a1b4fefb33eb905eea8adbeca33c8528602687e1):
[storage header/marker](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/components/sessions/core/command_storage_backend.cc#L46-L68),
[record framing](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/components/sessions/core/session_command.cc),
[window definitions](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/components/sessions/core/session_types.h),
[commands and payloads](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/components/sessions/core/session_service_commands.cc),
[navigation command](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/components/sessions/core/base_session_service_commands.cc),
[navigation fields](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/components/sessions/core/serialized_navigation_entry.cc)
and [Pickle primitives](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/base/pickle.cc).
The [v4.0.1 parser](https://github.com/Bilalmesk/session-recovery/blob/b4fb7e4be4018389e5ed0174831fc64894f48d0e/src/SessionRecovery.psm1#L345-L705)
provides compatibility context but also guessed adjacent navigation after
missing selections and rescued partial inputs. This independently written
projection does neither.

## Admission and limits

- SNSS header/version or a normal window type does **not** prove a regular
  profile. Chromium's [factory](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/chrome/browser/sessions/session_service_factory.cc#L63-L70)
  only uses the original profile for its regular SessionService, and
  [that selection returns no off-the-record profile](https://github.com/chromium/chromium/blob/a1b4fefb33eb905eea8adbeca33c8528602687e1/chrome/browser/profiles/profile_selections.h#L24-L32). The
  consumer must separately establish that its bytes come from that regular
  SessionService (not an OTR profile, recently closed Tabs service, imported
  blob of unknown provenance or browser fork with an unaudited format). In
  this slice there is no production caller and only synthetic fixtures pass
  that admission. Unknown or private contexts return Unsupported without
  parsing bytes. Do not infer provenance from a filename alone.
- Requires exactly one empty record 255 as the complete initial-state
  marker, and also validates the framing of later records. Only reviewed
  commands are accepted; opaque commands that cannot affect the projection are
  skipped by frame length. Unsupported versions (including encrypted v5) and
  unknown command IDs are refused; truncation or a malformed relevant
  command cannot return a partially reconstructed session.
- Limits: 8 MiB input, 32,768 commands, 128 windows, 4,096 tabs and 256
  remembered navigation slots per tab. Close-window and close-tab records
  never permit that ID to reappear. Exact selected navigation is shifted
  through pruning; if an active page was removed or not stored, that tab
  contributes no URL. Explicit ordinary windows and valid visual positions
  are required. App/extension, popup and DevTools windows/tabs and POST
  navigations are excluded.
- Raw IDs are not projected; resulting one-based window and tab ranks
  preserve the audited ordering (window ID, visual tab index, tab ID).
  Only the final selected entry ever has its URL decoded. HTTP(S) only;
  authority credentials rejected and entire query/fragment removed with the
  same [retained URL policy](Browser-URL-Projection.md) as Firefox. Titles, internal session fields, browser auth
  state and navigation history never enter the output. Host/path remain
  sensitive; no network or persistence is part of this component.

Run the usual portable suites via
`pwsh -NoProfile -File native/Verify-Preview.ps1 -Mode Portable`. Tests use
a separate Python-constructed fixture plus scoped synthetic command sequences.
A supported Chromium build on disposable Windows, a proven regular-profile
admission path, and browser restore behavior still need dedicated evidence
before enabling capture for real users.
