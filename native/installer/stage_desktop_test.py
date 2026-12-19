"""Inventory and stage only the isolated WinUI Desktop Test payload."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import sys

from stage_preview import absolute, direct, full_direct, safe_name, sha, winpath

APP = "SessionRecovery.DesktopTest"
EXE = APP + ".exe"
DEPS = APP + ".deps.json"
RUNTIME = APP + ".runtimeconfig.json"
PROTECTION = "SessionRecovery.Protection.exe"
REQUIRED = (EXE, PROTECTION, APP + ".dll", DEPS, RUNTIME, "coreclr.dll", "hostfxr.dll",
            "hostpolicy.dll", "Microsoft.UI.Xaml.dll")
# Some WinUI publishers name the main PRI after the assembly.
RESOURCE_INDEX = {"resources.pri", APP + ".pri"}
RUNTIME_EXES = {"createdump.exe", "deploymentagent.exe", "restartagent.exe"}
RESOURCE_SUFFIXES = {".dll", ".pri", ".winmd", ".xbf", ".png", ".ico", ".xml",
                     ".txt", ".md", ".mui", ".manifest", ".dat", ".ttf", ".otf"}
BANNED_DIRECTORIES = {"sample", "samples", "snapshots", "appdata", "packages"}
INNO_UNINSTALL_BASE = re.compile(r"unins[0-9]+\.")
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
REVISION = re.compile(r"[0-9a-f]{40}\Z")
MAX_METADATA_BYTES = 8 * 1024 * 1024
MAX_APPHOST_BYTES = 16 * 1024 * 1024
MAX_FILE_BYTES = 256 * 1024 * 1024
MAX_PAYLOAD_BYTES = 2 * 1024 * 1024 * 1024
MAX_ENTRIES = 2048
MAX_DEPTH = 12


def read_bounded(path: Path, limit: int) -> bytes:
    full_direct(path)
    if not path.is_file():
        raise ValueError("expected a direct regular input file")
    with path.open("rb") as file:
        value = file.read(limit + 1)
    if len(value) > limit:
        raise ValueError("input exceeds the desktop-test size budget")
    return value


def load_object(path: Path) -> dict:
    def unique(pairs: list[tuple]) -> dict:
        result = dict(pairs)
        if len(result) != len(pairs):
            raise ValueError("ambiguous desktop-test JSON metadata")
        return result

    value = json.loads(read_bounded(path, MAX_METADATA_BYTES), object_pairs_hook=unique)
    if not isinstance(value, dict):
        raise ValueError("invalid desktop-test JSON metadata")
    return value


def allowed(relative: Path) -> bool:
    # Accept only the observed WinUI resources and the icon linked by the project.
    # Both files are still sealed by the full inventory and compiler hashes.
    if relative.as_posix() in {"Microsoft.UI.Xaml/Assets/map.html", "SessionRecovery.ico", "workloads.365.json",
                               "workloads.cpg.json", "workloads.j32.json", "workloads.json",
                               "workloads.lnl.json", "workloads.qnn.json", "workloads.stx.json"}:
        return True
    name = relative.name.casefold()
    if name.startswith("sessionrecovery"):
        return relative.name in {*REQUIRED, APP + ".pri"} or (
            name.startswith(("sessionrecovery.core.", "sessionrecovery.presentation."))
            and relative.suffix.casefold() == ".dll"
        )
    if len(relative.parts) == 1 and name in RUNTIME_EXES:
        return True
    return relative.suffix.casefold() in RESOURCE_SUFFIXES


def collect(source: Path) -> list[Path]:
    full_direct(source)
    if not source.is_dir():
        raise ValueError("publish must be a direct directory")
    result: list[Path] = []
    rejected: list[str] = []
    observed = total_bytes = 0

    def descend(path: Path, depth: int) -> None:
        nonlocal observed, total_bytes
        if depth > MAX_DEPTH:
            raise ValueError("too many levels in desktop-test payload")
        seen: set[str] = set()
        for item in path.iterdir():
            observed += 1
            if observed > MAX_ENTRIES:
                raise ValueError("too many entries in desktop-test payload")
            key = item.name.casefold()
            if not safe_name(item.name) or key in seen:
                raise ValueError("unsafe or ambiguous Windows payload name")
            seen.add(key)
            if depth == 0 and INNO_UNINSTALL_BASE.match(key):
                raise ValueError(f"reserved Inno uninstall namespace: {item.name}")
            direct(item)
            info = item.lstat()
            relative = item.relative_to(source)
            if stat.S_ISDIR(info.st_mode):
                if key in BANNED_DIRECTORIES or key.startswith("."):
                    raise ValueError(f"unapproved payload directory: {relative.as_posix()}")
                descend(item, depth + 1)
            elif not stat.S_ISREG(info.st_mode):
                raise ValueError("unapproved non-file payload entry")
            elif item.suffix.casefold() in {".pdb", ".dbg"}:
                continue
            elif not allowed(relative) or (item.name in REQUIRED and item.parent != source):
                rejected.append(relative.as_posix())
            elif info.st_size > MAX_FILE_BYTES or total_bytes + info.st_size > MAX_PAYLOAD_BYTES:
                raise ValueError("desktop-test payload exceeds the size budget")
            else:
                total_bytes += info.st_size
                result.append(relative)

    descend(source, 0)
    if rejected:
        raise ValueError("unapproved payload file: " + ", ".join(sorted(rejected)[:20]))
    for name in REQUIRED:
        if Path(name) not in result or (source / name).stat().st_size == 0:
            raise ValueError(f"missing required desktop-test component: {name}")
    if not any(Path(name) in result and (source / name).stat().st_size > 0 for name in RESOURCE_INDEX):
        raise ValueError("missing desktop-test WinUI resource index")
    check_identity(source)
    return sorted(result, key=lambda path: path.as_posix())


def check_identity(source: Path) -> None:
    # Sanity checks on shape, not Authenticode or a replacement for an exact native build.
    host = read_bounded(source / EXE, MAX_APPHOST_BYTES)
    pe = int.from_bytes(host[60:64], "little")
    if (host[:2] != b"MZ" or pe < 64 or pe + 94 > len(host)
            or host[pe:pe + 6] != b"PE\0\0\x64\x86"
            or struct.unpack_from("<H", host, pe + 20)[0] < 70
            or struct.unpack_from("<H", host, pe + 22)[0] & 0x2000
            or host[pe + 24:pe + 26] != b"\x0b\x02"
            or host[pe + 92:pe + 94] != b"\x02\0"
            or (APP + ".dll\0").encode("ascii") not in host
            or b"SessionRecovery.Preview.dll\0" in host):
        raise ValueError("wrong Windows x64 desktop-test apphost identity")
    if read_bounded(source / PROTECTION, MAX_APPHOST_BYTES) != host:
        raise ValueError("unexpected protection apphost")
    deps = load_object(source / DEPS)
    try:
        target = deps["runtimeTarget"]["name"]
        if not isinstance(target, str) or not target.endswith("/win-x64"):
            raise ValueError
        libraries = deps["libraries"]
        matches = [key for key in libraries if key.startswith(APP + "/")]
        if (len(matches) != 1 or libraries[matches[0]]["type"] != "project"
                or APP + ".dll" not in deps["targets"][target][matches[0]]["runtime"]):
            raise ValueError
    except (KeyError, TypeError, ValueError):
        raise ValueError("invalid desktop-test dependency identity") from None
    runtime = load_object(source / RUNTIME)
    try:
        options = runtime["runtimeOptions"]
        frameworks = options["includedFrameworks"]
        if (not isinstance(frameworks, list) or "framework" in options or "frameworks" in options
                or not any(isinstance(row, dict) and row.get("name") == "Microsoft.NETCore.App"
                           for row in frameworks)):
            raise ValueError
    except (KeyError, TypeError, ValueError):
        raise ValueError("desktop test does not identify a self-contained runtime") from None


def inventory(source: Path, revision: str) -> tuple[bytes, dict[str, str]]:
    if not REVISION.fullmatch(revision):
        raise ValueError("an exact lower-case source revision is required")
    files = {path.as_posix(): sha(source / path).hex() for path in collect(source)}
    record = {"schema": 1, "flavor": APP, "architecture": "win-x64", "revision": revision, "files": files}
    return (json.dumps(record, sort_keys=True, separators=(",", ":")) + "\n").encode("ascii"), files


def render(files: dict[str, str]) -> tuple[str, str, str]:
    rows = []
    compiler_checks = []
    guards: set[Path] = set()
    for name, digest in files.items():
        relative = Path(name)
        installed = "{app}\\" + winpath(relative)
        parent = "{app}" if relative.parent == Path(".") else "{app}\\" + winpath(relative.parent)
        rows.append(f'Source: "payload\\{winpath(relative)}"; DestDir: "{parent}"; '
                    f"Flags: onlyifdoesntexist; Check: CanInstallOwnedFile('{installed}')")
        compiler_checks.extend((
            f'#if GetSHA256OfFile(AddBackslash(SourcePath) + "payload\\{winpath(relative)}") != "{digest}"',
            f"#error Pinned Desktop Test payload changed: {name}",
            "#endif",
        ))
        guards.add(relative)
        guards.update(p for p in relative.parents if p != Path("."))
    script = ["function DesktopTestPayloadMatches(AllowMissing: Boolean): Boolean;", "begin", "  Result := False;"]
    for item in sorted(guards, key=lambda p: (len(p.parts), p.as_posix())):
        path = f"ExpandConstant('{{app}}\\{winpath(item)}')"
        digest = files.get(item.as_posix())
        if digest is None:
            script.append(f"  if not DirectEntryMatches({path}, True, AllowMissing) then Exit;")
        else:
            script.append(f"  if not PackageFileMatches({path}, '{digest}', AllowMissing) then Exit;")
    script.extend(("  Result := True;", "end;", ""))
    return "\n".join(rows) + "\n", "\n".join(script), "\n".join(compiler_checks) + "\n"


def stage(source: Path, dest: Path, manifest: Path, expected: str, revision: str) -> None:
    source, dest, manifest = (absolute(p) for p in (source, dest, manifest))
    source_key, dest_key, manifest_key = (os.path.normcase(str(p)) for p in (source, dest, manifest))

    def contains(parent: str, child: str) -> bool:
        try:
            return os.path.commonpath((parent, child)) == parent
        except ValueError:
            return False

    if (contains(source_key, dest_key) or contains(dest_key, source_key)
            or contains(source_key, manifest_key) or contains(dest_key, manifest_key)):
        raise ValueError("publish, inventory and staging locations must be separate")
    full_direct(dest.parent)
    if dest.exists() or dest.is_symlink():
        raise ValueError("provide a new staging directory")
    if not SHA256.fullmatch(expected):
        raise ValueError("require the pinned SHA-256 from the exact Windows build")
    attested = read_bounded(manifest, MAX_METADATA_BYTES)
    if hashlib.sha256(attested).hexdigest() != expected:
        raise ValueError("payload inventory SHA-256 does not match the pinned build")
    current, files = inventory(source, revision)
    if current != attested:
        raise ValueError("payload inventory differs from the pinned build/revision")

    spec, guards, compiler_checks = render(files)
    dest.mkdir()
    for name, digest in files.items():
        relative = Path(name)
        original, target = source / relative, dest / "payload" / relative
        full_direct(original)
        target.parent.mkdir(parents=True, exist_ok=True)
        full_direct(target.parent)
        with original.open("rb") as reader, target.open("xb") as writer:
            shutil.copyfileobj(reader, writer)
        if sha(target).hex() != digest:
            raise ValueError("payload bytes changed while staging; refuse to compile")
    (dest / "payload-inventory.json").write_bytes(attested)
    (dest / "DesktopTestPayloadFiles.iss").write_text(spec, encoding="ascii")
    (dest / "DesktopTestPayloadGuards.iss").write_text(guards, encoding="ascii")
    (dest / "DesktopTestCompilerChecks.iss").write_text(compiler_checks, encoding="ascii")

    # Publish the compiler entry last. Leave an incomplete stage inert after any
    # failure instead of recursively deleting a directory which may contain
    # unrelated files. The next build must select a new stage directory.
    here = Path(__file__).absolute().parent
    script = here / "DesktopTestSetup.iss"
    with (dest / script.name).open("xb") as out:
        out.write(script.read_bytes())
    print(f"Staged {len(files)} pinned desktop-test files")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("inventory", "stage"):
        command = commands.add_parser(name)
        command.add_argument("--publish", required=True, type=Path)
        command.add_argument("--revision", required=True)
        if name == "stage":
            command.add_argument("--inventory", required=True, type=Path)
            command.add_argument("--inventory-sha256", required=True)
            command.add_argument("--stage", required=True, type=Path)
    arguments = parser.parse_args()
    try:
        if arguments.command == "inventory":
            sys.stdout.buffer.write(inventory(absolute(arguments.publish), arguments.revision)[0])
        else:
            stage(arguments.publish, arguments.stage, arguments.inventory,
                  arguments.inventory_sha256, arguments.revision)
    except (OSError, ValueError, RecursionError) as error:
        parser.exit(1, f"Desktop Test staging refused: {error}\n")


if __name__ == "__main__":
    main()
