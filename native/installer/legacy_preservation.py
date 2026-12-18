"""Seed and verify synthetic v4.0.1 originals in a disposable installer lab."""
from __future__ import annotations

import argparse
import gzip
import io
import json
import os
from pathlib import Path, PureWindowsPath
import re
import stat
import sys
import uuid

ROOT_NAME = re.compile(r"sr-upgrade-fixture-([0-9a-f]{32})")
OWNER = Path("fixture.owner")
PHASES = ("baseline", "after-upgrade", "after-rollback", "after-uninstall")
SNAPSHOT = "session-20261201-091000-000.json.gz"
UNDO = "session-20261201-091500-000.json.gz"
CAPTURED = "2026-12-01T09:10:00Z"
CHECKPOINT_AT = "2026-12-01T09:15:00Z"


def local_path(path: Path) -> Path:
    if not path.is_absolute() or ".." in path.parts or path.drive.startswith("\\"):
        raise ValueError("use an absolute, ordinary local fixture path")
    if os.name == "nt":
        require_windows_fixed_drive(path)
    return path


def windows_drive_type(root: str) -> int:
    from ctypes import WinDLL, wintypes

    query = WinDLL("kernel32.dll").GetDriveTypeW
    query.argtypes = (wintypes.LPCWSTR,)
    query.restype = wintypes.UINT
    return query(root)


def require_windows_fixed_drive(path: PureWindowsPath) -> None:
    # GetDriveTypeW requires a root with a trailing separator. Accept only
    # a normal drive-letter path, never a UNC or Windows device namespace.
    refused = "the fixture requires a known fixed local drive"
    if not re.fullmatch(r"[A-Za-z]:", path.drive) or path.anchor != path.drive + "\\":
        raise ValueError(refused)
    try:
        kind = windows_drive_type(path.anchor)
    except (ImportError, AttributeError, OSError) as error:
        raise ValueError(refused) from error
    if kind != 3:  # Windows DRIVE_FIXED; unknown and remote are distinct values.
        raise ValueError(refused)


