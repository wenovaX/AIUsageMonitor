"""Exercise the Personal Terminal supervisor with a fake CLI and PTYs on macOS."""

import fcntl
import hashlib
import os
from pathlib import Path
import pty
import select
import signal
import socket
import subprocess
import sys
import tempfile
import time
import unittest


ROOT = Path(__file__).resolve().parents[1]
FAKE = """#!/bin/sh
set -eu
[ -t 0 ] && [ -t 1 ] && [ -t 2 ] || exit 10
if [ -n "${RESUME_ID-}" ]; then
    if [ "$1" = --no-server ]; then
        [ "$#" = 3 ] && [ "$3" = "$RESUME_ID" ] || exit 21
        [ "$2" = --conversation ] && [ "$HOME" = "$EXPECTED" ] &&
            [ "$AGY_CLI_DISABLE_AUTO_UPDATE" = true ] && [ -z "${CODEX_HOME+x}${CODEX_SQLITE_HOME+x}" ] || exit 22
    else
        [ "$#" = 5 ] && [ "$1" = --no-daemon ] && [ "$2" = -c ] &&
            [ "$3" = cli_auth_credentials_store=file ] && [ "$4" = resume ] && [ "$5" = "$RESUME_ID" ] &&
            [ "$CODEX_HOME" = "$EXPECTED" ] && [ "$CODEX_SQLITE_HOME" = "$EXPECTED_DATABASE" ] || exit 23
        if [ -n "${MANAGED_RESUME-}" ]; then
            [ "$TMP" = "$EXPECTED/tmp" ] && [ "$TMPDIR" = "$TMP" ] && [ "$TEMP" = "$TMP" ] || exit 13
        fi
    fi
    [ -z "${GOOGLE_API_KEY+x}${GEMINI_API_KEY+x}${AGY_ADC_AUTH+x}${GOOGLE_APPLICATION_CREDENTIALS+x}" ] || exit 24
    [ -z "${AIDECK_OPENAI_API_KEY+x}${AGY_CLI_FORCE_FILE_TOKEN_STORAGE+x}${AGY_HOME+x}${AGY_CLI_HOME+x}" ] || exit 25
    [ -z "${CODEX_AUTH_TOKEN+x}${CODEX_INTERNAL_ORIGINATOR_OVERRIDE+x}${CODEX_REMOTE+x}${CODEX_REMOTE_TOKEN+x}" ] || exit 26
    [ -z "${OPENAI_BASE_URL+x}${OPENAI_API_BASE+x}${GOOGLE_GEMINI_BASE_URL+x}${NODE_OPTIONS+x}" ] || exit 27
    [ -z "${GOOGLE_CLOUD_PROJECT+x}${GOOGLE_CLOUD_QUOTA_PROJECT+x}${CLOUDSDK_CONFIG+x}" ] || exit 28
    [ -z "${CLOUDSDK_AUTH_ACCESS_TOKEN+x}${GOOGLE_OAUTH_ACCESS_TOKEN+x}${GEMINI_CLI_HOME+x}" ] || exit 29
else
    if [ "$1" = --no-server ]; then
        shift
        [ "$HOME" = "$EXPECTED" ] && [ "$XDG_CONFIG_HOME" = "$HOME/.config" ] &&
            [ "$XDG_DATA_HOME" = "$HOME/.local/share" ] && [ "$XDG_CACHE_HOME" = "$HOME/.cache" ] &&
            [ "$AGY_CLI_DISABLE_AUTO_UPDATE" = true ] && [ "$AGY_CLI_FORCE_FILE_TOKEN_STORAGE" = 1 ] || exit 17
        [ -z "${GOOGLE_API_KEY+x}${GEMINI_API_KEY+x}${AGY_ADC_AUTH+x}${GOOGLE_APPLICATION_CREDENTIALS+x}${CODEX_HOME+x}" ] || exit 18
    else
        [ "$1" = --no-daemon ] && [ "$2" = -c ] &&
            [ "$3" = cli_auth_credentials_store=file ] || exit 11
        shift 3
        [ "$CODEX_HOME" = "$EXPECTED" ] && [ "$CODEX_SQLITE_HOME" = "$EXPECTED" ] || exit 12
    fi
    if [ -n "${EXTRA1-}" ]; then
        [ "$#" = 4 ] && [ "$1" = --add-dir ] && [ "$2" = "$EXTRA1" ] &&
            [ "$3" = --add-dir ] && [ "$4" = "$EXTRA2" ] || exit 19
    else
        [ "$#" = 0 ] || exit 20
    fi
    [ "$TMP" = "$EXPECTED/tmp" ] && [ "$TMPDIR" = "$TMP" ] && [ "$TEMP" = "$TMP" ] || exit 13
fi
[ -z "${OPENAI_API_KEY+x}${CODEX_API_KEY+x}${CODEX_ACCESS_TOKEN+x}${CODEX_THREAD_ID+x}${CODEX_SHELL+x}" ] || exit 14
[ . -ef "$PROJECT" ] || exit 15
echo ready
read -r action
[ "$action" != interrupt ] || exit 130
[ "$action" = done ] || exit 16
"""


