#!/usr/bin/env python3
"""Disable the verified cosmetic casing prefab root; leave ammunition and components intact."""
import argparse
import hashlib
import os
import re
from pathlib import Path
import tempfile

EXPECTED = '21ee4b726cf3e034e95353273081cac6fe47283a0f83d07b358b4cf46100ac1c'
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
    guid_lines = [line for line in meta_bytes.splitlines() if line.startswith(b'guid: ')]
    if len(guid_lines) != 1 or not re.fullmatch(rb'guid: [0-9a-f]{32}', guid_lines[0]):
        raise ValueError('invalid prefab meta GUID')
    normalized = re.sub(rb'guid: [0-9a-f]{32}', b'guid: <GUID>', raw)
    normalized = re.sub(rb'(m_Script: \{fileID: )-?\d+', rb'\1<SCRIPT_ID>', normalized)
    normalized_digest = hashlib.sha256(normalized).hexdigest()
    if normalized_digest != EXPECTED or raw.count(OLD) != 1:
        raise ValueError('unexpected prefab canonical hash: ' + normalized_digest + '; raw_sha256=' + digest)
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
    print('casing_prefab: mode=%s target=%s root_active=0 before_sha256=%s after_sha256=%s canonical_sha256=%s meta_unchanged=true' % (
        'apply' if apply else 'dry-run', path.relative_to(assets), digest, hashlib.sha256(output).hexdigest(), normalized_digest))

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('assets')
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    prepare(args.assets, args.apply)
