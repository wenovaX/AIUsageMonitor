"""Move one Mac installation between sandbox IDs, outside the sandbox, with both apps closed."""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
from uuid import UUID


def manifest(root):
    entries = {}
    for item in root.rglob("*"):
        key = item.relative_to(root)
        if item.is_symlink():
            entries[key] = ("link", os.readlink(item))
        elif item.is_dir():
            entries[key] = ("directory",)
        elif item.is_file():
            digest = hashlib.sha256()
            with item.open("rb") as stream:
                for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                    digest.update(chunk)
            entries[key] = ("file", digest.digest())
        else:
            raise SystemExit("Unexpected special file. No migration performed.")
    return entries


def move_exclusive(source, destination):
    # Darwin renamex_np with RENAME_EXCL never replaces existing data or copies across volumes.
    rename = ctypes.CDLL(None, use_errno=True).renamex_np
    rename.argtypes = (ctypes.c_char_p, ctypes.c_char_p, ctypes.c_uint)
    if rename(os.fsencode(source), os.fsencode(destination), 0x00000004):
        code = ctypes.get_errno()
        raise OSError(code, os.strerror(code))


def migrate(home, apply):
    def location(bundle):
        path = home / "Library/Containers" / bundle / "Data/Library/Application Support/AIUsageMonitor/userdata"
        if path.resolve() != path:
            raise SystemExit("Refusing redirected container path.")
        return path

    old = location("com.companyname.aiusagemonitor")
    new = location("com.wenovax.aiusagemonitor")
    if not old.is_dir():
        print("No legacy userdata to move.")
        return
    if not new.parent.is_dir():
        raise SystemExit("Launch the new app once, then quit it.")
    if new.exists() and (not new.is_dir() or any(p != new / "data" or not p.is_dir()
                                                 or p.is_symlink() or any(p.iterdir()) for p in new.iterdir())):
        raise SystemExit("Destination already contains data. Nothing moved.")
    data = old / "data"
    if not data.is_dir() or data.is_symlink():
        raise SystemExit("Invalid legacy data directory.")
    for name in ("codex_accounts.json", "notification_settings.json", "account_aliases.json", "codex-profiles"):
        if (data / name).is_symlink():
            raise SystemExit("Refusing redirected data.")
    for name in ("notification_settings.json", "account_aliases.json"):
        if (data / name).exists() and not isinstance(json.loads((data / name).read_text()), dict):
            raise SystemExit("Invalid settings or aliases.")
    accounts = data / "codex_accounts.json"
    rows = json.loads(accounts.read_text()) if accounts.exists() else []
    for row in rows:
        if row.get("CliProfileId"):
            profile = data / "codex-profiles" / UUID(row["CliProfileId"]).hex
            if profile.is_symlink() or not profile.is_dir():
                raise SystemExit("Missing or redirected profile.")
    before = manifest(old)
    print(f"Validated {len(rows)} accounts and {len(before)} entries.")
    if not apply:
        return
    if new.exists():
        if (new / "data").exists():
            (new / "data").rmdir()
        new.rmdir()
    move_exclusive(old, new)
    try:
        if manifest(new) != before:
            raise RuntimeError("Verification failed.")
        new.chmod(0o700)
    except BaseException:
        move_exclusive(new, old)
        raise
    print("Moved userdata and verified all file contents and symbolic links.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true", help="move after validation (default is dry run)")
    options = parser.parse_args()
    if sys.platform != "darwin":
        sys.exit("Requires macOS.")
    if subprocess.run(["/usr/bin/pgrep", "-x", "AIUsageMonitor"], stdout=subprocess.DEVNULL).returncode != 1:
        sys.exit("Quit AI Deck and any older versions of AIUsageMonitor first.")
    migrate(Path.home().resolve(), options.apply)
