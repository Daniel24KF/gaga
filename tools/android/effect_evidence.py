#!/usr/bin/env python3
"""Read-only candidate inventory; names are hints, not a visual identification."""
import argparse
from pathlib import Path
import re

HINT = re.compile(r'smoke|muzzle|impact|blood|bullet|decal|particle|explos|combat|blur', re.I)
GUID = re.compile(r'guid:\s*([0-9a-fA-F]{32})')
SHADER = re.compile(r'^\s*m_Shader:\s*(.*)$', re.M)

def inventory(assets):
    files = sorted(p for p in Path(assets).rglob('*') if p.is_file())
    lookup = {}
    for path in files:
        if path.suffix != '.meta':
            continue
        m = GUID.search(path.read_text(encoding='utf-8', errors='replace')[:1024])
        if m:
            lookup[m.group(1).lower()] = str(path.relative_to(assets))[:-5]
    for p in files:
        if p.suffix.lower() not in ('.mat', '.shader', '.prefab') or not HINT.search(p.name):
            continue
        text = p.read_text(encoding='utf-8', errors='replace')
        shader = SHADER.search(text)
        refs = sorted({x.lower() for x in GUID.findall(text)})
        print('candidate:', p.relative_to(assets), 'shader=', shader.group(1).strip() if shader else 'not-parsed', 'references=', ';'.join(g + ':' + lookup.get(g, 'unresolved-or-builtin') for g in refs))
        if p.suffix.lower() == '.shader':
            print('shader_details:', p.relative_to(assets), 'passes=', len(re.findall(r'^\s*Pass\s*\{', text, re.M)), 'first=', ' '.join(text.splitlines()[:5])[:500])

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('assets', type=Path)
    args = parser.parse_args()
    if not args.assets.is_dir():
        parser.error('assets directory not found')
    inventory(args.assets)
