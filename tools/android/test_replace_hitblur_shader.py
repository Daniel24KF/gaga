import contextlib
import hashlib
import io
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import replace_hitblur_shader as m

class HitBlurTest(unittest.TestCase):
    def test_dry_run_apply_and_mismatch(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / 'hitblur.shader'
            source = (m.NAME + ' { //DummyShaderTextExporter\n}').encode()
            path.write_bytes(source)
            meta = Path(str(path) + '.meta')
            meta.write_text('guid: fixture\n')
            with patch.object(m, 'EXPECTED', hashlib.sha256(source).hexdigest()), contextlib.redirect_stdout(io.StringIO()):
                m.prepare(d)
                self.assertEqual(path.read_bytes(), source)
                m.prepare(d, True)
                self.assertEqual(path.read_text().count('  Pass {'), 2)
                self.assertEqual(meta.read_text(), 'guid: fixture\n')
                with self.assertRaises(ValueError): m.prepare(d, True)
    def test_missing_meta(self):
        with tempfile.TemporaryDirectory() as d:
            (Path(d) / 'hitblur.shader').write_text(m.NAME)
            with self.assertRaises(ValueError): m.prepare(d, True)

if __name__ == '__main__': unittest.main()
