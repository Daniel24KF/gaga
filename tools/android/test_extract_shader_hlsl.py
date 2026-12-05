import importlib.util
from pathlib import Path
import unittest

HERE = Path(__file__).parent
spec = importlib.util.spec_from_file_location('extract_hlsl', HERE / 'extract_shader_hlsl.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class ExtractShaderTests(unittest.TestCase):
    def test_extracts_candidate_without_unity_pragmas(self):
        shader = (HERE / 'shaders' / 'PhysicalScopeGlassCandidate.shader').read_text()
        hlsl = module.extract(shader)
        self.assertIn('float4 frag(', hlsl)
        self.assertIn('Vertex_Stage_Output vert(', hlsl)
        self.assertNotIn('#pragma', hlsl)
        self.assertNotIn('ENDHLSL', hlsl)

    def test_refuses_missing_multiple_or_reversed_blocks(self):
        for text in ('', 'HLSLPROGRAM\nHLSLPROGRAM\nENDHLSL', 'ENDHLSL\nHLSLPROGRAM'):
            with self.assertRaises(ValueError):
                module.extract(text)


if __name__ == '__main__':
    unittest.main()
