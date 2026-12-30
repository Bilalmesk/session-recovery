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
tests interrupted and flushed stages, existing destinations and unchanged
legacy files in its own disposable directory. Its two concurrent contenders
use a fixture-local coordinator. That test verifies explicit coordination and
retention of the losing stage, not filesystem atomicity, inter-process
coordination, or persistence across crash or reboot.

An uncoordinated same-name move failed the earlier Linux contract's
single-winner test. In a Debian 13 / .NET 10.0.16 observation, 101 of 128
pairs both reported success, so they did not have one exact winner. In the .NET Unix implementation a successful check for
an absent destination can be followed by a separate rename that would replace
an intervening entry. [Runtime source](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/IO/FileSystem.Unix.cs#L193-L214)
Do not infer race-safe publication from `overwrite: false`. To exercise the
same uncoordinated primitive independently (128 pairs, no user paths, and
results are observations rather than a pass/fail gate):

```text
dotnet run --project native/SessionRecovery.Contracts -c Release -- --observe-envelope-publication
```

A future Windows writer must prove a native atomic no-replace operation on
the same NTFS directory with **multiple cooperating and non-cooperating
processes**, users, handle contention, disk-full errors, process interruption,
and abrupt VM power loss; verify final names, complete authenticated bytes
and pending stages after reboot. Flushing file contents and moving a file
do not alone prove directory-entry durability. No automatic adoption or cleanup
is tested here. Use a visibly opt-in transition and retain backups and original
snapshots independently.

Platform references: [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata),
[FileStream.Flush](https://learn.microsoft.com/en-us/dotnet/api/system.io.filestream.flush?view=net-10.0),
[File.Move](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move?view=net-10.0).
