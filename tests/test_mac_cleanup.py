"""Run with python3 -B tests/test_mac_cleanup.py."""

import importlib.util
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("cleanup", ROOT / "clean-build-mac.py")
cleanup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cleanup)


def write(path):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b"fixture")
    return path


class MacCleanup(unittest.TestCase):
    def setUp(self):
        work = ROOT / "build/temp/work/cleanup-tests"
        work.mkdir(parents=True, exist_ok=True)
        temp = tempfile.TemporaryDirectory(dir=work)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / "테스트 project"
        self.temp = self.root / "build/temp"
        self.tfm = self.root / cleanup.RELEASE / "net10.0-maccatalyst"
        self.output = self.tfm / "maccatalyst-arm64"
        self.app = self.output / "AI Deck.app"
        self.binary = write(self.app / "Contents/MacOS/AIUsageMonitor")

    def clean(self, preview=False, running=None):
        output = StringIO()
        with patch.object(cleanup.subprocess, "check_output", return_value=str(running or self.binary) + "\n"), \
                redirect_stdout(output):
            cleanup.clean(self.root, preview)
        return output.getvalue()

    def test_one_pass_keeps_running_bundle_and_portable_store(self):
        cache = write(self.temp / "msbuild/benchmark/sample.dll")
        files = [write(self.output / name) for name in (
            "AIUsageMonitor.dll", "AIUsageMonitor.runtimeconfig.json", "Microsoft.Maui.resources.zip",
            "System.Runtime.dll", "libbootstrapper.o", "libSystem.Native.a", "libxamarin-dotnet.dylib",
            "LinkerInputs.cache.xml", "NativeLink.cache.uptodate", "postprocessing.items",
            "zh-Hant/Microsoft.Maui.Controls.resources.dll",
            "AI Deck.app.dSYM/Contents/Resources/DWARF/AIUsageMonitor",
            "publish/AI Deck.app.dSYM/Contents/Info.plist",
            "AIUsageMonitor.app.dSYM/Contents/Info.plist",
        )]
        kept = [self.binary, write(self.app / "Contents/MonoBundle/System.Runtime.dll"),
                write(self.output / "userdata/data/accounts.json"),
                write(self.output / "userdata/data/codex-profiles/test/auth.json")]
        self.assertIn("Would remove", self.clean(preview=True))
        self.assertTrue(all(item.exists() for item in [cache, *files, *kept]))
        self.clean()
        self.assertFalse(self.temp.exists())
        self.assertEqual(set(self.output.iterdir()), {self.app, self.output / "userdata"})
        self.assertTrue(all(item.read_bytes() == b"fixture" for item in kept))
        self.assertIn("No Mac build artifacts", self.clean())

    def test_without_cache_limits_cleanup_to_mac_outputs(self):
        remove = [write(self.tfm / "AIUsageMonitor.pdb"),
                  write(self.tfm / "maccatalyst-x64/codesign.items"),
                  write(self.output / "ko/Microsoft.Maui.Controls.resources.dll")]
        keep = [write(self.output / "ko/notes.txt"), write(self.output / "publish/release.pkg"),
                write(self.output / "custom.dll"), write(self.output / "Other.app/AIUsageMonitor.dll"),
                write(self.output / "AIUsageMonitor.app/Contents/MacOS/AIUsageMonitor"),
                write(self.tfm.parent / "net10.0-windows/AIUsageMonitor.pdb")]
        self.clean()
        self.assertTrue(all(not item.exists() for item in remove))
        self.assertTrue(all(item.exists() for item in keep))

    def test_abort_before_any_deletion(self):
        cache = write(self.temp / "work/scratch")
        sidecar = write(self.output / "AIUsageMonitor.dll")
        for file in [self.temp / "nested/UserData/data/file", self.temp / "AUTH.JSON",
                     self.output / "publish/AI Deck.app.dSYM/account_aliases.json",
                     self.output / "publish/AIUsageMonitor.app.dSYM/account_aliases.json"]:
            with self.subTest(file=file.name):
                write(file)
                with self.assertRaisesRegex(SystemExit, "runtime data"):
                    self.clean()
                self.assertTrue(cache.exists() and sidecar.exists() and file.exists())
                file.unlink()
                if file.name == "file":
                    file.parent.rmdir()
                    file.parent.parent.rmdir()
        with self.assertRaisesRegex(SystemExit, "running"):
            self.clean(running=self.temp / "benchmark/Test.app/Contents/MacOS/Test")
        self.assertTrue(cache.exists() and sidecar.exists())

    def test_links_never_expand_the_cleanup_scope(self):
        external = write(self.root / "other/AIUsageMonitor.dll")
        self.temp.symlink_to(external.parent, target_is_directory=True)
        with self.assertRaisesRegex(SystemExit, "linked"):
            self.clean()
        self.temp.unlink()
        self.temp.mkdir()
        (self.temp / "link").symlink_to(external.parent, target_is_directory=True)
        (self.output / "publish").symlink_to(external.parent, target_is_directory=True)
        (self.output / "AIUsageMonitor.app.dSYM").symlink_to(external.parent, target_is_directory=True)
        (self.output / "AI Deck.app.dSYM").symlink_to(external.parent, target_is_directory=True)
        self.clean()
        self.assertFalse(self.temp.exists())
        self.assertTrue(external.exists() and self.binary.exists())


if __name__ == "__main__":
    unittest.main()
