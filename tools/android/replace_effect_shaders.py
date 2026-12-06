#!/usr/bin/env python3
"""Opt-in minimal alpha-blending candidates for two verified dummy shader exports.

Preserves Properties and .meta GUIDs. This is not the original shader implementation.
Preflight validates BOTH before writing either. Device validation is mandatory.
"""
import argparse
import hashlib
import os
from pathlib import Path
import tempfile

TARGETS = {
    'KriptoFX_FPS_Pack_Decal.shader': ('KriptoFX/FPS_Pack/Decal', '9c2e592b0681daaad3c8c90204027d111a5deda59c5afb19d59134b17c3b1092'),
    'KriptoFX_FPS_Pack_AlphaBlendedAnim.shader': ('KriptoFX/FPS_Pack/AlphaBlendedAnim', '37080129dd43a854691ef8838797169fce7508750fdc4b4f5b68a2bca53ae632'),
}
MARKER = '//DummyShaderTextExporter'
SUBSHADER = '''SubShader {
    Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
    Cull Off ZWrite Off
    Blend SrcAlpha OneMinusSrcAlpha
    Pass {
        CGPROGRAM
        #pragma vertex vert
        #pragma fragment frag
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_ST;
        fixed4 _TintColor;
        struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
        v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = TRANSFORM_TEX(v.uv, _MainTex); o.color = v.color; return o; }
        fixed4 frag(v2f i) : SV_Target { return tex2D(_MainTex, i.uv) * _TintColor * i.color; }
        ENDCG
    }
}
}
'''

def prepare(assets, apply=False):
    assets = Path(assets)
    if not assets.is_dir():
        raise ValueError('Assets directory not found')
    candidates = []
    for filename, (identity, expected) in TARGETS.items():
        matches = list(assets.rglob(filename))
        if len(matches) != 1 or matches[0].is_symlink():
            raise ValueError('expected exactly one ordinary shader: ' + filename)
        path = matches[0]
        meta = Path(str(path) + '.meta')
        if not meta.is_file() or meta.is_symlink():
            raise ValueError('missing or symlinked meta: ' + filename)
        data = path.read_bytes()
        if hashlib.sha256(data).hexdigest() != expected:
            raise ValueError('unrecognised source hash: ' + filename)
        original = data.decode('utf-8')
        if not original.startswith('Shader "' + identity + '"') or original.count(MARKER) != 1:
            raise ValueError('shader identity/marker mismatch: ' + filename)
        replacement = original.split(MARKER, 1)[0] + SUBSHADER
        candidates.append((path, data, replacement.encode('utf-8')))
    if apply:
        # Prepare all files before replacing either, to fail preflight without mutation.
        staged = []
        try:
            for path, _, replacement in candidates:
                with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
                    f.write(replacement)
                    staged.append((path, Path(f.name)))
            for path, stage in staged:
                os.replace(stage, path)
        finally:
            for _, stage in staged:
                stage.unlink(missing_ok=True)
    for path, original, replacement in candidates:
        print('effect_shader: mode=%s target=%s before_sha256=%s after_sha256=%s meta_unchanged=true' % (
            'apply' if apply else 'dry-run', path.relative_to(assets), hashlib.sha256(original).hexdigest(), hashlib.sha256(replacement).hexdigest()))

if __name__ == '__main__':
    p = argparse.ArgumentParser()
    p.add_argument('assets')
    p.add_argument('--apply', action='store_true')
    args = p.parse_args()
    prepare(args.assets, args.apply)
