# Snapshot envelope v2 experiment

The shipped reader must continue to read legacy JSON, gzip, and `SRDP1` files
without modifying them. The v1 parser can classify malformed JSON and some
damaged compression; it computes a SHA-256 fingerprint for a selected file,
but generally has no originally stored digest to compare. A versioned
envelope gives future captures an explicit codec contract and detects
stored-byte corruption even if it would still produce structurally valid
JSON. It does not replace recovery policy or force a migration.

## Format

All integer fields are unsigned and little endian. No user data is stored in
the header.

| Offset | Length | v2 meaning |
| --- | ---: | --- |
| 0 | 8 | Magic: hex `53 52 53 45 0D 0A 1A 0A` |
| 8 | 2 | Envelope version: 2 |
| 10 | 2 | Header bytes: 24 |
| 12 | 4 | Protection: 1, Windows CurrentUser DPAPI |
| 16 | 8 | Stored protected body length, 1 through 64 MiB |
| 24 | variable | DPAPI-protected bytes |
| End − 32 | 32 | SHA-256 over exactly the header and protected bytes |

The inner payload is a BOM-less UTF-8 JSON object with its own schema.
Frame version and inner schema version are independent. Existing
schema-v1 bodies can be preserved without field translation. The prototype
only verifies JSON shape, not restore readiness or ownership of the
original capture. A future reader must preserve unknown fields on import,
apply the appropriate schema rules, and never treat an unrecognized v2
body, protection, or version as legacy input. The example future file
extension `.srs2` is deliberately outside the legacy discovery glob; it
would be a routing hint, not proof of contents.

DPAPI is mandatory for this experimental writer. It uses CurrentUser scope
with separate entropy `SessionRecovery.Snapshot.v2`. Unavailability or
decryption failure must not trigger plaintext, weaker protection, or an
automatic re-save. The outer digest is unkeyed, not a signature or proof of
provenance. A current-user DPAPI round trip is not proof of trusted launch
targets, different-account portability, or cross-device recovery. This
format does not expose cleartext capture dates or paths outside the
protected body; a future metadata index needs separate review.

## Synthetic commit protocol

The production project contains **no writer to files**. The contract runner
uses its own fresh temporary directory and tests a candidate publication
pattern: create a uniquely named non-catalog stage on the same directory,
write complete encrypted bytes, flush the file and close it, and only then
move into a new final name **without replacement**. It tests interruption
during writing, interruption after flush but before publication,
same-name collisions, two concurrent contenders, and unchanged old
captures. This is not an automatic resume, cleanup, conversion, or delete
protocol. Portable checks use synthetic encrypted bytes; actual DPAPI and
native publication require a Windows gate.

Before use by the app, verify the protocol on disposable Windows accounts
and the intended filesystem, including locked handles, full disks, process
interruption, actual power-loss durability and safe recovery of interrupted
stages. Flushing file contents and a successful same-directory move do not
alone prove directory-entry durability on sudden power loss. Use a visibly
opt-in transition and retain all original backups/snapshots independently.

Platform references: [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata),
[FileStream.Flush](https://learn.microsoft.com/en-us/dotnet/api/system.io.filestream.flush?view=net-10.0),
[File.Move](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move?view=net-10.0).
