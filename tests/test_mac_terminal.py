"""Exercise the Personal Terminal supervisor with a fake CLI and PTYs on macOS."""

import fcntl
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

    def connect(self, home, project=None, tool=b"C", extra=()):
        master, slave = pty.openpty()
        self.addCleanup(os.close, master)
        env = dict.fromkeys(("CODEX_HOME", "CODEX_SQLITE_HOME", "OPENAI_API_KEY", "CODEX_API_KEY",
                             "GOOGLE_API_KEY", "GEMINI_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS",
                             "CODEX_ACCESS_TOKEN", "CODEX_THREAD_ID", "CODEX_SHELL"), "dummy")
        if extra:
            env.update(EXTRA1=str(extra[0]), EXTRA2=str(extra[-1]))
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
        fields = (self.cli, home, home / "tmp", project or self.project, self.data, *extra)
        channel.sendall(tool + bytes([len(extra)]) + b"".join(os.fsencode(field) + b"\0" for field in fields))
        return proc, channel, master

    def launch(self, home, tool=b"C", extra=()):
        proc, channel, master = self.connect(home, tool=tool, extra=extra)
        self.assertEqual(channel.recv(1), b"R")
        channel.sendall(b"G")
        self.assertEqual(channel.recv(1), b"S")
        self.assertTrue(select.select([master], [], [], 4)[0])
        self.assertEqual(os.read(master, 128).strip(), b"ready")
        return proc, channel, master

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
