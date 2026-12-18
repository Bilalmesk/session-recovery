"""Portable controls for the disposable legacy-file preservation check."""
import gzip
import json
import os
from pathlib import Path, PureWindowsPath
import shutil
import subprocess
import sys
import tempfile
import unittest
import uuid
from unittest.mock import patch

import legacy_preservation as fixture


SCRIPT = Path(__file__).with_name("legacy_preservation.py")
SNAPSHOT = "session-20261201-091000-000.json.gz"
UNDO = "session-20261201-091500-000.json.gz"
PHASES = ("baseline", "after-upgrade", "after-rollback", "after-uninstall")
ORIGINALS = (
    "legacy-home/installation.id",
    "legacy-home/config.json",
    "legacy-home/paused.json",
    f"legacy-home/snapshots/{SNAPSHOT}",
    f"legacy-home/snapshots/{UNDO}",
    "legacy-home/workspaces/Fixture workspace.json",
    "legacy-home/last-restore-checkpoint.json",
    "legacy-home/restore-history.json",
    "outside/fixture-export.txt",
    "outside/not-owned-by-installer.txt",
)


class LegacyPreservationTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.scratch = Path(temp.name).resolve()

    def call(self, *args):
        return subprocess.run(
            [sys.executable, str(SCRIPT), *map(str, args)],
            text=True, capture_output=True, timeout=10, check=False,
        )

    def seed(self):
        result = self.call("seed", self.scratch)
        self.assertEqual(result.returncode, 0, result.stderr)
        root = Path(result.stdout.strip())
        self.assertEqual(root.parent, self.scratch)
        self.assertRegex(root.name, r"\Asr-upgrade-fixture-[0-9a-f]{32}\Z")
        return root

    def check(self, root, phase="after-upgrade"):
        arguments = ["verify", root, "--phase", phase]
        if phase != "baseline":
            arguments += ["--observed-data-home", root / "legacy-home"]
        return self.call(*arguments)

    def test_all_phases_accept_the_exact_fixture_without_writing(self):
        root = self.seed()
        before = {p: ((root / p).read_bytes(), (root / p).stat().st_mtime_ns) for p in ORIGINALS}
        for phase in PHASES:
            with self.subTest(phase=phase):
                result = self.check(root, phase)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn(f"{phase}: 10 synthetic originals unchanged", result.stdout)
                self.assertNotIn(str(root), result.stdout)
        after = {p: ((root / p).read_bytes(), (root / p).stat().st_mtime_ns) for p in ORIGINALS}
        self.assertEqual(before, after)

    def test_seeded_legacy_records_look_up_the_same_local_ids_and_checkpoints(self):
        root = self.seed()
        home = root / "legacy-home"
        install_id = (home / "installation.id").read_text(encoding="utf-8")
        self.assertEqual(str(uuid.UUID(install_id)), install_id)
        config = json.loads((home / "config.json").read_bytes())
        self.assertIn(SNAPSHOT, config["pinnedSnapshots"])
        self.assertIn(SNAPSHOT, config["snapshotNotes"])
        self.assertIn("legacyFixtureUnknownSetting", config)
        for name, reason in ((SNAPSHOT, "manual"), (UNDO, "pre-restore")):
            payload = json.loads(gzip.decompress((home / "snapshots" / name).read_bytes()))
            self.assertEqual(payload["provenance"]["installationId"], install_id)
            self.assertEqual(payload["reason"], reason)
        pause = json.loads((home / "paused.json").read_bytes())
        self.assertIs(pause["paused"], True)
        checkpoint = json.loads((home / "last-restore-checkpoint.json").read_bytes())
        self.assertEqual(Path(checkpoint["Path"]), home / "snapshots" / UNDO)
        self.assertEqual(checkpoint["SnapshotName"], UNDO)
        history = json.loads((home / "restore-history.json").read_bytes())
        self.assertEqual(history[0]["Checkpoint"], checkpoint["Path"])
        self.assertIs(history[0]["Verified"], False)

    def test_different_seed_is_independent_and_old_bytes_are_not_replaced(self):
        old, new = self.seed(), self.seed()
        self.assertNotEqual(old, new)
        path = "legacy-home/installation.id"
        self.assertNotEqual((old / path).read_bytes(), (new / path).read_bytes())
        shutil.copyfile(new / path, old / path)
        self.assert_failure(old, path)
        self.assertEqual(self.check(new).returncode, 0)

    def assert_failure(self, root, label, phase="after-rollback"):
        result = self.check(root, phase)
        self.assertNotEqual(result.returncode, 0, result.stdout)
        self.assertIn(f"{phase}: {label}", result.stderr)
        self.assertNotIn(str(root), result.stderr)
        self.assertNotIn("unchanged", result.stdout)

    def test_every_missing_or_mutated_original_reports_and_fails(self):
        root = self.seed()
        for name in ORIGINALS:
            with self.subTest(name=name):
                path = root / name
                before = path.read_bytes()
                try:
                    path.unlink()
                    self.assert_failure(root, name)
                    changed = bytes([before[0] ^ 1]) + before[1:]
                    path.write_bytes(changed)
                    # One changed byte, same length. Do not accept a rewrite
                    # or an unverified existing file as a replacement.
                    self.assert_failure(root, name, "after-uninstall")
                    self.assertEqual(path.read_bytes(), changed)
                finally:
                    path.write_bytes(before)
        self.assertEqual(self.check(root).returncode, 0)

    def test_unowned_additions_are_not_read_or_deleted(self):
        root = self.seed()
        extra = root / "outside" / "extra-local-file.txt"
        extra.write_bytes(b"unrelated synthetic value")
        self.assertEqual(self.check(root).returncode, 0)
        self.assertEqual(extra.read_bytes(), b"unrelated synthetic value")

    def test_same_size_truncated_or_missing_marker_never_admits_other_files(self):
        root = self.seed()
        marker = root / "fixture.owner"
        before = marker.read_bytes()
        for bad in (b"", b"x" * len(before)):
            marker.write_bytes(bad)
            self.assert_failure(root, "fixture.owner")
        marker.unlink()
        self.assert_failure(root, "fixture.owner")

    def test_each_non_baseline_phase_requires_the_exact_observed_data_home(self):
        root, other = self.seed(), self.seed()
        for phase in PHASES[1:]:
            with self.subTest(phase=phase):
                missing = self.call("verify", root, "--phase", phase)
                self.assertNotEqual(missing.returncode, 0, missing.stdout)
                self.assertIn("observed data home", missing.stderr)
                for wrong in (other / "legacy-home", root / "outside", root / ".." / root.name / "legacy-home"):
                    result = self.call("verify", root, "--phase", phase,
                                       "--observed-data-home", wrong)
                    self.assertNotEqual(result.returncode, 0, result.stdout)
                    self.assertIn("observed data home", result.stderr)
                    self.assertNotIn(str(wrong), result.stderr)

    def test_wrong_root_and_unknown_phase_are_refused(self):
        root = self.seed()
        self.assertNotEqual(self.check(root / "legacy-home").returncode, 0)
        self.assertNotEqual(self.check(self.scratch).returncode, 0)
        self.assertNotEqual(self.check(root, "not-a-checkpoint").returncode, 0)

    def test_file_and_directory_links_to_byte_identical_originals_are_refused(self):
        root = self.seed()
        home = root / "legacy-home"
        config = home / "config.json"
        foreign = self.scratch / "foreign-synthetic"
        foreign.write_bytes(config.read_bytes())
        config.unlink()
        try:
            config.symlink_to(foreign)
        except OSError:
            self.skipTest("link creation unavailable")
        self.assert_failure(root, "legacy-home/config.json")
        config.unlink()
        config.write_bytes(foreign.read_bytes())
        old = self.scratch / "other-legacy-home"
        home.rename(old)
        home.symlink_to(old, target_is_directory=True)
        self.assert_failure(root, "legacy-home/config.json")

    def test_hard_link_with_equal_bytes_is_not_an_owned_original(self):
        root = self.seed()
        path = root / "legacy-home" / "installation.id"
        other = self.scratch / "synthetic-other-id"
        other.write_bytes(path.read_bytes())
        path.unlink()
        try:
            os.link(other, path)
        except OSError:
            self.skipTest("hard-link creation unavailable")
        self.assert_failure(root, "legacy-home/installation.id")
        self.assertTrue(other.is_file())