def locked(path):
    fd = os.open(path, os.O_RDONLY)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return False
    except BlockingIOError:
        return True
    finally:
        os.close(fd)


@unittest.skipUnless(sys.platform == "darwin", "Mac Catalyst Personal only")
class TerminalTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        work = ROOT / "build/temp/work/terminal-tests"
        work.mkdir(parents=True, exist_ok=True)
        temp = tempfile.TemporaryDirectory(dir=work)
        cls.addClassCleanup(temp.cleanup)
        cls.root = Path(temp.name)
        cls.supervisor = cls.root / "supervisor"
        subprocess.run(["xcrun", "--sdk", "macosx", "clang", "-Wall", "-Wextra", "-Werror",
                        ROOT / "Platforms/MacCatalyst/Terminal.c", "-o", cls.supervisor],
                       env=dict(os.environ, TMPDIR=temp.name, CLANG_MODULE_CACHE_PATH=temp.name), check=True)
        cls.cli = cls.root / "fake codex"
        cls.cli.write_text(FAKE)
        cls.cli.chmod(0o700)

    def setUp(self):
        temp = tempfile.TemporaryDirectory(dir=self.root)
        self.addCleanup(temp.cleanup)
        self.project = Path(temp.name) / "작업 ' $name & (1);"
        self.project.mkdir()
        self.data = Path(temp.name) / "userdata"
        self.a, self.b = [self.data / "data/codex-profiles" / (i * 32) for i in "ab"]
        for home in (self.a, self.b):
            (home / "tmp").mkdir(parents=True)
            (home / "auth.json").write_text("{}")
        self.server = socket.socket(socket.AF_UNIX)
        self.addCleanup(self.server.close)
        self.server.settimeout(4)
        # Keep the address short enough for Darwin's 104-byte sun_path.
        self.address = str(self.root / "s")
        if len(os.fsencode(self.address)) >= 104:
            self.skipTest("Use a shorter checkout path for Darwin Unix sockets")
        self.server.bind(self.address)
        self.addCleanup(os.unlink, self.address)
        self.server.listen()

    def connect(self, home, project=None, tool=b"C", extra=(), *, conversation=None, database=None):
        master, slave = pty.openpty()
        self.addCleanup(os.close, master)
        env = dict.fromkeys(("CODEX_HOME", "CODEX_SQLITE_HOME", "OPENAI_API_KEY", "CODEX_API_KEY",
                             "GOOGLE_API_KEY", "GEMINI_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS",
                             "CODEX_ACCESS_TOKEN", "CODEX_THREAD_ID", "CODEX_SHELL"), "dummy")
        if extra:
            env.update(EXTRA1=str(extra[0]), EXTRA2=str(extra[-1]))
        if conversation is not None:
            env.update(dict.fromkeys(("CODEX_AUTH_TOKEN", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE", "CODEX_REMOTE",
                                      "CODEX_REMOTE_TOKEN", "OPENAI_BASE_URL", "OPENAI_API_BASE", "GOOGLE_GEMINI_BASE_URL",
                                      "NODE_OPTIONS", "GOOGLE_CLOUD_PROJECT", "GOOGLE_CLOUD_QUOTA_PROJECT", "CLOUDSDK_CONFIG",
                                      "CLOUDSDK_AUTH_ACCESS_TOKEN", "GOOGLE_OAUTH_ACCESS_TOKEN", "GEMINI_CLI_HOME"), "dummy"))
            env.update(RESUME_ID=conversation, EXPECTED_DATABASE=str(database), AGY_CLI_FORCE_FILE_TOKEN_STORAGE="1",
                       AIDECK_OPENAI_API_KEY="dummy", AGY_HOME="dummy", AGY_CLI_HOME="dummy")
            if tool == b"R":
                env.update(MANAGED_RESUME="1", EXPECTED_DATABASE=str(home))
        env.update(HOME=str(self.root), PATH="/usr/bin:/bin", EXPECTED=str(home), PROJECT=str(self.project))
        try:
            proc = subprocess.Popen([self.supervisor, self.address], env=env, start_new_session=True,
                                    stdin=slave, stdout=slave, stderr=slave)
        finally:
            os.close(slave)

        def cleanup():
            if proc.poll() is None:
                os.killpg(proc.pid, signal.SIGKILL)
                proc.wait(timeout=4)
        self.addCleanup(cleanup)
        channel, _ = self.server.accept()
        self.addCleanup(channel.close)
        channel.settimeout(4)
        fields = (self.cli, home, database or home / "tmp", project or self.project, self.data, *extra)
        if conversation is not None:
            fields += (conversation,)
        channel.sendall(tool + bytes([len(extra)]) + b"".join(os.fsencode(field) + b"\0" for field in fields))
        return proc, channel, master

    def launch(self, home, tool=b"C", extra=(), **kwargs):
        proc, channel, master = self.connect(home, tool=tool, extra=extra, **kwargs)
        self.assertEqual(channel.recv(1), b"R")
        channel.sendall(b"G")
        self.assertEqual(channel.recv(1), b"S")
        self.assertTrue(select.select([master], [], [], 4)[0])
        self.assertEqual(os.read(master, 128).strip(), b"ready")
        return proc, channel, master

    def test_registered_resume_uses_profile_database_and_lease(self):
        thread = "0173abca-baea-4ca1-93a0-1c803ca87d77"
        proc, channel, tty = self.launch(self.a, b"R", conversation=thread)
        self.assertTrue(locked(self.a / ".aiusage-terminal"))
        self.assertTrue(locked(self.data))
        self.assertFalse(list(self.data.glob(".aideck-resume-*")))
        for tool, value in ((b"C", None), (b"R", thread)):
            duplicate, _, _ = self.connect(self.a, tool=tool, conversation=value)
            self.assertNotEqual(duplicate.wait(timeout=4), 0)
        os.write(tty, b"done\n")
        self.assertEqual(channel.recv(1), b"0")
        self.assertEqual(proc.wait(timeout=4), 0)
        self.assertFalse(locked(self.a / ".aiusage-terminal"))
        self.assertFalse(locked(self.data))
        self.assertEqual((self.a / "auth.json").read_text(), "{}")

    def test_registered_resume_rejects_invalid_or_changed_request(self):
        thread = "0173abca-baea-4ca1-93a0-1c803ca87d77"
        for value, extra, db in (("--bad-option", (), None), ("00000000-0000-0000-0000-000000000000", (), None),
                                 (thread, (self.project,), None), (thread, (), self.b / "tmp")):
            proc, _, _ = self.connect(self.a, tool=b"R", conversation=value, extra=extra, database=db)
            self.assertNotEqual(proc.wait(timeout=4), 0)
        for changed in (None, self.project, self.a / "tmp"):
            proc, channel, _ = self.connect(self.a, tool=b"R", conversation=thread)
            self.assertEqual(channel.recv(1), b"R")
            self.assertTrue(locked(self.a / ".aiusage-terminal"))
            if changed:
                changed.rename(changed.with_suffix(".old"))
                changed.mkdir()
                channel.sendall(b"G")
            else:
                channel.close()
            self.assertNotEqual(proc.wait(timeout=4), 0)
            self.assertFalse(locked(self.a / ".aiusage-terminal"))
            self.assertFalse(locked(self.data))

    def test_external_resume_with_original_database_and_temporary_lease(self):
        original = self.project.parent / "profile ' $ &"
        database = self.project.parent / "codex state"
        agy = original / ".gemini/antigravity-cli"
        database.mkdir()
        agy.mkdir(parents=True)
        thread = "0173abca-baea-4ca1-93a0-1c803ca87d77"
        marker = self.data / (".aideck-resume-" + hashlib.sha256(thread.encode()).hexdigest().upper())
        for tool, folder in ((b"c", database), (b"a", agy)):
            initial = list(original.rglob("*"))
            started, channel, tty = self.launch(original, tool, conversation=thread, database=folder)
            self.assertTrue(locked(marker))
            duplicate, _, _ = self.connect(original, tool=tool, conversation=thread, database=folder)
            self.assertNotEqual(duplicate.wait(timeout=4), 0)
            self.assertTrue(locked(marker))
            os.write(tty, b"done\n")
            self.assertEqual(channel.recv(1), b"0")
            self.assertEqual(started.wait(timeout=4), 0)
            self.assertFalse(marker.exists())
            self.assertEqual(initial, list(original.rglob("*")))
            self.assertEqual(list(database.iterdir()), [])

    def test_external_rejects_changed_project_ambiguous_paths_and_cancel(self):
        original = self.project.parent / "original"
        original.mkdir()
        thread = "0173abca-baea-4ca1-93a0-1c803ca87d77"
        for tool, value, extra in ((b"c", "--bad-option", ()), (b"c", "00000000-0000-0000-0000-000000000000", ()),
                                   (b"a", thread, ()), (b"c", thread, (self.project,))):
            proc, _, _ = self.connect(original, tool=tool, conversation=value, database=original, extra=extra)
            self.assertNotEqual(proc.wait(timeout=4), 0)
        database = self.project.parent / "database"
        database.mkdir()
        for changed in (None, self.project, database, original):
            proc, channel, _ = self.connect(original, tool=b"c", conversation=thread, database=database)
            self.assertEqual(channel.recv(1), b"R")
            if changed:
                changed.rename(changed.with_suffix(".old"))
                changed.mkdir()
                channel.sendall(b"G")
            else:
                channel.close()
            self.assertNotEqual(proc.wait(timeout=4), 0)
            self.assertFalse(list(self.data.glob(".aideck-resume-*")))
        self.assertFalse(list(original.iterdir()))

    def test_external_lease_survives_supervisor_kill_and_blocks_duplicates(self):
        thread = "0173abca-baea-4ca1-93a0-1c803ca87d77"
        marker = self.data / (".aideck-resume-" + hashlib.sha256(thread.encode()).hexdigest().upper())
        home = self.project.parent / "native"
        home.mkdir()
        proc, channel, master = self.launch(home, b"c", conversation=thread, database=home)
        channel.close()
        proc.kill()
        proc.wait(timeout=4)
        try:
            self.assertTrue(locked(marker))
            duplicate, _, _ = self.connect(home, tool=b"c", conversation=thread, database=home)
            self.assertNotEqual(duplicate.wait(timeout=4), 0)
        finally:
            os.write(master, b"done\n")
        deadline = time.monotonic() + 4
        while locked(marker) and time.monotonic() < deadline:
            time.sleep(.02)
        self.assertFalse(locked(marker))
        retry, reply, tty = self.launch(home, b"c", conversation=thread, database=home)
        os.write(tty, b"done\n")
        self.assertEqual(reply.recv(1), b"0")
        self.assertEqual(retry.wait(timeout=4), 0)
        self.assertFalse(marker.exists())

    def test_isolation_exclusion_and_exit(self):
        a, ca, tty_a = self.launch(self.a)
        b, cb, tty_b = self.launch(self.b)
        duplicate, cd, _ = self.connect(self.a)
        self.assertEqual(cd.recv(1), b"")
        self.assertNotEqual(duplicate.wait(timeout=4), 0)
        self.assertTrue(locked(self.data))
        os.write(tty_a, b"done\n")
        self.assertEqual(ca.recv(1), b"0")
        self.assertEqual(a.wait(timeout=4), 0)
        self.assertFalse(locked(self.a / ".aiusage-terminal"))
        self.assertTrue(locked(self.b / ".aiusage-terminal"))
        self.assertTrue(locked(self.data))
        os.write(tty_b, b"error\n")
        self.assertEqual(cb.recv(1), b"1")
        self.assertEqual(b.wait(timeout=4), 16)
        self.assertFalse(locked(self.data))

    def test_agy_two_homes_and_missing_or_redirected_login(self):
        login = ".gemini/antigravity-cli/antigravity-oauth-token-unified"
        # A Codex login must never satisfy an agy request.
        for tool in (b"A", b"?"):
            proc, _, _ = self.connect(self.a, tool=tool)
            self.assertNotEqual(proc.wait(timeout=4), 0)
        for home in (self.a, self.b):
            (home / login).parent.mkdir(parents=True)
            (home / login).write_text("fake")
        a, ca, ta = self.launch(self.a, b"A")
        b, cb, tb = self.launch(self.b, b"A")
        duplicate, _, _ = self.connect(self.a, tool=b"A")
        self.assertNotEqual(duplicate.wait(timeout=4), 0)
        os.write(ta, b"done\n")
        self.assertEqual(ca.recv(1), b"0")
        self.assertEqual(a.wait(timeout=4), 0)
        self.assertFalse(locked(self.a / ".aiusage-terminal"))
        self.assertTrue(locked(self.b / ".aiusage-terminal"))
        (self.a / login).unlink()
        (self.a / login).symlink_to(self.b / login)
        proc, _, _ = self.connect(self.a, tool=b"A")
        self.assertNotEqual(proc.wait(timeout=4), 0)
        os.write(tb, b"done\n")
        self.assertEqual(cb.recv(1), b"0")
        self.assertEqual(b.wait(timeout=4), 0)
        self.assertFalse(locked(self.data))

    def test_multi_folder_arguments_and_rejection(self):
        login = self.a / ".gemini/antigravity-cli/antigravity-oauth-token-unified"
        login.parent.mkdir(parents=True)
        login.write_text("fake")
        extra = (self.project / "two words", self.project / "한글 ' $(exit 9)")
        for folder in extra:
            folder.mkdir()
        for tool in (b"C", b"A"):
            proc, channel, tty = self.launch(self.a, tool, extra)
            os.write(tty, b"done\n")
            self.assertEqual(channel.recv(1), b"0")
            self.assertEqual(proc.wait(timeout=4), 0)
        for bad in [(self.root / "gone",), (Path("relative"),), (login,), extra * 4]:
            proc, _, _ = self.connect(self.a, extra=bad)
            self.assertNotEqual(proc.wait(timeout=4), 0)

    def test_user_interrupt_releases_profile_without_error_alert(self):
        proc, channel, tty = self.launch(self.a)
        os.write(tty, b"interrupt\n")
        self.assertEqual(channel.recv(1), b"0")
        self.assertEqual(proc.wait(timeout=4), 130)
        self.assertFalse(locked(self.a / ".aiusage-terminal"))

    def test_cancel_before_handoff(self):
        proc, channel, _ = self.connect(self.a)
        self.assertEqual(channel.recv(1), b"R")
        channel.close()
        self.assertNotEqual(proc.wait(timeout=4), 0)
        self.assertFalse(locked(self.a / ".aiusage-terminal"))
        self.assertFalse(locked(self.data))

    def test_migration_blocks_launch(self):
        fd = os.open(self.data, os.O_RDONLY)
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            proc, channel, _ = self.connect(self.a)
            self.assertEqual(channel.recv(1), b"")
            self.assertNotEqual(proc.wait(timeout=4), 0)
        finally:
            os.close(fd)

    def test_reject_bad_paths(self):
        for bad in (self.root / "missing", Path("relative")):
            proc, _, _ = self.connect(self.a, bad)
            self.assertNotEqual(proc.wait(timeout=4), 0)
        auth = self.a / "auth.json"
        auth.unlink()
        auth.symlink_to(self.b / "auth.json")
        proc, _, _ = self.connect(self.a)
        self.assertNotEqual(proc.wait(timeout=4), 0)
        (self.b / ".aiusage-terminal").symlink_to(self.b / "auth.json")
        proc, _, _ = self.connect(self.b)
        self.assertNotEqual(proc.wait(timeout=4), 0)
        self.assertFalse(locked(self.data))

    def test_interrupted_terminal(self):
        proc, channel, _ = self.launch(self.a)
        os.killpg(proc.pid, signal.SIGHUP)
        self.assertEqual(channel.recv(1), b"0")  # Closing the window should not raise an app error.
        self.assertEqual(proc.wait(timeout=4), 128 + signal.SIGHUP)
        self.assertFalse(locked(self.data))

    def test_monitor_exit_then_supervisor_kill(self):
        proc, channel, master = self.launch(self.a)
        channel.close()
        proc.kill()
        proc.wait(timeout=4)
        try:
            self.assertTrue(locked(self.a / ".aiusage-terminal"))
            self.assertTrue(locked(self.data))
        finally:
            os.write(master, b"done\n")
        deadline = time.monotonic() + 4
        while locked(self.data) and time.monotonic() < deadline:
            time.sleep(.02)
        self.assertFalse(locked(self.data))
        self.assertFalse(locked(self.a / ".aiusage-terminal"))


if __name__ == "__main__":
    unittest.main()
