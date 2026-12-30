import shutil
import struct
import tempfile
import unittest
from pathlib import Path

import stage_preview as build


class StagingContract(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve()
        self.publish = self.root / "publish"
        self.publish.mkdir()
        for name in build.REQUIRED:
            (self.publish / name).write_bytes(b"synthetic component")
        header = bytearray(64)
        header[:2] = b"MZ"
        struct.pack_into("<I", header, 60, 64)
        (self.publish / build.REQUIRED[0]).write_bytes(header + b"PE\0\0\x64\x86")
        shutil.copytree(build.SAMPLES, self.publish / "Samples")
        (self.publish / "Desktop.resources.dll").write_bytes(b"synthetic library")

    def test_literals_only_and_parent_guards_first(self):
        files = build.collect(self.publish)
        specs, guards = build.render(files)
        self.assertNotIn("*", specs)
        self.assertNotIn("recursesubdirs", specs)
        self.assertIn('Source: "payload\\SessionRecovery.Preview.exe"', specs)
        self.assertLess(guards.index("'{app}\\Samples'"), guards.index("'{app}\\Samples\\session-"))
        self.assertEqual(len(specs.strip().splitlines()), len(files))
        self.assertIn("'{app}\\Desktop.resources.dll'", guards)

    def test_staging_copies_only_publish_files_and_preserves_hashes(self):
        stage = self.root / "stage"
        original = build.sha(self.publish / build.REQUIRED[0])
        (self.publish / "SessionRecovery.Preview.pdb").write_bytes(b"omit symbols")
        build.stage(self.publish, stage)
        self.assertEqual(build.sha(stage / "payload" / build.REQUIRED[0]), original)
        self.assertEqual(build.sha(self.publish / build.REQUIRED[0]), original)
        self.assertTrue((stage / "Setup.iss").is_file())
        self.assertFalse((stage / "payload" / "SessionRecovery.Preview.pdb").exists())

    def test_refuses_a_nonempty_stage_or_nested_output(self):
        with self.assertRaises(ValueError):
            build.stage(self.publish, self.publish / "new")
        with self.assertRaises(ValueError):
            build.stage(self.publish, self.root)

    def test_rejects_runtime_from_wrong_architecture(self):
        host = self.publish / build.REQUIRED[0]
        host.write_bytes(host.read_bytes()[:-2] + b"\x4c\x01")
        with self.assertRaisesRegex(ValueError, "Windows x64"):
            build.collect(self.publish)

    def test_rejects_non_preview_payload(self):
        (self.publish / "SessionRecovery.exe").write_bytes(b"not the preview")
        with self.assertRaisesRegex(ValueError, "unknown executable"):
            build.collect(self.publish)

    def test_rejects_a_swapped_fixture(self):
        next((self.publish / "Samples").glob("*.json")).write_text("not an exact sample")
        with self.assertRaisesRegex(ValueError, "byte-identical"):
            build.stage(self.publish, self.root / "stage")
        self.assertFalse((self.root / "stage").exists())

    def test_rejects_an_extra_fixture(self):
        (self.publish / "Samples" / "session-other.json").write_text("{}")
        with self.assertRaisesRegex(ValueError, "exactly the four"):
            build.stage(self.publish, self.root / "stage")

    def test_rejects_directory_and_file_links(self):
        target = self.root / "foreign"
        target.mkdir()
        with self.subTest(kind="directory"):
            link = self.publish / "not-an-owned-directory"
            try:
                link.symlink_to(target, target_is_directory=True)
            except OSError:
                self.skipTest("link creation unavailable")
            with self.assertRaisesRegex(ValueError, "link or reparse"):
                build.collect(self.publish)
            link.unlink()
        with self.subTest(kind="file"):
            (target / "outside.json").write_text("{}")
            (self.publish / "not-an-owned-file.json").symlink_to(target / "outside.json")
            with self.assertRaisesRegex(ValueError, "link or reparse"):
                build.collect(self.publish)

    def test_rejects_names_that_look_like_windows_directives_or_devices(self):
        for bad in ("..", "{autopf}", "a:b", "NUL.txt", "trailing.", 'a"; b', "trailing ", "x/y", "x\\y"):
            self.assertFalse(build.safe_name(bad), bad)
        self.assertTrue(build.safe_name("Microsoft.UI.Xaml.dll"))

    def test_finish_launch_is_explicit_and_targets_only_installed_preview(self):
        source = (Path(__file__).parent / "Setup.iss").read_text(encoding="utf-8-sig")
        sections = source.split("[Run]\n")
        self.assertEqual(len(sections), 2, "require exactly one [Run] section")
        body = sections[1].split("\n[", 1)[0]
        entries = [line.strip() for line in body.splitlines()
                   if line.strip() and not line.lstrip().startswith(";")]
        self.assertEqual(len(entries), 1)
        fields = dict(tuple(item.strip().split(":", 1)) for item in entries[0].split(";"))
        self.assertEqual(set(fields), {"Filename", "Description", "WorkingDir", "Flags"})
        self.assertEqual(fields["Filename"].strip(), r'"{app}\{#PreviewExe}"')
        self.assertEqual(fields["WorkingDir"].strip(), '"{app}"')
        self.assertEqual(fields["Description"].strip(), '"{cm:LaunchPreview}"')
        self.assertEqual(set(fields["Flags"].split()),
                         {"postinstall", "unchecked", "skipifsilent", "nowait", "runasoriginaluser"})
        for language in ("en", "ar"):
            self.assertIn(f"\n{language}.LaunchPreview=", source)

    def test_inno_ownership_contract(self):
        source = (Path(__file__).parent / "Setup.iss").read_text(encoding="utf-8-sig")
        self.assertNotIn("WizardResizable=", source)
        for section in ("[UninstallRun]", "[UninstallDelete]", "[InstallDelete]", "[Registry]"):
            self.assertNotIn(section, source)
        for line in (
            "AppId={{4B746EB3-A4AE-4A38-8B33-EB20C67C9543}",
            "PrivilegesRequired=lowest", "CloseApplications=no", "RestartApplications=no",
            "DefaultDirName={#PreviewRoot}", "UninstallFilesDir={app}",
            "UninstallDisplayName={#PreviewName}",
            "if Result then Result := PayloadIsDirect;",
        ):
            self.assertIn(line, source)
        self.assertIn(r"{localappdata}\Bilalmesk\Session Recovery Preview", source)


if __name__ == "__main__":
    unittest.main()
