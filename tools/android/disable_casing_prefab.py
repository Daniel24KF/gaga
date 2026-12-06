#!/usr/bin/env python3
"""Disable the verified cosmetic casing prefab root; leave ammunition and components intact."""
import argparse
import hashlib
import os
from pathlib import Path
import tempfile

EXPECTED = 'ec0938d4e76258baf67f5396d45cf78d3b12629fe854139961d4ac2ecd06257c'
GUID = '614d98bbec4b6a740a5755225844d0fd'
OLD = b'  m_Name: BC_Casing\n  m_TagString: Untagged\n  m_Icon: {fileID: 0}\n  m_NavMeshLayer: 0\n  m_StaticEditorFlags: 0\n  m_IsActive: 1\n'
NEW = OLD.replace(b'm_IsActive: 1', b'm_IsActive: 0')


def prepare(assets, apply=False):
    assets = Path(assets)
    if not assets.is_dir():
        raise ValueError('assets not found')
    paths = [p for p in assets.rglob('BC_Casing.prefab') if p.is_file() and not p.is_symlink()]
    if len(paths) != 1:
        raise ValueError('expected exactly one BC_Casing.prefab, found %s' % len(paths))
    path = paths[0]
    meta = Path(str(path) + '.meta')
    if not meta.is_file() or meta.is_symlink():
        raise ValueError('missing or symlinked prefab meta')
    meta_bytes = meta.read_bytes()
    raw = path.read_bytes()
    digest = hashlib.sha256(raw).hexdigest()
    if ('guid: ' + GUID).encode() not in meta_bytes.splitlines():
        guid_lines = [line.decode('ascii', errors='replace') for line in meta_bytes.splitlines() if line.startswith(b'guid: ')]
        raise ValueError('unexpected prefab GUID: %s; source_sha256=%s; root_pattern_count=%d' % (guid_lines, digest, raw.count(OLD)))
    if digest != EXPECTED or raw.count(OLD) != 1:
        raise ValueError('unexpected prefab content/hash: ' + digest)
    output = raw.replace(OLD, NEW, 1)
    if apply:
        staged = None
        try:
            with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
                staged = Path(f.name)
                f.write(output)
            os.replace(staged, path)
        finally:
            if staged is not None:
                staged.unlink(missing_ok=True)
    print('casing_prefab: mode=%s target=%s root_active=0 before_sha256=%s after_sha256=%s meta_unchanged=true' % (
        'apply' if apply else 'dry-run', path.relative_to(assets), digest, hashlib.sha256(output).hexdigest()))

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('assets')
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    prepare(args.assets, args.apply)
