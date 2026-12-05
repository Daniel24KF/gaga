#!/usr/bin/env python3
"""Read-only evidence for scope materials and decompiled Graphics.Blit call sites.

This is a textual inventory, not proof of which material is visible or which call fails.
It does not assume that every unresolved GUID is a missing texture: built-in references,
other asset classes and unrecognised serialization formats require further inspection.
"""
import argparse
from collections import Counter
from pathlib import Path
import re

GUID = re.compile(r'guid:\s*([0-9a-fA-F]{32})')
# The existing scene_refs_audit recognises this as Unity's built-in reference sentinel;
# a missing .meta for it is not evidence that a shader asset is absent.
BUILTIN_GUIDS = {'0000000000000000f000000000000000'}
SHADER = re.compile(r'^\s*m_Shader:\s*\{[^\n]*guid:\s*([0-9a-fA-F]{32})', re.MULTILINE)
NAME = re.compile(r'^\s*m_Name:\s*(.*)$', re.MULTILINE)
BLIT = re.compile(r'\b(?:UnityEngine\.)?Graphics\s*\.\s*Blit\s*\(')
SCOPE = re.compile(r'scope|optic|lens|reticle|crosshair', re.IGNORECASE)
# Only literal source matches in Assembly-CSharp: indirect calls and other assemblies are
# not covered, and a match alone does not imply it is involved in a stuck map.
LOAD_PATTERNS = {
    'scene_async': re.compile(r'\b(?:LoadSceneAsync|UnloadSceneAsync)\s*\('),
    'navmesh': re.compile(r'\b(?:NavMesh|NavMeshBuilder|NavMeshData|NavMeshSurface|BuildNavMesh)\b'),
    'wait': re.compile(r'\b(?:WaitUntil|WaitWhile)\s*\('),
    'network': re.compile(r'\b(?:UnityWebRequest|NetworkManager)\b'),
}


def read(path):
    try:
        return path.read_text(encoding='utf-8', errors='replace')
    except OSError:
        return ''


def audit(assets, code, limit, source_output=None):
    assets, code = Path(assets), Path(code)
    if not assets.is_dir() or not code.is_dir():
        raise ValueError('assets and decompiled source directories must both exist')
    metas = {}
    for p in sorted(assets.rglob('*.meta')):
        try:
            with p.open(encoding='utf-8', errors='replace') as f:
                head = f.read(1024)
        except OSError:
            continue
        match = GUID.search(head)
        if match:
            metas.setdefault(match.group(1).lower(), []).append(str(p.relative_to(assets)))

    materials = []
    for p in sorted(assets.rglob('*.mat')):
        text = read(p)
        name = NAME.search(text)
        label = name.group(1).strip() if name else ''
        if not SCOPE.search(str(p.relative_to(assets)) + ' ' + label):
            continue
        shader = SHADER.search(text)
        shader_guid = shader.group(1).lower() if shader else None
        refs = sorted(set(m.group(1).lower() for m in GUID.finditer(text)))
        materials.append((str(p.relative_to(assets)), label, shader_guid, refs))

    calls = []
    load_calls = {key: [] for key in LOAD_PATTERNS}
    for p in sorted(code.rglob('*.cs')):
        for number, line in enumerate(read(p).splitlines(), 1):
            row = (str(p.relative_to(code)), number, line.strip())
            if BLIT.search(line):
                calls.append(row)
            for category, pattern in LOAD_PATTERNS.items():
                if pattern.search(line):
                    load_calls[category].append(row)

    print('render_evidence: scope_named_materials=%d blit_call_lines=%d meta_guids=%d (textual candidates, not confirmed causes)' % (len(materials), len(calls), len(metas)))
    print('load_evidence: ' + ' '.join('%s=%d' % (key, len(rows)) for key, rows in load_calls.items()) + ' (literal source matches, not confirmed causes)')
    shader_counts = Counter()
    for path, label, shader, refs in materials:
        if shader:
            shader_counts[shader] += 1
        unresolved = [g for g in refs if g not in metas and g not in BUILTIN_GUIDS]
        print('material: path=%s name=%s shader=%s shader_meta=%s unresolved_guids=%s' %
              (path, label, shader or 'not-parsed', '|'.join(metas.get(shader, [])) if shader else 'not-parsed', '|'.join(unresolved) or 'none'))
    for guid, count in shader_counts.most_common():
        print('scope_shader: guid=%s materials=%d meta=%s' % (guid, count, '|'.join(metas.get(guid, [])) or 'not-found'))
    for path, number, line in calls:
        print('blit: %s:%d %s' % (path, number, line[:500]))
    for category, rows in load_calls.items():
        for path, number, line in rows:
            print('load: %s %s:%d %s' % (category, path, number, line[:500]))
    print('render_evidence: printed_materials=%d printed_blit_lines=%d' % (len(materials), len(calls)))
    if source_output:
        # Context is private Drive/log-artifact data, not an annotation. Only include bounded
        # windows around literal matches; this may cut a method and is not whole-project source.
        selected = list(dict.fromkeys(path for path, _, _ in calls))[:30]
        with Path(source_output).open('w', encoding='utf-8') as out:
            for path in selected:
                lines = read(code / path).splitlines()
                hits = [i for i, line in enumerate(lines) if BLIT.search(line)]
                out.write('\n=== %s ===\n' % path)
                for hit in hits[:10]:
                    start, end = max(0, hit - 15), min(len(lines), hit + 16)
                    for index in range(start, end):
                        out.write('%d: %s\n' % (index + 1, lines[index][:1000]))
    print('annotation_candidates:')
    for path, label, shader, refs in materials[:limit]:
        print('scope_candidate: %s shader=%s unresolved=%s' % (path, shader or 'not-parsed', '|'.join(g for g in refs if g not in metas and g not in BUILTIN_GUIDS) or 'none'))
    for path, number, line in calls[:limit]:
        print('blit_candidate: %s:%d %s' % (path, number, line[:250]))
    for category, rows in load_calls.items():
        for path, number, line in rows[:limit]:
            print('load_candidate: %s %s:%d %s' % (category, path, number, line[:250]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('assets')
    parser.add_argument('decompiled')
    parser.add_argument('--annotation-limit', type=int, default=8)
    parser.add_argument('--source-output', help='write bounded blit call context to a separate file')
    args = parser.parse_args()
    if not 0 <= args.annotation_limit <= 100:
        parser.error('--annotation-limit must be between 0 and 100')
    audit(args.assets, args.decompiled, args.annotation_limit, args.source_output)


if __name__ == '__main__':
    main()
