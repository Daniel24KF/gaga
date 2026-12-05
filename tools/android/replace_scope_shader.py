#!/usr/bin/env python3
"""Prepare a narrowly scoped, opt-in experiment; dry-run by default.

Replaces ONLY the exact dummy scope shader body, keeping the existing .meta/GUID. It does
not establish the original UV/reticle contract or prove the candidate compiles or works.
"""
import argparse
import hashlib
from pathlib import Path
import tempfile
import os

TARGET_NAME = 'Shader "BodycamPrototype/Physical Scope Glass"'
MARKER = '//DummyShaderTextExporter'
WHITE_RETURN = 'return float4(1.0, 1.0, 1.0, 1.0);'
PROPERTIES = ('_OpticTex', '_OpticActive', '_ReticleMode', '_Brightness', '_ReticleTex',
              '_UseReticleTexture', '_ReticleScale', '_ReticleDark')


def prepare(assets, candidate, apply=False):
    assets = Path(assets)
    if not assets.is_dir():
        raise ValueError('Assets directory not found')
    matches = []
    for path in assets.rglob('*.shader'):
        if path.is_symlink():
            continue
        text = path.read_text(encoding='utf-8', errors='strict')
        if TARGET_NAME in text:
            matches.append((path, text))
    if len(matches) != 1:
        raise ValueError('expected exactly one matching scope shader, found %d' % len(matches))
    path, original = matches[0]
    meta = Path(str(path) + '.meta')
    if not meta.is_file() or meta.is_symlink():
        raise ValueError('scope shader meta is absent or symlinked')
    if MARKER not in original or WHITE_RETURN not in original or not all(p in original for p in PROPERTIES):
        raise ValueError('scope shader is not the verified dummy; refusing to overwrite')
    replacement = Path(candidate).read_text(encoding='utf-8')
    if TARGET_NAME not in replacement or not all(p in replacement for p in PROPERTIES) or MARKER in replacement:
        raise ValueError('candidate shader is missing required identity or properties')
    before = hashlib.sha256(original.encode()).hexdigest()
    after = hashlib.sha256(replacement.encode()).hexdigest()
    if apply:
        temp = None
        try:
            with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=path.parent, delete=False) as f:
                temp = Path(f.name)
                f.write(replacement)
            os.replace(temp, path)
        finally:
            if temp is not None and temp.exists():
                temp.unlink()
    print('scope_shader: mode=%s target=%s before_sha256=%s after_sha256=%s meta_unchanged=true' %
          ('apply' if apply else 'dry-run', path.relative_to(assets), before, after))
    return path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('assets')
    parser.add_argument('--candidate', default=str(Path(__file__).parent / 'shaders' / 'PhysicalScopeGlassCandidate.shader'))
    parser.add_argument('--apply', action='store_true', help='replace the verified dummy; changes game assets')
    args = parser.parse_args()
    prepare(args.assets, args.candidate, args.apply)


if __name__ == '__main__':
    main()
