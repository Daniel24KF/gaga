import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).with_name('render_evidence.py')


class RenderEvidenceTest(unittest.TestCase):
    def test_finds_candidates_without_writing_assets(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            assets, code = root / 'assets', root / 'code'
            assets.mkdir()
            code.mkdir()
            shader = '1' * 32
            missing = '2' * 32
            (assets / 'Shader.shader.meta').write_text('fileFormatVersion: 2\nguid: ' + shader + '\n')
            (assets / 'scope.mat').write_text('m_Name: scope\nm_Shader: {fileID: 4800000, guid: ' + shader + ', type: 3}\n  m_Texture: {fileID: 2800000, guid: ' + missing + ', type: 3}\n')
            (assets / 'other.mat').write_text('m_Name: wall\n')
            (assets / 'optic.mat').write_text('m_Name: optic\nm_Shader: {fileID: 46, guid: 0000000000000000f000000000000000, type: 0}\n')
            (code / 'Effect.cs').write_text('void Test() { UnityEngine.Graphics.Blit(src, dst, mat, 1); }\nLoadSceneAsync("map");\n')
            before = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in assets.rglob('*') if p.is_file()}
            result = subprocess.run([sys.executable, str(SCRIPT), str(assets), str(code)], capture_output=True, text=True, check=True)
            after = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in assets.rglob('*') if p.is_file()}
            self.assertEqual(before, after)
            self.assertIn('scope_named_materials=2 blit_call_lines=1', result.stdout)
            self.assertIn('path=optic.mat name=optic shader=0000000000000000f000000000000000 shader_meta= unresolved_guids=none', result.stdout)
            self.assertIn('shader_meta=Shader.shader.meta', result.stdout)
            self.assertIn('unresolved_guids=' + missing, result.stdout)
            self.assertIn('blit: Effect.cs:1', result.stdout)
            self.assertIn('load: scene_async Effect.cs:2', result.stdout)
            self.assertIn('scene_async=1', result.stdout)
            self.assertNotIn('path=other.mat', result.stdout)

    def test_missing_inputs_fail(self):
        result = subprocess.run([sys.executable, str(SCRIPT), '/missing/assets', '/missing/code'], capture_output=True)
        self.assertNotEqual(result.returncode, 0)


if __name__ == '__main__':
    unittest.main()
