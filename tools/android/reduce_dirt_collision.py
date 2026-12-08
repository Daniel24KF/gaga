#!/usr/bin/env python3
"""Experiment: turn off world collision on the two dirt rock particle systems only."""
import argparse
import hashlib
import os
from pathlib import Path
import re
import tempfile

EXPECTED = '6fee86ce295e29d20460782e3ebb32ffd8f79538e7dc787c911f36dc4f5047a5'
OLD = b'  CollisionModule:\n    serializedVersion: 4\n    enabled: 1\n    type: 1\n'
NEW = OLD.replace(b'    enabled: 1\n', b'    enabled: 0\n')


def prepare(assets, apply=False):
    assets = Path(assets)
    if not assets.is_dir():
        raise ValueError('assets not found')
    paths = [p for p in assets.rglob('DirtImpact.prefab') if p.is_file() and not p.is_symlink()]
    if len(paths) != 1:
        raise ValueError(f'expected one DirtImpact.prefab, found {len(paths)}')
    path = paths[0]
    meta = Path(str(path) + '.meta')
    if not meta.is_file() or meta.is_symlink():
        raise ValueError('missing prefab metadata')
    meta_bytes = meta.read_bytes()
    if len(re.findall(rb'^guid: [0-9a-f]{32}$', meta_bytes, re.M)) != 1:
        raise ValueError('invalid prefab metadata GUID')
    raw = path.read_bytes()
    canonical = re.sub(rb'guid: [0-9a-f]{32}', b'guid: <GUID>', raw)
    canonical = re.sub(rb'(m_Script: \{fileID: )-?\d+', rb'\1<SCRIPT_ID>', canonical)
    digest = hashlib.sha256(canonical).hexdigest()
    if digest != EXPECTED or raw.count(OLD) != 2:
        raise ValueError(f'unexpected dirt prefab canonical hash/count: {digest}, {raw.count(OLD)}')
    result = raw.replace(OLD, NEW)
    if apply:
        name = None
        try:
            with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
                name = f.name
                f.write(result)
            os.replace(name, path)
        finally:
            if name and os.path.exists(name):
                os.unlink(name)
    print(f'dirt_collision: {"apply" if apply else "dry-run"} path={path.relative_to(assets)} '
          f'collision_modules_changed=2 before={hashlib.sha256(raw).hexdigest()} '
          f'after={hashlib.sha256(result).hexdigest()} canonical={digest} meta_unchanged=true')


if __name__ == '__main__':
    p = argparse.ArgumentParser()
    p.add_argument('assets')
    p.add_argument('--apply', action='store_true')
    args = p.parse_args()
    prepare(args.assets, args.apply)
