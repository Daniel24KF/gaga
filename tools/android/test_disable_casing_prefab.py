import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import hashlib
import disable_casing_prefab as casing

class CasingTest(unittest.TestCase):
    def test_dry_run_apply_and_guards(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / 'BC_Casing.prefab'
            raw = b'prefab\n' + casing.OLD + b'child\n'
            path.write_bytes(raw)
            meta = Path(str(path) + '.meta')
            original_meta = ('guid: ' + casing.GUID + '\n').encode()
            meta.write_bytes(original_meta)
            with patch.object(casing, 'EXPECTED', hashlib.sha256(raw).hexdigest()):
                casing.prepare(tmp)
                self.assertEqual(path.read_bytes(), raw)
                casing.prepare(tmp, True)
                self.assertEqual(path.read_bytes(), raw.replace(casing.OLD, casing.NEW))
                self.assertEqual(meta.read_bytes(), original_meta)
                with self.assertRaises(ValueError): casing.prepare(tmp, True)
                path.write_bytes(raw)
                meta.write_text('guid: incorrect\n')
                with self.assertRaises(ValueError): casing.prepare(tmp, True)
                self.assertEqual(path.read_bytes(), raw)

    def test_missing_and_duplicates(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaises(ValueError): casing.prepare(tmp)
            for sub in ('one', 'two'):
                p = Path(tmp) / sub / 'BC_Casing.prefab'
                p.parent.mkdir()
                p.write_bytes(b'')
            with self.assertRaises(ValueError): casing.prepare(tmp)

if __name__ == '__main__': unittest.main()
