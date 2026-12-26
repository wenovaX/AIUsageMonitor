#!/usr/bin/env python3
"""Remove disposable Mac build outputs without touching the installed Release."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess


def clean(root, dry_run):
    cache = root / "build" / "temp"
    if cache.resolve() != cache:
        raise SystemExit("Refusing a linked build or temp directory.")
    if not cache.exists():
        print("No build cache.")
        return

    # Frameworks contain symlinks. Neither os.walk nor rmtree follows them.
    protected = {"userdata", "accounts.json", "codex_accounts.json", "auth.json"}
    def fail(error):
        raise SystemExit(f"Cannot inspect cache: {error}")

    for _, folders, files in os.walk(cache, onerror=fail):
        if protected.intersection(name.casefold() for name in folders + files):
            raise SystemExit("Found runtime data in build/temp. Nothing removed.")

    processes = subprocess.check_output(["ps", "-axo", "comm="], text=True)
    if any(line.strip().startswith(str(cache) + "/") for line in processes.splitlines()):
        raise SystemExit("An executable in build/temp is running. Close it first.")

    if dry_run:
        print("Would remove build/temp (including temporary jobs and work files).")
        return
    shutil.rmtree(cache)
    print("Removed build/temp.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dry-run", action="store_true", help="Preview without deleting files.")
    clean(Path(__file__).resolve().parent, parser.parse_args().dry_run)
