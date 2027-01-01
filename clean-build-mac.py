#!/usr/bin/env python3
"""Remove Mac build caches and Release sidecars while keeping the runnable app."""
import argparse
from collections import Counter
import os
from pathlib import Path
import re
import shutil
import subprocess


RELEASE = Path("build/development/AIUsageMonitor/bin/Release")
FRAMEWORK = re.compile(r"net\d+\.\d+-maccatalyst(?:\d+(?:\.\d+)*)?")
CULTURE = re.compile(r"[a-z]{2,3}(?:-[A-Za-z0-9]{2,4})*")
# The SDK emits these next to the signed bundle, outside build/temp. Never
# treat this directory as disposable: Portable storage can live here too.
SIDECARS = {
    "AIUsageMonitor.dll", "AIUsageMonitor.pdb", "AIUsageMonitor.deps.json",
    "AIUsageMonitor.runtimeconfig.json", "Microsoft.Maui.resources.zip",
    "mscorlib.dll", "netstandard.dll", "WindowsBase.dll",
    "NativeLink.cache", "NativeLink.cache.uptodate", "LinkerInputs.cache",
    "LinkerInputs.cache.xml", "codesign.items", "codesign-bundle.items",
    "postprocessing.items", "libbootstrapper.o", "libbootstrapperdll.o",
    "Microsoft.MacCatalyst.registrar.a",
}
SDK_LIBRARY = re.compile(
    r"(?:Microsoft|System|CommunityToolkit\.Maui)(?:\.[\w-]+)*\.dll"
    r"|lib(?:System\.[\w.]+|Runtime\.\w+|brotli\w+|eventpipe-[\w-]+|standalonegc-[\w-]+"
    r"|extension-dotnet|aotminipal|stdc\+\+compat|xamarin-dotnet[\w-]*)\.(?:a|dylib)"
)
PROTECTED = {
    "userdata", ".aiusage-id", "accounts.json", "codex_accounts.json",
    "auth.json", "antigravity-oauth-token-unified", "tokens.json",
    "account_aliases.json", "projects-v1.json", "notification_settings.json",
}


def inspect_tree(path):
    # Do not follow links inside framework bundles, even during preflight.
    def fail(error):
        raise SystemExit(f"Cannot inspect build output: {error}")

    for _, folders, files in os.walk(path, onerror=fail):
        if any(name.casefold() in PROTECTED for name in folders + files):
            raise SystemExit("Found runtime data in a cleanup target. Nothing removed.")


def release_outputs(release):
    # Match universal builds and per-architecture builds. Never walk into
    # .app, userdata, other platforms, or arbitrary user-created directories.
    def children(folder):
        for item in folder.iterdir():
            if not item.is_symlink():
                yield item

    def collect(folder):
        for item in children(folder):
            if item.is_file():
                if item.name in SIDECARS or SDK_LIBRARY.fullmatch(item.name):
                    yield item
            elif item.is_dir():
                if item.name in {"AI Deck.app.dSYM", "AIUsageMonitor.app.dSYM"}:
                    yield item
                elif CULTURE.fullmatch(item.name):
                    for satellite in children(item):
                        if satellite.is_file() and satellite.name.endswith(".resources.dll") and (
                            SDK_LIBRARY.fullmatch(satellite.name) or satellite.name == "AIUsageMonitor.resources.dll"
                        ):
                            yield satellite

    if not release.is_dir():
        return
    for framework in children(release):
        if not FRAMEWORK.fullmatch(framework.name) or not framework.is_dir():
            continue
        for output in (framework, framework / "maccatalyst-arm64", framework / "maccatalyst-x64"):
            if output.is_symlink() or not output.is_dir():
                continue
            yield from collect(output)
            publish = output / "publish"
            if not publish.is_symlink() and publish.is_dir():
                yield from collect(publish)


def clean(root, dry_run):
    root = root.resolve()
    cache = root / "build/temp"
    release = root / RELEASE
    for path in (cache, release):
        if path.resolve() != path:
            raise SystemExit("Refusing a linked build output directory.")

    if cache.exists() and not cache.is_dir():
        raise SystemExit("Expected a directory at build/temp.")
    sidecars = list(release_outputs(release))
    targets = ([cache] if cache.is_dir() else []) + sidecars
    if not targets:
        print("No Mac build artifacts to remove.")
        return

    # Validate the entire plan before deleting even the first cache file.
    processes = subprocess.check_output(["ps", "-axww", "-o", "comm="], text=True)
    in_use = set()
    for name in processes.splitlines():
        path = Path(name.strip())
        if path.is_absolute():
            in_use.add(path)
            in_use.update(path.parents)
    for target in targets:
        if target.is_dir():
            inspect_tree(target)
        if target in in_use:
            raise SystemExit("An executable in a cleanup target is running. Nothing removed.")

    action = "Would remove" if dry_run else "Removing"
    if cache in targets:
        print(f"{action} build/temp (including temporary jobs and work files).")
    parents = {item.parent for item in sidecars}
    empty_candidates = {p for p in parents if p.name == "publish" or CULTURE.fullmatch(p.name)}
    counts = Counter(item.parent.parent if item.parent in empty_candidates else item.parent for item in sidecars)
    for folder, count in sorted(counts.items()):
        print(f"{action} {count} generated files or symbol bundles under {folder.relative_to(root)}.")
    if dry_run:
        return

    for target in targets:
        if target.is_dir():
            shutil.rmtree(target)
        else:
            target.unlink()
    # Only prune empty satellite and publish directories. A package, note
    # or any other unrecognized file keeps its parent intact.
    for folder in sorted(empty_candidates, key=lambda p: len(p.parts), reverse=True):
        if not any(folder.iterdir()):
            folder.rmdir()
    print("Cleanup complete. Release apps preserved.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dry-run", action="store_true", help="Preview without deleting files.")
    clean(Path(__file__).resolve().parent, parser.parse_args().dry_run)