def container_is_direct(path: Path) -> bool:
    # Check every component without resolving links, including the root
    # of the supplied scratch path. Reparse points are refused on Windows.
    for part in (*reversed(path.parents), path):
        info = part.lstat()
        if not stat.S_ISDIR(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
            return False
    return True


def fixture_id(root: Path) -> uuid.UUID:
    match = ROOT_NAME.fullmatch(root.name)
    if not match:
        raise ValueError("not a generated fixture directory name")
    return uuid.UUID(hex=match[1])


def json_bytes(value: object) -> bytes:
    return (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def gzip_bytes(data: bytes) -> bytes:
    # A fixed timestamp, empty name, and stored data make the fixture stable
    # across repeated invocations. This is gzip, not a DPAPI substitute.
    compressed = io.BytesIO()
    with gzip.GzipFile(fileobj=compressed, mode="wb", compresslevel=0, mtime=0) as stream:
        stream.write(data)
    return compressed.getvalue()


def owner_bytes(identifier: uuid.UUID) -> bytes:
    return f"session-recovery-v4.0.1-synthetic-preservation-v1\n{identifier}\n".encode("ascii")


def originals(root: Path, identifier: uuid.UUID) -> dict[Path, bytes]:
    home = Path("legacy-home")
    checkpoint_path = str(root / home / "snapshots" / UNDO)
    snapshot = {
        "schemaVersion": 1,
        "provenance": {"format": 1, "installationId": str(identifier)},
        "capturedAt": CAPTURED, "reason": "manual",
        "apps": [], "explorer": [], "browsers": [],
    }
    undo = {**snapshot, "capturedAt": CHECKPOINT_AT, "reason": "pre-restore"}
    return {
        home / "installation.id": str(identifier).encode("ascii"),
        home / "config.json": json_bytes({
            "language": "ar",
            "startWithWindows": False,
            "compressSnapshots": True,
            "encryptSnapshots": False,
            "pinnedSnapshots": [SNAPSHOT, UNDO],
            "snapshotNotes": {SNAPSHOT: "Synthetic note: ملاحظة"},
            "legacyFixtureUnknownSetting": {"keep": ["original", 401]},
        }),
        home / "paused.json": json_bytes({
            "paused": True, "pausedAt": CAPTURED, "resumeAt": None,
        }),
        home / "snapshots" / SNAPSHOT: gzip_bytes(json_bytes(snapshot)),
        home / "snapshots" / UNDO: gzip_bytes(json_bytes(undo)),
        home / "workspaces" / "Fixture workspace.json": json_bytes(snapshot),
        home / "last-restore-checkpoint.json": json_bytes({
            "Path": checkpoint_path, "SnapshotName": UNDO,
            "At": CHECKPOINT_AT, "Source": "synthetic-fixture",
        }),
        home / "restore-history.json": json_bytes([{
            "At": CHECKPOINT_AT, "Source": "synthetic-fixture",
            "SnapshotName": SNAPSHOT, "SnapshotAt": CAPTURED,
            "Started": 0, "Failed": 0, "Checkpoint": checkpoint_path,
            "Status": "Unknown", "Verified": False,
        }]),
        Path("outside/fixture-export.txt"): b"Preserve this synthetic exported file.\n",
        Path("outside/not-owned-by-installer.txt"): b"Not part of either installer.\n",
    }


def seed(scratch: Path) -> Path:
    scratch = local_path(scratch)
    if not container_is_direct(scratch):
        raise ValueError("scratch must be an ordinary directory")
    identifier = uuid.uuid4()
    root = scratch / f"sr-upgrade-fixture-{identifier.hex}"
    root.mkdir(mode=0o700)  # no reuse, replacement, or recursive cleanup
    for relative, contents in originals(root, identifier).items():
        destination = root / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        with destination.open("xb") as stream:
            stream.write(contents)
    # An interrupted seed without this marker cannot become a passing baseline.
    with (root / OWNER).open("xb") as stream:
        stream.write(owner_bytes(identifier))
    return root


def ordinary_file(info: os.stat_result) -> bool:
    return (
        stat.S_ISREG(info.st_mode)
        and info.st_nlink == 1
        and not (getattr(info, "st_file_attributes", 0) & 0x400)
    )


def same_original(path: Path, expected: bytes) -> bool:
    try:
        if not container_is_direct(path.parent):
            return False
        before = path.lstat()
        if not ordinary_file(before) or before.st_size != len(expected):
            return False
        with path.open("rb") as stream:
            current = os.fstat(stream.fileno())
            if not ordinary_file(current) or not os.path.samestat(before, current):
                return False
            if stream.read(len(expected) + 1) != expected:
                return False
            after = path.lstat()
            return ordinary_file(after) and os.path.samestat(current, after)
    except (OSError, ValueError):
        return False


def verify(root: Path, phase: str, observed_data_home: Path | None) -> int:
    root = local_path(root)
    identifier = fixture_id(root)
    # The operator must obtain the process's real data home independently.
    # This path check cannot prove a process ever ran or touched the fixture.
    if phase != "baseline" and observed_data_home != root / "legacy-home":
        print(f"{phase}: observed data home must match the seeded legacy-home", file=sys.stderr)
        return 1
    if not same_original(root / OWNER, owner_bytes(identifier)):
        print(f"{phase}: fixture.owner missing, unsafe, or altered", file=sys.stderr)
        return 1
    files = originals(root, identifier)
    failures = [
        relative.as_posix() for relative, expected in files.items()
        if not same_original(root / relative, expected)
    ]
    if failures:
        for label in failures:
            print(f"{phase}: {label} missing, unsafe, or altered", file=sys.stderr)
        return 1
    print(f"{phase}: {len(files)} synthetic originals unchanged")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="mode", required=True)
    modes.add_parser("seed").add_argument("scratch", type=Path)
    check = modes.add_parser("verify")
    check.add_argument("root", type=Path)
    check.add_argument("--phase", choices=PHASES, required=True)
    check.add_argument("--observed-data-home", type=Path,
                       help="effective data home independently observed for this lifecycle phase")
    args = parser.parse_args()
    try:
        if args.mode == "seed":
            print(seed(args.scratch))
            return 0
        return verify(args.root, args.phase, args.observed_data_home)
    except (OSError, ValueError):
        print("Not a usable disposable installer fixture directory.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
