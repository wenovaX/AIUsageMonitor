"""Move Mac CLI profiles and settings together between the sandbox and Personal."""

import argparse
import ctypes
from contextlib import contextmanager, ExitStack
import fcntl
import hashlib
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
from uuid import UUID


class Refused(Exception):
    pass


def locations(home):
    container = home / "Library/Containers/com.wenovax.aiusagemonitor/Data"
    suffix = "Library/Application Support/AIUsageMonitor"
    return container / suffix, home / suffix


def require_stopped():
    result = subprocess.run(["/usr/bin/pgrep", "-x", "AIUsageMonitor"], stdout=subprocess.DEVNULL)
    if result.returncode != 1:
        raise Refused("Quit AI Deck and any older versions of AIUsageMonitor before moving data.")


@contextmanager
def directory(path, parent=None):
    fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
    try:
        if os.fstat(fd).st_uid != os.getuid():
            raise Refused("Unexpected directory owner.")
        yield fd
    finally:
        os.close(fd)


def move_exclusive(source, destination):
    # Darwin RENAME_EXCL is atomic, never merges directories and fails across volumes.
    rename = ctypes.CDLL(None, use_errno=True).renameatx_np
    rename.argtypes = (ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint)
    if rename(source, b"userdata", destination, b"userdata", 0x00000004):
        raise Refused("Exclusive move failed. Check destination, permissions and volume.")


def manifest(root):
    """Hash files, never follow links or read device files. Keys stay in memory."""
    entries = {}

    def walk(folder, parent):
        for name in os.listdir(folder):
            path = parent / name
            info = os.stat(name, dir_fd=folder, follow_symlinks=False)
            if info.st_uid != os.getuid() or info.st_dev != device:
                raise Refused("Unexpected owner or volume in userdata.")
            if stat.S_ISLNK(info.st_mode):
                entries[path] = ("link", os.readlink(name, dir_fd=folder))
            elif stat.S_ISDIR(info.st_mode):
                entries[path] = ("dir",)
                with directory(name, folder) as child:
                    walk(child, path)
            elif stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
                digest = hashlib.sha256()
                fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=folder)
                with os.fdopen(fd, "rb") as stream:
                    if not os.path.samestat(info, os.fstat(fd)):
                        raise Refused("A file changed during inspection.")
                    for block in iter(lambda: stream.read(1024 * 1024), b""):
                        digest.update(block)
                entries[path] = ("file", info.st_size, digest.digest())
            else:
                raise Refused("Unexpected special file or hard link in userdata.")

    device = os.fstat(root).st_dev
    walk(root, Path())
    return entries


def validate(root, tree, entries, expected):
    data = Path("data")
    if entries.get(data) != ("dir",) or any(p.match("data/cleanup-*.json") for p in entries):
        raise Refused("Missing data directory or unfinished account cleanup.")

    def read(path):
        if entries.get(path, (None,))[0] != "file":
            raise Refused("Missing or redirected account record.")
        with ExitStack() as stack:
            parent = tree
            for component in path.parent.parts:
                parent = stack.enter_context(directory(component, parent))
            fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
            with os.fdopen(fd, "rb") as stream:
                if not stat.S_ISREG(os.fstat(fd).st_mode):
                    raise Refused("Expected a regular account record.")
                raw = stream.read()
        if hashlib.sha256(raw).digest() != entries[path][2]:
            raise Refused("Account data changed during inspection.")
        return raw.decode("utf-8-sig")

    def guid(value):
        if not isinstance(value, str) or len(value) not in (32, 36):
            raise Refused("Invalid account or profile identifier.")
        parsed = UUID(value)
        if not parsed.int or value.lower() not in (str(parsed), parsed.hex):
            raise Refused("Invalid account or profile identifier.")
        return parsed.hex

    for name in ("notification_settings.json", "account_aliases.json", "tokens.json"):
        if data / name in entries and not isinstance(json.loads(read(data / name)), dict):
            raise Refused("Invalid settings or token store.")

    codex, agy = set(), set()
    ids = set()
    for kind, filename in (("codex", "codex_accounts.json"), ("agy", "accounts.json")):
        profiles = data / (kind + "-profiles")
        if data / filename not in entries and profiles not in entries:
            continue
        rows = json.loads(read(data / filename))
        if not isinstance(rows, list):
            raise Refused("Invalid account list.")
        emails = set()
        for row in rows:
            if not isinstance(row, dict) or not isinstance(row.get("email"), str):
                raise Refused("Missing account identity.")
            account = guid(row.get("id"))
            email = row["email"].strip().casefold()
            if not email or email in emails or account in ids:
                raise Refused("Missing or duplicate account identity.")
            emails.add(email)
            ids.add(account)
            if kind == "codex":
                profile = profiles / guid(row.get("CliProfileId"))
                auth = entries.get(profile / "auth.json")
                if profile in codex or not auth or auth[0] != "file" or not auth[1]:
                    raise Refused("Missing, shared or redirected Codex profile.")
                codex.add(profile)
            else:
                marker = read(profiles / account / "current").strip()
                if len(marker) != 32:
                    raise Refused("Invalid agy generation marker.")
                active = profiles / account / guid(marker)
                if entries.get(active) != ("dir",) or not any(
                    item.is_relative_to(active) and attrs[0] == "file" and attrs[1]
                    for item, attrs in entries.items()
                ):
                    raise Refused("Missing or empty agy home.")
                agy.add(active)

    counts = len(codex), len(agy)
    if not ids or any(want is not None and want != got for want, got in zip(expected, counts)):
        raise Refused("Account counts do not match.")
    for path, entry in entries.items():
        if entry[0] != "link":
            continue
        target = Path(entry[1])
        # Codex creates disposable command aliases. agy links must stay inside one generation.
        if (path.name in ("apply_patch", "applypatch") and target.is_absolute() and target.name == "codex"
                and any(path.is_relative_to(base / "tmp") for base in codex)):
            continue
        if not target.is_absolute() and any(
            path.is_relative_to(base) and (root / path).resolve().is_relative_to(root / base)
            for base in agy
        ):
            continue
        raise Refused("Unexpected symbolic link in userdata.")
    return counts


