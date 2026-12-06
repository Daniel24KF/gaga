#!/usr/bin/env python3
"""Guarded two-pass HitBlur passthrough experiment; does not restore original blur."""
import argparse
import hashlib
import os
from pathlib import Path
import tempfile

NAME = 'Shader "Hidden/Bodycam/HitBlur"'
EXPECTED = 'f78caa5daacb0f2acd98883e2e014c22f76602bb332df105ced12d92d8e57351'
CANDIDATE = '''Shader "Hidden/Bodycam/HitBlur" {
 Properties { _MainTex ("Source", 2D) = "white" {} }
 SubShader {
  Cull Off ZWrite Off ZTest Always
  Pass {
   CGPROGRAM
   #pragma vertex vert_img
   #pragma fragment frag
   #include "UnityCG.cginc"
   sampler2D _MainTex;
   fixed4 frag(v2f_img i) : SV_Target { return tex2D(_MainTex, i.uv); }
   ENDCG
  }
  Pass {
   CGPROGRAM
   #pragma vertex vert_img
   #pragma fragment frag
   #include "UnityCG.cginc"
   sampler2D _MainTex;
   fixed4 frag(v2f_img i) : SV_Target { return tex2D(_MainTex, i.uv); }
   ENDCG
  }
 }
}
'''

def prepare(assets, apply=False):
    assets = Path(assets)
    if not assets.is_dir(): raise ValueError('assets not found')
    matches = []
    for p in assets.rglob('*.shader'):
        if not p.is_symlink() and NAME in p.read_text(encoding='utf-8', errors='strict'):
            matches.append(p)
    if len(matches) != 1: raise ValueError('expected exactly one HitBlur shader; found %d' % len(matches))
    path = matches[0]
    meta = Path(str(path) + '.meta')
    if not meta.is_file() or meta.is_symlink(): raise ValueError('missing or symlinked HitBlur meta')
    raw = path.read_bytes()
    before = hashlib.sha256(raw).hexdigest()
    if before != EXPECTED: raise ValueError('unexpected HitBlur source hash: ' + before)
    replacement = CANDIDATE.encode('utf-8')
    if apply:
        staged = None
        try:
            with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
                staged = Path(f.name)
                f.write(replacement)
            os.replace(staged, path)
        finally:
            if staged is not None: staged.unlink(missing_ok=True)
    print('hitblur_shader: mode=%s target=%s before_sha256=%s after_sha256=%s meta_unchanged=true' % ('apply' if apply else 'dry-run', path.relative_to(assets), before, hashlib.sha256(replacement).hexdigest()))

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('assets')
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    prepare(args.assets, args.apply)