class WindowsFixedDrivePolicyTests(unittest.TestCase):
    def test_only_affirmative_fixed_type_is_accepted_with_trailing_separator(self):
        path = PureWindowsPath(r"C:\isolated\fixture")
        with patch.object(fixture, "windows_drive_type", return_value=3) as classify:
            fixture.require_windows_fixed_drive(path)
            classify.assert_called_once_with(path.anchor)
        for status in (0, 1, 2, 4, 5, 6, 255):
            with self.subTest(type_code=status), patch.object(
                fixture, "windows_drive_type", return_value=status
            ):
                with self.assertRaisesRegex(ValueError, "fixed local drive"):
                    fixture.require_windows_fixed_drive(path)

    def test_unc_device_and_nonabsolute_paths_fail_before_classification(self):
        for spelling in (r"\\host\share\lab", r"\\?\C:\lab", r"\\.\C:\lab", r"C:lab"):
            with self.subTest(spelling=spelling), patch.object(fixture, "windows_drive_type") as classify:
                with self.assertRaisesRegex(ValueError, "fixed local drive"):
                    fixture.require_windows_fixed_drive(PureWindowsPath(spelling))
                classify.assert_not_called()

    def test_unavailable_system_classification_does_not_fall_back(self):
        path = PureWindowsPath(r"C:\isolated")
        for failure in (ImportError, AttributeError, OSError):
            with self.subTest(failure=failure), patch.object(
                fixture, "windows_drive_type", side_effect=failure
            ):
                with self.assertRaisesRegex(ValueError, "fixed local drive"):
                    fixture.require_windows_fixed_drive(path)


if __name__ == "__main__":
    unittest.main()
