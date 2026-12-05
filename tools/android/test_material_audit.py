import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name('material_audit.py')
BUILTIN = '0000000000000000f000000000000000'
MISSING = '1234567890abcdef1234567890abcdef'

class MaterialAuditTests(unittest.TestCase):
    def test_builtins_not_missing_and_full_unresolved_guid_reported(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'test.mat'
            path.write_text(f'm_Shader: {{guid: {BUILTIN}}}\nother: {{guid: {MISSING}}}\n')
            result = subprocess.run([sys.executable, str(SCRIPT), directory], capture_output=True, text=True, check=True)
            self.assertIn('distinct_missing=1 users=1 filled=0', result.stdout)
            self.assertIn('builtin_references=1', result.stdout)
            self.assertIn('unresolved ' + MISSING, result.stdout)
            self.assertNotIn('unresolved ' + BUILTIN, result.stdout)

    def test_fill_fails_without_modifying_assets(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'test.mat'
            path.write_text(f'm_Shader: {{guid: {BUILTIN}}}\n')
            result = subprocess.run([sys.executable, str(SCRIPT), directory, '--fill'], capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn('--fill is disabled', result.stderr)
            self.assertEqual([p.name for p in Path(directory).iterdir()], ['test.mat'])

if __name__ == '__main__':
    unittest.main()