def check_personal_location(personal, source):
    # The legacy sandbox tool only knows the default Personal root. Never
    # import behind the back of a Portable/Custom selection or interrupted move.
    selector = personal / "storage-v1.json"
    if not os.path.lexists(selector):
        return
    marker = source / "userdata" / ".aiusage-id"
    if (selector.is_symlink() or not selector.is_file() or selector.stat().st_size > 16384
            or marker.is_symlink() or not marker.is_file() or marker.stat().st_size != 32):
        raise Refused("Cannot verify the Personal storage selection.")
    state = json.loads(selector.read_text(encoding="utf-8"))
    if (not isinstance(state, dict) or state.get("Version") != 1
            or state.get("Current") != {"Mode": 0, "Parent": None} or state.get("Pending") is not None
            or not isinstance(state.get("Id"), str) or UUID(state["Id"]) != UUID(marker.read_text())):
        raise Refused("Restore the matching Personal storage to Default before using this tool.")


def migrate(home, *, apply=False, rollback=False, expected=(None, None)):
    if apply:
        require_stopped()
    source, target = locations(home)
    personal = target
    if rollback:
        source, target = target, source
    for location in (source, target):
        if location.resolve() != location:
            raise Refused("Refusing a redirected storage path.")
    if os.path.lexists(target / "userdata"):
        raise Refused("Destination userdata already exists. No merge attempted.")

    with ExitStack() as stack:
        src = stack.enter_context(directory(source))
        tree = stack.enter_context(directory("userdata", src))
        fcntl.flock(tree, fcntl.LOCK_EX | fcntl.LOCK_NB)
        before = manifest(tree)
        check_personal_location(personal, source)
        counts = validate(source / "userdata", tree, before, expected)
        support = stack.enter_context(directory(target.parent))
        if os.fstat(support).st_dev != os.fstat(tree).st_dev:
            raise Refused("The locations are on different volumes.")
        if not apply:
            return counts

        require_stopped()
        if not target.exists():
            os.mkdir(target.name, 0o700, dir_fd=support)
        dst = stack.enter_context(directory(target.name, support))
        if not os.path.samestat(os.fstat(tree), os.stat("userdata", dir_fd=src, follow_symlinks=False)):
            raise Refused("Source directory changed during inspection.")
        os.fchmod(dst, 0o700)
        os.fchmod(tree, 0o700)
        move_exclusive(src, dst)
        try:
            with directory("userdata", dst) as moved:
                if not os.path.samestat(os.fstat(tree), os.fstat(moved)) or manifest(moved) != before:
                    raise Refused("Post-move verification failed.")
        except BaseException:
            try:
                move_exclusive(dst, src)
            except Refused:
                raise Refused("Rollback blocked. Leave both apps closed and inspect both locations.") from None
            raise Refused("Verification interrupted. Restored the source directory.") from None
        return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true", help="execute the move (default is dry run)")
    parser.add_argument("--rollback", action="store_true", help="move Personal data back to the sandbox")
    parser.add_argument("--expect-codex", type=int)
    parser.add_argument("--expect-agy", type=int)
    args = parser.parse_args()
    if sys.platform != "darwin":
        sys.exit("Requires macOS.")
    try:
        counts = migrate(Path.home(), apply=args.apply, rollback=args.rollback,
                         expected=(args.expect_codex, args.expect_agy))
    except Refused as exc:
        sys.exit(str(exc))
    except (OSError, ValueError, RuntimeError) as exc:
        # File errors may contain account identifiers or full paths.
        sys.exit(f"Migration failed ({type(exc).__name__}). Check data and permissions.")
    print(f"Verified {counts[0]} Codex and {counts[1]} agy profiles.")
    print("Moved and verified userdata." if args.apply else "Dry run. No data moved.")


if __name__ == "__main__":
    main()
