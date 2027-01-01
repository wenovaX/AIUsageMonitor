"""Run with python3 -B tests/test_mac_personal_migration.py on macOS."""

import importlib.util
import json
import os
from pathlib import Path
import stat
import sys
import tempfile
import unittest
from unittest.mock import patch
from uuid import uuid4


ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("migration", ROOT / "scripts/migrate-mac-personal.py")
migration = importlib.util.module_from_spec(spec)
spec.loader.exec_module(migration)


class MacIdentity(unittest.TestCase):
    def test_display_name_does_not_change_storage(self):
        home = Path("/Users/fixture")
        sandbox, personal = migration.locations(home)
        folder = Path("Library/Application Support/AIUsageMonitor")
        self.assertEqual(sandbox, home / "Library/Containers/com.wenovax.aiusagemonitor/Data" / folder)
        self.assertEqual(personal, home / folder)

    def test_running_app_still_blocks_migration(self):
        with patch.object(migration.subprocess, "run") as run:
            run.return_value.returncode = 0
            with self.assertRaisesRegex(migration.Refused, "AI Deck"):
                migration.require_stopped()
            self.assertEqual(run.call_args.args[0], ["/usr/bin/pgrep", "-x", "AIUsageMonitor"])


@unittest.skipUnless(sys.platform == "darwin", "macOS exclusive rename")
class PersonalMigration(unittest.TestCase):
    def setUp(self):
        work = ROOT / "build/temp/work/mac-migration-tests"
        work.mkdir(parents=True, exist_ok=True)
        temp = tempfile.TemporaryDirectory(dir=work)
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name) / "space 한글"
        self.sandbox, self.personal = migration.locations(self.home)
        self.personal.parent.mkdir(parents=True)
        self.data = self.sandbox / "userdata/data"
        self.data.mkdir(parents=True)
        self.codex, self.agy = [], []
        for index in range(2):
            profile, account, gen = uuid4(), uuid4(), uuid4()
            self.codex.append(dict(id=str(uuid4()), email=f"c{index}@example.invalid", CliProfileId=str(profile)))
            self.agy.append(dict(id=str(account), email=f"a{index}@example.invalid"))
            self.profile = self.data / "codex-profiles" / profile.hex
            tmp = self.profile / "tmp/tools"
            tmp.mkdir(parents=True)
            self.auth = self.profile / "auth.json"
            self.auth.write_text("{}")
            (tmp / "apply_patch").symlink_to(self.home / "bin/codex")
            self.active = self.data / "agy-profiles" / account.hex / gen.hex
            self.active.mkdir(parents=True)
            (self.active / "fixture").write_text(str(index))
            (self.active / "local-link").symlink_to("fixture")
            self.marker = self.active.parent / "current"
            self.marker.write_text(gen.hex)
        (self.data / "codex_accounts.json").write_text(json.dumps(self.codex), encoding="utf-8-sig")
        (self.data / "accounts.json").write_text(json.dumps(self.agy))
        for name in ("account_aliases", "tokens", "notification_settings"):
            (self.data / (name + ".json")).write_text("{}")
        (self.data.parent / "theme.json").write_text("{}")
        stopped = patch.object(migration, "require_stopped")
        self.check = stopped.start()
        self.addCleanup(stopped.stop)

    def apply(self, **kwargs):
        return migration.migrate(self.home, apply=True, **kwargs)

    def reject(self, **kwargs):
        with self.assertRaises((migration.Refused, OSError, ValueError)):
            self.apply(**kwargs)
        self.assertTrue(self.data.is_dir())
        self.assertFalse(self.personal.exists())

    def test_personal_location_must_match_default_and_marker(self):
        self.apply()
        marker = uuid4()
        (self.personal / "userdata/.aiusage-id").write_text(marker.hex)
        selector = self.personal / "storage-v1.json"
        state = {"Version": 1, "Id": str(marker), "Current": {"Mode": 0, "Parent": None}, "Pending": None}
        for change in ({"Current": {"Mode": 1, "Parent": None}}, {"Id": str(uuid4())}, {"Pending": {"Mode": 1}}):
            selector.write_text(json.dumps({**state, **change}))
            with self.assertRaises(migration.Refused):
                self.apply(rollback=True)
        selector.write_text(json.dumps(state))
        self.apply(rollback=True)
        self.apply()
        self.assertEqual((self.personal / "userdata/.aiusage-id").read_text(), marker.hex)

    def test_move_and_rollback(self):
        self.assertEqual(migration.migrate(self.home), (2, 2))
        self.assertFalse(self.personal.exists())
        inode = self.data.stat().st_ino
        self.assertEqual(self.apply(expected=(2, 2)), (2, 2))
        self.assertFalse(self.data.exists())
        for folder in [self.personal, self.personal / "userdata"]:
            self.assertEqual(stat.S_IMODE(folder.stat().st_mode), 0o700)
        self.assertEqual(inode, (self.personal / "userdata/data").stat().st_ino)
        self.assertTrue((self.personal / "userdata/theme.json").is_file())
        self.assertEqual(self.apply(rollback=True), (2, 2))
        self.assertFalse((self.personal / "userdata").exists())
        self.assertEqual(inode, self.data.stat().st_ino)
        self.assertEqual(os.readlink(self.active / "local-link"), "fixture")
        self.assertTrue((self.profile / "tmp/tools/apply_patch").is_symlink())

    def test_active_app_and_pending_cleanup(self):
        self.check.side_effect = migration.Refused("busy")
        self.reject()
        self.check.side_effect = None
        (self.data / ("cleanup-" + uuid4().hex + ".json")).write_text("{}")
        self.reject()

    def test_conflict_never_merged(self):
        (self.personal / "userdata").mkdir(parents=True)
        with self.assertRaises(migration.Refused):
            self.apply()
        self.assertTrue(self.data.is_dir())
        self.assertFalse(list((self.personal / "userdata").iterdir()))

    def test_post_move_failure_restores_source(self):
        inspect = migration.manifest
        with migration.directory(self.data.parent) as fd:
            old = inspect(fd)
        with patch.object(migration, "manifest", side_effect=[old, {}]):
            with self.assertRaisesRegex(migration.Refused, "Restored"):
                self.apply()
        self.assertFalse((self.personal / "userdata").exists())
        with migration.directory(self.data.parent) as fd:
            self.assertEqual(old, inspect(fd))

    def test_count_and_duplicate_profile(self):
        self.reject(expected=(3, 2))
        self.codex[1]["CliProfileId"] = self.codex[0]["CliProfileId"]
        (self.data / "codex_accounts.json").write_text(json.dumps(self.codex))
        self.reject()

    def test_missing_auth_and_redirected_marker(self):
        self.auth.unlink()
        self.reject()
        self.auth.write_text("{}")
        self.marker.unlink()
        self.reject()
        self.marker.write_text(uuid4().hex)
        self.reject()
        self.marker.unlink()
        self.marker.symlink_to(self.active / "fixture")
        self.reject()

    def test_cross_account_credential_link(self):
        (self.active / "foreign").symlink_to(os.path.relpath(self.auth, self.active))
        self.reject()

    def test_redirected_destination_parent(self):
        self.personal.symlink_to(self.sandbox)
        with self.assertRaises(migration.Refused):
            self.apply()
        self.assertTrue(self.data.is_dir())

    def test_late_destination_never_replaced(self):
        real_move = migration.move_exclusive

        def race(src, dst):
            (self.personal / "userdata").mkdir()
            real_move(src, dst)

        with patch.object(migration, "move_exclusive", side_effect=race):
            with self.assertRaises(migration.Refused):
                self.apply()
        self.assertTrue(self.data.is_dir())
        self.assertFalse(list((self.personal / "userdata").iterdir()))


if __name__ == "__main__":
    unittest.main()
