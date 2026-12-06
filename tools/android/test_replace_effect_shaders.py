import contextlib
import io
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import replace_effect_shaders as m

class EffectsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.originals = {}
        self.targets = {}
        for n, (identity, _) in m.TARGETS.items():
            data = ('Shader "' + identity + '" {\n Properties { _MainTex ("Texture", 2D) = "white" {} _TintColor ("Tint", Color) = (1,1,1,1) }\n' + m.MARKER + '\nSubShader{}\n}').encode()
            p = self.root / n
            p.write_bytes(data)
            Path(str(p) + '.meta').write_text('guid: fixture\n')
            self.originals[n] = data
            self.targets[n] = (identity, m.hashlib.sha256(data).hexdigest())
        self.patcher = patch.dict(m.TARGETS, self.targets, clear=True)
        self.patcher.start()
    def tearDown(self):
        self.patcher.stop()
        self.tmp.cleanup()
    def test_dry_run_and_apply_preserve_meta_and_properties(self):
        with contextlib.redirect_stdout(io.StringIO()):
            m.prepare(self.root)
            for n, data in self.originals.items(): self.assertEqual((self.root / n).read_bytes(), data)
            m.prepare(self.root, True)
        for n in self.targets:
            text = (self.root / n).read_text()
            self.assertIn('Blend SrcAlpha OneMinusSrcAlpha', text)
            self.assertIn('_MainTex ("Texture", 2D)', text)
            self.assertEqual(Path(str(self.root / n) + '.meta').read_text(), 'guid: fixture\n')
    def test_second_invalid_source_leaves_both_untouched(self):
        n = list(self.targets)[1]
        (self.root / n).write_text('wrong')
        with self.assertRaises(ValueError): m.prepare(self.root, True)
        first = list(self.targets)[0]
        self.assertEqual((self.root / first).read_bytes(), self.originals[first])

if __name__ == '__main__': unittest.main()
