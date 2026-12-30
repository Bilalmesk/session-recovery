"""Stage the exact isolated WinUI preview payload for Inno Setup 7.1.1."""
from __future__ import annotations

import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import stat
import struct

REQUIRED = (
    "SessionRecovery.Preview.exe", "SessionRecovery.Preview.dll",
    "SessionRecovery.Preview.deps.json", "SessionRecovery.Preview.runtimeconfig.json",
    "coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "Microsoft.UI.Xaml.dll",
)
EXE_ALLOW = {
    "sessionrecovery.preview.exe", "createdump.exe", "deploymentagent.exe", "restartagent.exe",
}
REPO = Path(__file__).absolute().parent.parent
SAMPLES = REPO / "SessionRecovery.Presentation" / "Samples"
PART = re.compile(r"[A-Za-z0-9_. ()-]{1,160}")
DEVICE = re.compile(r"CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]", re.I)


def direct(path: Path) -> None:
    info = path.lstat()
    if stat.S_ISLNK(info.st_mode) or (getattr(info, "st_file_attributes", 0) & 0x400):
        raise ValueError(f"link or reparse point in staging input: {path}")


def safe_name(name: str) -> bool:
    return (
        PART.fullmatch(name) is not None
        and name not in {".", ".."}
        and not name.endswith((" ", "."))
        and DEVICE.fullmatch(name.split(".", maxsplit=1)[0]) is None
    )


def full_direct(path: Path) -> None:
    for component in reversed(path.parents):
        direct(component)
    direct(path)


def collect(source: Path) -> list[Path]:
    full_direct(source)
    if not source.is_dir():
        raise ValueError("the native publish path is not a directory")
    result = []

    def contents(path: Path) -> None:
        directory_entries = sorted(path.iterdir(), key=lambda entry: entry.name.casefold())
        seen: set[str] = set()
        for item in directory_entries:
            if not safe_name(item.name) or item.name.casefold() in seen:
                raise ValueError(f"unsafe or ambiguous Windows payload name: {item.name!r}")
            seen.add(item.name.casefold())
            direct(item)
            if item.is_dir():
                contents(item)
            elif not item.is_file():
                raise ValueError(f"non-file payload entry: {item.name!r}")
            elif item.suffix.casefold() in {".pdb", ".dbg"}:
                continue
            elif item.suffix.casefold() == ".exe" and item.name.casefold() not in EXE_ALLOW:
                raise ValueError(f"unknown executable in preview payload: {item.name!r}")
            elif item.suffix.casefold() in {".bat", ".cmd", ".msi", ".ps1", ".lnk", ".vbs", ".reg", ".url"}:
                raise ValueError(f"unexpected installer, script or shortcut in payload: {item.name!r}")
            else:
                result.append(item.relative_to(source))

    contents(source)
    for file in REQUIRED:
        if Path(file) not in result or (source / file).stat().st_size == 0:
            raise ValueError(f"missing required self-contained payload file: {file}")
    with (source / REQUIRED[0]).open("rb") as host:
        header = host.read(64)
        if not header.startswith(b"MZ") or len(header) != 64:
            raise ValueError("preview host is not a Windows executable")
        pe_offset = struct.unpack_from("<I", header, 60)[0]
        host.seek(pe_offset)
        if host.read(6) != b"PE\0\0\x64\x86":
            raise ValueError("preview host is not a Windows x64 executable")
    return result


def sha(path: Path) -> bytes:
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").digest()


def validate_samples(source: Path, files: list[Path], fixture_source: Path = SAMPLES) -> None:
    expected = {sample.name: sample for sample in fixture_source.glob("session-*.json")}
    actual = {file.name: file for file in files if file.parent == Path("Samples")}
    if len(expected) != 4 or expected.keys() != actual.keys() or any(
        len(file.parts) > 2 and file.parts[0].casefold() == "samples" for file in files
    ):
        raise ValueError("expected exactly the four checked-in synthetic samples")
    if any(sha(source / file) != sha(expected[name]) for name, file in actual.items()):
        raise ValueError("a bundled sample is not byte-identical to the synthetic fixture")


def winpath(path: Path) -> str:
    return "\\".join(path.parts)


def render(files: list[Path]) -> tuple[str, str]:
    lines = []
    guards: set[Path] = set()
    for file in files:
        name = winpath(file)
        parent = winpath(file.parent)
        target = "{app}" + ("\\" + parent if parent else "")
        lines.append(f'Source: "payload\\{name}"; DestDir: "{target}"; Flags: ignoreversion')
        guards.add(file)
        guards.update(path for path in file.parents if path != Path("."))
    # Check ancestors before checking leaves; do not touch unknown exported files.
    guards_code = ["function PayloadIsDirect: Boolean;", "begin", "  Result := False;"]
    for item in sorted(guards, key=lambda p: (len(p.parts), str(p).casefold())):
        guards_code.append("  if HasReparsePoint(ExpandConstant('{app}\\" + winpath(item) + "')) then Exit;")
    guards_code.extend(("  Result := True;", "end;", ""))
    return "\n".join(lines) + "\n", "\n".join(guards_code)


def absolute(value: Path) -> Path:
    if ".." in value.parts:
        raise ValueError("use a path without '..' components")
    return value.absolute()


def stage(source: Path, dest: Path) -> None:
    source, dest = absolute(source), absolute(dest)
    source_key, dest_key = os.path.normcase(str(source)), os.path.normcase(str(dest))
    try:
        common = os.path.commonpath((source_key, dest_key))
    except ValueError:
        common = None  # Different Windows volumes are already disjoint.
    if common in {source_key, dest_key}:
        raise ValueError("staging and native publish directories must be separate")
    full_direct(dest.parent)
    if dest.exists() or dest.is_symlink():
        raise ValueError("provide a new staging directory")
    files = collect(source)
    validate_samples(source, files)
    spec, guards = render(files)
    dest.mkdir()
    for relative in files:
        target = dest / "payload" / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source / relative, target)
    validate_samples(dest / "payload", files)
    here = Path(__file__).absolute().parent
    shutil.copyfile(here / "Setup.iss", dest / "Setup.iss")
    icon = REPO / "Brand" / "SessionRecovery.ico"
    has_icon = icon.is_file()
    if has_icon:
        full_direct(icon)
        shutil.copyfile(icon, dest / "Preview.ico")
    (dest / "BuildConfig.iss").write_text(f"#define HavePreviewIcon {int(has_icon)}\n", encoding="ascii")
    (dest / "PayloadFiles.iss").write_text(spec, encoding="ascii")
    (dest / "PayloadGuards.iss").write_text(guards, encoding="ascii")
    print(f"Staged {len(files)} explicit preview files at {dest}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--publish", required=True, type=Path)
    parser.add_argument("--stage", required=True, type=Path)
    arguments = parser.parse_args()
    stage(arguments.publish, arguments.stage)
