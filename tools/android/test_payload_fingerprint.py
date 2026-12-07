import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).with_name('payload_fingerprint.py')
spec = importlib.util.spec_from_file_location('payload_fingerprint', SCRIPT)
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class FingerprintTest(unittest.TestCase):
    def test_content_and_path_changes_are_detected(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / 'one').write_bytes(b'abc')
            first = module.fingerprint(root)
            self.assertEqual(first, module.fingerprint(root))
            (root / 'one').write_bytes(b'abd')
            self.assertNotEqual(first['sha256'], module.fingerprint(root)['sha256'])
            (root / 'one').write_bytes(b'abc')
            (root / 'one').rename(root / 'two')
            self.assertNotEqual(first['sha256'], module.fingerprint(root)['sha256'])

    def test_symlink_and_output_inside_assets_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / 'target').write_text('x')
            (root / 'link').symlink_to(root / 'target')
            with self.assertRaises(ValueError):
                module.fingerprint(root)
            result = subprocess.run([sys.executable, str(SCRIPT), str(root), '--stage', 'before', '--output', str(root / 'hash.json')], capture_output=True)
            self.assertNotEqual(0, result.returncode)
            self.assertFalse((root / 'hash.json').exists())

    def test_cli_gate_fails_when_asset_changes(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            assets = root / 'Assets'
            assets.mkdir()
            (assets / 'x').write_text('before')
            before = root / 'before.json'
            after = root / 'after.json'
            subprocess.run([sys.executable, str(SCRIPT), str(assets), '--stage', 'before', '--output', str(before)], check=True, capture_output=True)
            args = [sys.executable, str(SCRIPT), str(assets), '--stage', 'after', '--output', str(after), '--compare', str(before), '--require-unchanged']
            self.assertEqual(0, subprocess.run(args, capture_output=True).returncode)
            (assets / 'x').write_text('after')
            failed = subprocess.run(args, capture_output=True, text=True)
            self.assertNotEqual(0, failed.returncode)
            self.assertIn('unchanged=false', failed.stdout)

    def test_empty_missing_tree_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaises(ValueError):
                module.fingerprint(Path(tmp) / 'missing')


if __name__ == '__main__':
    unittest.main()
