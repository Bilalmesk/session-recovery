import hashlib
import json
from pathlib import Path
from unittest.mock import patch

import stage_desktop_test as staging
import struct
import subprocess
import sys
import tempfile
import unittest


HERE = Path(__file__).absolute().parent
STAGER = HERE / "stage_desktop_test.py"
APP = "SessionRecovery.DesktopTest"
REVISION = "ab" * 20
INNO_APP_ID = "9140FAD2-869B-4BC0-846B-2CD7470135AA"
RUNTIME_TARGET = ".NETCoreApp,Version=v10.0/win-x64"
LIBRARY = APP + "/1.0.0"


def fake_apphost(assembly=APP + ".dll", machine=0x8664, subsystem=2):
    image = bytearray(64 + 24 + 112)
    image[:2] = b"MZ"
    struct.pack_into("<I", image, 60, 64)
    struct.pack_into("<4sHHIIIHH", image, 64, b"PE\0\0", machine, 1, 0, 0, 0, 112, 2)
    struct.pack_into("<H", image, 88, 0x20b)
    struct.pack_into("<H", image, 88 + 68, subsystem)
    return image + assembly.encode("ascii") + b"\0"


class DesktopSetup(unittest.TestCase):
    def test_published_resources_are_path_specific(self):
        for exact in ("Microsoft.UI.Xaml/Assets/map.html", "SessionRecovery.ico", "workloads.365.json",
                      "workloads.cpg.json", "workloads.j32.json", "workloads.json",
                      "workloads.lnl.json", "workloads.qnn.json", "workloads.stx.json"):
            self.assertTrue(staging.allowed(Path(exact)))
            self.assertFalse(staging.allowed(Path("other") / exact))
        for unexpected in ("map.html", "workloads.other.json", "Microsoft.UI.Xaml/Assets/custom.html", "SessionRecovery.Other.ico"):
            self.assertFalse(staging.allowed(Path(unexpected)))

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.publish = self.root / "publish"
        self.publish.mkdir()
        self.output = self.root / "staged"
        self.inventory = self.root / "input-inventory.json"
        self.deps = {
            "runtimeTarget": {"name": RUNTIME_TARGET},
            "targets": {RUNTIME_TARGET: {LIBRARY: {"runtime": {APP + ".dll": {}}}}},
            "libraries": {LIBRARY: {"type": "project"}},
        }
        self.put(APP + ".exe", fake_apphost())
        self.put("SessionRecovery.Protection.exe", fake_apphost())
        self.put(APP + ".dll", b"synthetic assembly")
        self.put(APP + ".deps.json", json.dumps(self.deps).encode())
        self.put(APP + ".runtimeconfig.json", b'{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}]}}')
        for name in ("coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "Microsoft.UI.Xaml.dll", "resources.pri", "createdump.exe", "en/App.resources.dll", APP + ".pdb"):
            self.put(name, b"synthetic component")

    def put(self, name, data):
        target = self.publish / name
        target.parent.mkdir(exist_ok=True, parents=True)
        target.write_bytes(data)
        return target

    def run_stage(self, command, *extra):
        return subprocess.run(
            [sys.executable, str(STAGER), command, "--publish", str(self.publish),
             "--revision", REVISION, *map(str, extra)],
            capture_output=True, check=False,
        )

    def record(self):
        result = self.run_stage("inventory")
        self.assertEqual(result.returncode, 0, result.stderr.decode())
        self.inventory.write_bytes(result.stdout)
        return hashlib.sha256(result.stdout).hexdigest()

    def stage(self, digest, output=None):
        return self.run_stage("stage", "--inventory", self.inventory, "--inventory-sha256",
                              digest, "--stage", output or self.output)

    def assert_refused(self, result, message):
        self.assertNotEqual(result.returncode, 0)
        self.assertIn(message, result.stderr.decode())
        self.assertFalse(self.output.exists(), "unadmitted input must not publish a stage")

    def test_exact_inventory_and_fresh_stage(self):
        digest = self.record()
        inventory_bytes = self.inventory.read_bytes()
        self.assertEqual(self.run_stage("inventory").stdout, inventory_bytes)
        summary = json.loads(inventory_bytes)
        self.assertEqual(summary["revision"], REVISION)
        self.assertNotIn(APP + ".pdb", summary["files"])
        original = {p: (self.publish / p).read_bytes() for p in summary["files"]}
        result = self.stage(digest)
        self.assertEqual(result.returncode, 0, result.stderr.decode())
        self.assertEqual(original, {p: (self.output / "payload" / p).read_bytes() for p in original})
        self.assertEqual(original, {p: (self.publish / p).read_bytes() for p in original})
        self.assertEqual(self.inventory.read_bytes(), (self.output / "payload-inventory.json").read_bytes())
        entries = (self.output / "DesktopTestPayloadFiles.iss").read_text()
        self.assertEqual(len(original), len(entries.splitlines()))
        self.assertNotIn("*", entries)
        self.assertTrue(all("onlyifdoesntexist" in line for line in entries.splitlines()))
        self.assertTrue(all("Check: CanInstallOwnedFile(" in line for line in entries.splitlines()))
        checks = (self.output / "DesktopTestPayloadGuards.iss").read_text()
        self.assertLess(checks.index(r"'{app}\en'"), checks.index(r"'{app}\en\App.resources.dll'"))
        compiler = (self.output / "DesktopTestCompilerChecks.iss").read_text()
        self.assertEqual(len(original), compiler.count("GetSHA256OfFile(AddBackslash(SourcePath)"))
        for path, sha in summary["files"].items():
            key = path.replace("/", "\\")
            self.assertIn(f'GetSHA256OfFile(AddBackslash(SourcePath) + "payload\\{key}") != "{sha}"', compiler)
            self.assertIn(f"PackageFileMatches(ExpandConstant('{{app}}\\{key}'), '{sha}', AllowMissing)", checks)
        self.assertTrue((self.output / "DesktopTestSetup.iss").is_file())

    def test_mutated_changed_or_injected_component_never_stages(self):
        for suffix in ("changed", "extra", "missing"):
            with self.subTest(fault=suffix):
                p = self.publish / "hostpolicy.dll" if suffix != "extra" else self.publish / "unexpected.dll"
                old = p.read_bytes() if p.exists() else None
                digest = self.record()
                if suffix == "missing":
                    p.unlink()
                else:
                    p.write_bytes(b"changed")
                self.assert_refused(self.stage(digest), "payload inventory" if suffix != "missing" else "missing")
                if old is None:
                    p.unlink()
                else:
                    p.write_bytes(old)

    def test_changed_bytes_during_copy_do_not_publish_compiler_entry(self):
        digest = self.record()
        with patch.object(staging.shutil, "copyfileobj", side_effect=lambda _, out: out.write(b"synthetic change")):
            with self.assertRaisesRegex(ValueError, "changed while staging"):
                staging.stage(self.publish, self.output, self.inventory, digest, REVISION)
        self.assertTrue(self.output.exists())
        self.assertFalse((self.output / "DesktopTestSetup.iss").exists())
        self.assertEqual(self.record(), digest, "publisher input was not altered")

    def test_untrusted_inventory_pin_and_revision_rejected(self):
        good_hash = self.record()
        self.assert_refused(self.stage("00" * 32), "SHA-256")
        self.assert_refused(self.stage("0"), "SHA-256")
        data = self.inventory.read_bytes().replace(REVISION.encode(), b"cd" * 20)
        self.inventory.write_bytes(data)
        self.assert_refused(self.stage(good_hash), "SHA-256")
        self.assert_refused(self.stage(hashlib.sha256(data).hexdigest()), "payload inventory")

    def test_preview_legacy_samples_and_installers_refused(self):
        for wrong in ("SessionRecovery.Preview.exe", "SessionRecovery.Preview.dll",
                      "SessionRecovery.exe", "SessionRecovery.Launcher.dll",
                      "Samples/example.json", "en/session-example.json",
                      "Setup.exe", "SessionRecovery.msi", "launch.ps1", "data/config.json",
                      "hostpolicy.exe", "extra/file.cmd"):
            with self.subTest(path=wrong):
                path = self.put(wrong, b"not owned")
                self.assert_refused(self.run_stage("inventory"), "unapproved")
                path.unlink()
                if path.parent != self.publish and not any(path.parent.iterdir()):
                    path.parent.rmdir()

    def test_inno_owned_root_namespace_is_not_a_payload_file_or_directory(self):
        for name in ("unins000.dat", "UNINS000.MSG", "uNiNs0002.txt", "unins8.legacy.unknown"):
            with self.subTest(name=name):
                item = self.put(name, b"unowned fixture")
                result = self.run_stage("inventory")
                item.unlink()
                self.assert_refused(result, "Inno uninstall namespace")
        cabinet = self.publish / "UNINS999.Dll"
        cabinet.mkdir()
        self.assert_refused(self.run_stage("inventory"), "Inno uninstall namespace")
        cabinet.rmdir()
        # Only the app root is Inno's uninstall namespace. Ordinary nested
        # resource names and similar nonnumeric prefixes are not aliases.
        self.put("en/unins000.dat", b"ordinary nested resource")
        self.put("uninstall-notes.txt", b"release notes")
        self.record()

    def test_rejects_substituted_protection_host(self):
        self.put("SessionRecovery.Protection.exe", fake_apphost("other.dll"))
        self.assert_refused(self.run_stage("inventory"), "protection apphost")

    def test_rejects_substituted_apphost_and_managed_identity(self):
        for candidate in (fake_apphost(machine=0x14c), fake_apphost(subsystem=3),
                          fake_apphost("SessionRecovery.Preview.dll"), b"not PE"):
            self.put(APP + ".exe", candidate)
            self.assert_refused(self.run_stage("inventory"), "desktop-test apphost")
        self.put(APP + ".exe", fake_apphost())
        self.deps["libraries"][LIBRARY]["type"] = "package"
        self.put(APP + ".deps.json", json.dumps(self.deps).encode())
        self.assert_refused(self.run_stage("inventory"), "desktop-test dependency identity")

    def test_requires_self_contained_runtime_and_own_pri(self):
        runtime = self.publish / (APP + ".runtimeconfig.json")
        saved = runtime.read_bytes()
        runtime.write_bytes(b'{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App"}}}')
        self.assert_refused(self.run_stage("inventory"), "self-contained runtime")
        runtime.write_bytes(saved)
        pri = self.publish / "resources.pri"
        pri.rename(self.publish / (APP + ".pri"))
        self.record()
        (self.publish / (APP + ".pri")).unlink()
        self.assert_refused(self.run_stage("inventory"), "resource index")

    def test_aliases_links_and_overlapping_or_occupied_stage_refused(self):
        p = self.put("en/APP.RESOURCES.DLL", b"not same name")
        if not p.samefile(self.publish / "en/App.resources.dll"):
            self.assert_refused(self.run_stage("inventory"), "ambiguous")
            p.unlink()
        digest = self.record()
        self.assert_refused(self.stage(digest, self.publish / "would-overlap"), "separate")
        self.assert_refused(self.stage(digest, self.root), "separate")
        occupied = self.root / "occupied"
        occupied.mkdir()
        sentinel = occupied / "keep.txt"
        sentinel.write_bytes(b"unchanged")
        self.assert_refused(self.stage(digest, occupied), "new staging directory")
        self.assertEqual(sentinel.read_bytes(), b"unchanged")
        link = self.publish / "linked.dll"
        try:
            link.symlink_to(sentinel)
        except OSError:
            return
        self.assert_refused(self.run_stage("inventory"), "link or reparse")
        self.assertEqual(sentinel.read_bytes(), b"unchanged")

    def test_install_identity_uninstall_scope_and_only_unchecked_finish(self):
        source = (HERE / "DesktopTestSetup.iss").read_text(encoding="utf-8-sig")
        for contract in (
            "AppId={#DesktopTestAppId}", '#define DesktopTestInstallId "' + INNO_APP_ID + '"',
            '#define DesktopTestAppId "{{" + DesktopTestInstallId + "}"',
            r'#define DesktopTestRoot "{localappdata}\Bilalmesk\Session Recovery Studio 5.2"',
            "PrivilegesRequired=lowest", "UsePreviousAppDir=no", "CloseApplications=no",
            "RestartApplications=no", "UninstallFilesDir={app}", "UninstallLogMode=new",
            "SetupMutex=SessionRecovery.DesktopTest.Setup",
            "if not OnlyFixedLocalInstallRoot(Path) then", "DLLGetLastError",
            "if not FileIsAbsent(Path) then", "ExistingTestRegistration",
            "if Result then Result := DesktopTestPayloadMatches(True);",
            r'#include ".\DesktopTestCompilerChecks.iss"',
            "if not DirectDirectoryChain(Parent, Drive) then Exit;",
            "if not DirectDirectoryChain(ExtractFileDir(Path), Copy(Root, 1, 3)) then Exit;",
            "CompareText(GetSHA256OfFile(Path), ExpectedSha256) = 0;",
        ):
            self.assertIn(contract, source)
        for forbidden in ("[UninstallDelete]", "[InstallDelete]", "[Registry]", "[UninstallRun]",
                          "[Tasks]", "Session Recovery Studio 5.2 Data",
                          "SessionRecovery.Preview.exe", "RunOnce", "DelTree("):
            self.assertNotIn(forbidden, source)
        icons = source.split("\n[Icons]\n", 1)[1].split("\n[", 1)[0].strip()
        self.assertEqual(icons, r'Name: "{userprograms}\Session Recovery Studio 5.2"; Filename: "{app}\{#DesktopTestExe}"; WorkingDir: "{app}"; Check: CanCreateStudioShortcut')
        self.assertIn("Result := FileIsAbsent(AddBackslash(Folder) + 'Session Recovery Studio 5.2.lnk');", source)
        body = source.split("\n[Run]\n", 1)[1].split("\n[", 1)[0]
        entries = [line for line in body.splitlines() if line and not line.startswith(";")]
        self.assertEqual(len(entries), 1)
        keys = dict(line.strip().split(":", 1) for line in entries[0].split(";"))
        self.assertEqual(set(keys), {"Filename", "Description", "WorkingDir", "Flags", "Check"})
        self.assertEqual(keys["Check"].strip(), "DesktopTestMayOfferLaunch")
        self.assertEqual(keys["Filename"].strip(), '"{code:ResolveDesktopTestLaunch}"')
        self.assertEqual(keys["WorkingDir"].strip(), '"{app}"')
        self.assertEqual(set(keys["Flags"].split()),
                         {"postinstall", "unchecked", "skipifsilent", "nowait", "runascurrentuser", "skipifdoesntexist"})
        for lang in ("en", "ar"):
            self.assertIn(f"\n{lang}.LaunchDesktopTest=", source)


    def test_finish_callsite_checks_live_token_and_exact_installed_package(self):
        spec = (HERE / "DesktopTestSetup.iss").read_text(encoding="utf-8-sig")
        launch = spec.split("function ResolveDesktopTestLaunch", 1)[-1].split("\nfunction ", 1)[0]
        # Pinned Inno resolves Filename inside ProcessRunEntry after the user
        # selects Finish. NotifyBeforeInstallEntry cannot veto that execution.
        self.assertIn("Result := '';", launch)
        self.assertIn("if WizardSilent then Exit;", launch)
        self.assertIn("if not SetupTokenIsUnelevated then", launch)
        installed = spec.split("function VerifiedInstalledRoot", 1)[-1].split("\nprocedure ", 1)[0]
        self.assertIn("if not OnlyFixedLocalInstallRoot(Root) then Exit;", installed)
        self.assertIn("if not DirectEntryMatches(Root, True, False) then Exit;", installed)
        self.assertIn("if not DesktopTestPayloadMatches(False) then Exit;", installed)
        self.assertIn("Result := AddBackslash(Root) + '{#DesktopTestExe}';", launch)
        token = spec.split("function SetupTokenIsUnelevated: Boolean;", 1)[-1].split("\nfunction ", 1)[0]
        self.assertIn("if not QueryCurrentProcessToken(CurrentProcessHandle, TokenQueryAccess, Token) then Exit;", token)
        self.assertIn("if not QueryTokenElevation(Token, TokenElevationClass, Elevated, 4, Returned) then Exit;", token)
        self.assertIn("Result := (Returned = 4) and (Elevated = 0);", token)
        self.assertIn("finally\n    ReleaseTokenHandle(Token);", token)
        self.assertIn("Result := SetupTokenIsUnelevated;", spec)
        file_check = spec.split("function PackageFileMatches(", 1)[-1].split('\n#include "', 1)[0]
        self.assertIn("if not DirectEntryMatches(Path, False, False) then", file_check)
        self.assertIn("if AllowMissing then Result := FileIsAbsent(Path);", file_check)
        self.assertIn("CompareText(GetSHA256OfFile(Path), ExpectedSha256) = 0;", file_check)


    def test_skip_or_failed_post_copy_check_cannot_report_installation_success(self):
        spec = (HERE / "DesktopTestSetup.iss").read_text(encoding="utf-8-sig")
        copy_check = spec.split("function CanInstallOwnedFile(", 1)[-1].split("\nfunction ", 1)[0]
        self.assertIn("if CopyingPayload and not Result then PayloadCopyRefused := True;", copy_check)
        installed = spec.split("procedure CurStepChanged(", 1)[-1].split("\nprocedure ", 1)[0]
        self.assertIn("if CurStep = ssPostInstall then", installed)
        self.assertIn("if not PayloadCopyRefused then", installed)
        self.assertIn("PayloadVerified := VerifiedInstalledRoot <> '';", installed)
        self.assertIn("if not PayloadVerified then Log(", installed)
        self.assertIn("if (PageID = wpFinished) and not PayloadVerified then", spec)
        self.assertIn("WizardForm.FinishedHeadingLabel.Caption := CustomMessage('DesktopTestVerificationFailed');", spec)
        self.assertIn("if not PayloadVerified then Result := PayloadVerificationExitCode;", spec)
        self.assertIn("PayloadVerificationExitCode = 90;", spec)
        offer = spec.split("function DesktopTestMayOfferLaunch", 1)[-1].split("\nfunction ", 1)[0]
        self.assertIn("Result := PayloadVerified and not WizardSilent;", offer)
        launch = spec.split("function ResolveDesktopTestLaunch", 1)[-1].split("\nfunction ", 1)[0]
        self.assertIn("if not PayloadVerified then Exit;", launch)
        self.assertIn("Root := VerifiedInstalledRoot;", launch)
        self.assertIn("PayloadVerified := False;", launch)
