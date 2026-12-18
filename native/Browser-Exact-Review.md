# Exact protected browser-tab review

This internal, read-only boundary is not a browser restore feature. It has no
caller in Studio, import path, profile discovery, browser adapter, consent
state, restore receipt, or dispatch method. The caller must already have an
independently admitted protected source. Neither a GUID, a digest, successful
unprotection, nor the protected purpose marker establishes that admission.

The caller supplies the exact capture ID, opaque source scope ID, explicit UTC
capture time, and lowercase SHA-256 of the stored bytes. The read callback is
invoked only for that reference. The boundary hashes one bounded private copy
before opening it. Production opening uses the existing CurrentUser DPAPI
envelope; it does not try plaintext or the legacy format. The portable tests
instead independently encrypt synthetic data through a test-only opener. The
opened JSON must carry the distinct protected browser-tabs purpose, the same
IDs and timestamp, and a bounded list of unique window/tab coordinates. Captured
time is compared as an exact representable UTC instant; it is not an age test.
A copied matching protected frame is not evidence of source ownership.

All selected navigation strings must already be stable output of the
[retained URL policy](Browser-URL-Projection.md). This boundary refuses a path
needing repair or a URL with a query or fragment instead of rewriting it during
review. A malformed or ambiguous record yields no partial result. An explicit
empty record is readable but gives no choices. The stored and opened copies are
cleared; exact redacted location strings necessarily stay in memory while used
for review. Default diagnostic text and serialization do not include those
strings.

A selection requires 1 to 32 distinct choices from the same issued preview.
The reader reopens the exact protected source and verifies the entire displayed
scope before returning inert, newly read choices in the given order. Distinct
tabs with the same URL stay distinct. A changed, missing or unavailable source,
invalid selection, or cancellation never substitutes a previous selection,
opens a target, or proves consent.

## Dormant owned publisher

The separate internal producer accepts one explicitly supplied bounded UTF-8
array of already-canonical tab rows. It adds new capture and per-producer source
scope identifiers and an explicit UTC time, then uses the same protected
browser-tabs v1 payload. It accepts neither an existing protected frame nor a
browser profile source. It does not alter the app/folder capture schema or list
browser records. The production composition is unused; its directory would
have to be a separately provisioned, ordinary owned local preview directory.

It creates a new random stage in the same directory, writes only protected
bytes, and flushes the stage before the native no-replace rename. Windows uses
[MoveFileExW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-movefileexw)
without replace/copy flags. Linux uses
[`renameat2` with `RENAME_NOREPLACE`](https://man7.org/linux/man-pages/man2/rename.2.html).
Unsupported APIs/filesystems do not fall back to File.Move or copy/delete.
This prevents same-name overwrite on a supported primitive; it is not a
directory durability, retention, or hostile namespace-race guarantee. Keep
the directory private; ordinary-path checks do not pin an adversarially
replaced ancestor. A rejected or uncertain attempt may leave encrypted staging
or final bytes. The producer does not reclaim, import, enumerate, or retry them.

An exact readback must match the protected bytes, source binding and reviewed
rows before the producer issues one process-local receipt. That receipt opens
the existing exact browser reader for only its source and producer instance.
Identical file names or ciphertext, including in a copy or reopened directory,
do not create authority. Closing the producer retires its issued reader
access. The reader checks ownership again at preview or revalidated selection
handoff after slow protected opening, without holding the owner lock through
I/O or decryption. A result handed off while ownership was current cannot be
recalled later; a future visible host must also clear its review context and
its own rendered values on retirement. This receipt is not restore consent or proof of ownership
across restart. No durable catalog, real input capture, policy for orphaned
files, or live host is included. The integration contracts use independent
synthetic AES payloads, a temporary owned directory and the existing review
panel; Linux observes actual same-name contenders. Native Windows rename and
DPAPI behavior for this writer remain unverified.

## Dormant presentation session

The presentation assembly can now hold a transient view for an already-admitted
source and its bounded exact reader. This is an internal assembly boundary,
not authority to discover, admit, or refresh a browser profile. Creating the
panel, setting a source, or browsing between sources starts no protected read.
Application code must explicitly request a load and, later, exact revalidation
of one to 32 distinct choices. Revalidated results are inert review only.

Rows are issued by reference to a single view, not selected by text, URL, or
coordinates. Both source changes (even the same exact ID/digest) and closure
retire current rows. Account changes and page departure must discard context
using this same boundary; no Studio host calls it yet. Exact, already redacted
locations are available only by explicit checked lookup of a current row, not
through view serialization, row diagnostics, or a retained old view object.
A string already rendered by a host cannot be revoked from that host's memory;
the future host must clear its own controls and not cache or linkify these
values. Loading and revalidation run off the UI thread. An old protected read
can drain asynchronously but cannot publish under another generation; one
panel does not start another read until that old worker actually returns.

Presenters still need real catalog/host integration, localized labels and
focus, explicit fresh consent, and exact effect/reconciliation. No browser
profiles, browsers, production DPAPI read, runtime UI, or installed Windows
behavior were exercised by the presentation contracts; those use independently
admitted encrypted synthetic fixtures.

Before integrating this into Studio, prove an audited regular-profile admission
path independently, prepare a read-only catalog for the admitted protected
data, and show the exact selected redacted locations for a separate fresh
decision. Any future request/acknowledgement/effect tracking and Windows
launch adapter need distinct gates and tests on a disposable environment. No
installed or live browser behavior was exercised here.
