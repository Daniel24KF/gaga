import hashlib
import importlib.util
from pathlib import Path
import tempfile
import unittest

HERE = Path(__file__).parent
spec = importlib.util.spec_from_file_location('scope_replace', HERE / 'replace_scope_shader.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
CANDIDATE = HERE / 'shaders' / 'PhysicalScopeGlassCandidate.shader'
DUMMY = ('Shader "BodycamPrototype/Physical Scope Glass"\n//DummyShaderTextExporter\n'
         + ' '.join(module.PROPERTIES) + '\nreturn float4(1.0, 1.0, 1.0, 1.0);\n')


class ScopePatchTests(unittest.TestCase):
    def fixture(self, root):
        assets = root / 'Assets'
        assets.mkdir()
        shader = assets / 'scope.shader'
        shader.write_text(DUMMY)
        meta = assets / 'scope.shader.meta'
        meta.write_text('guid: 0123456789abcdef0123456789abcdef\n')
        return assets, shader, meta

    def test_dry_run_does_not_modify_assets_and_apply_only_changes_shader(self):
        with tempfile.TemporaryDirectory() as tmp:
            assets, shader, meta = self.fixture(Path(tmp))
            before = hashlib.sha256(meta.read_bytes()).hexdigest()
            module.prepare(assets, CANDIDATE)
            self.assertEqual(shader.read_text(), DUMMY)
            module.prepare(assets, CANDIDATE, apply=True)
            self.assertEqual(shader.read_text(), CANDIDATE.read_text())
            self.assertEqual(hashlib.sha256(meta.read_bytes()).hexdigest(), before)

    def test_candidate_exposes_original_properties_and_samples_scope_image(self):
        source = CANDIDATE.read_text()
        for name in module.PROPERTIES:
            self.assertIn(name, source)
        self.assertIn('_OpticTex.Sample(sampler_OpticTex, uv)', source)
        self.assertNotIn(module.MARKER, source)
        self.assertNotIn(module.WHITE_RETURN, source)

    def test_refuses_ambiguous_or_non_dummy(self):
        with tempfile.TemporaryDirectory() as tmp:
            assets, shader, _ = self.fixture(Path(tmp))
            shader.write_text(DUMMY.replace(module.MARKER, '// not a dummy'))
            with self.assertRaises(ValueError):
                module.prepare(assets, CANDIDATE, apply=True)
            self.assertNotEqual(shader.read_text(), CANDIDATE.read_text())
            shader.write_text(DUMMY)
            (assets / 'second.shader').write_text(DUMMY)
            with self.assertRaises(ValueError):
                module.prepare(assets, CANDIDATE, apply=True)
            self.assertEqual(shader.read_text(), DUMMY)


if __name__ == '__main__':
    unittest.main()
