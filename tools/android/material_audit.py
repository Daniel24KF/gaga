#!/usr/bin/env python3
"""Audit material GUIDs; unresolved references are not proof of missing textures.

Unity built-in GUIDs do not have project .meta files. A transparent placeholder can
break unrelated uses and is an unsafe experiment; the fill mode is intentionally disabled.
"""
import argparse
import os
import re
import sys

GUID = re.compile(r"guid:\s*([0-9a-fA-F]{32})", re.IGNORECASE)
# Also recognised by scene_refs_audit.py; these are built-in, not missing project files.
BUILTIN_GUIDS = {"0000000000000000f000000000000000"}

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--fill", action="store_true", help="write transparent placeholders")
    parser.add_argument("--top", type=int, default=10)
    args = parser.parse_args()
    if args.fill:
        parser.error('--fill is disabled: an unresolved GUID does not establish asset type or safe placeholder semantics')

    assets = args.assets
    if not os.path.isdir(assets):
        print("material_audit: no Assets directory")
        return 0

    known = set()
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if not name.endswith(".meta"):
                continue
            try:
                with open(os.path.join(root, name), "r", encoding="utf-8", errors="replace") as handle:
                    head = handle.read(400)
            except OSError:
                continue
            match = GUID.search(head)
            if match:
                known.add(match.group(1).lower())

    materials = 0
    resolved = 0
    builtin = 0
    missing = {}
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if not name.endswith(".mat"):
                continue
            materials += 1
            path = os.path.join(root, name)
            try:
                with open(path, "r", encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            for value in GUID.findall(text):
                value = value.lower()
                if value in BUILTIN_GUIDS:
                    builtin += 1
                    continue
                if value in known:
                    resolved += 1
                    continue
                missing.setdefault(value, []).append(os.path.relpath(path, assets))

    filled = 0
    print("material_audit: materials=%d refs_resolved=%d distinct_missing=%d users=%d filled=%d"
          % (materials, resolved, len(missing), sum(len(v) for v in missing.values()), filled))
    print("material_audit: builtin_references=%d (not counted as missing)" % builtin)
    for guid, users in list(missing.items())[: args.top]:
        print("material_audit: unresolved %s in %s" % (guid, ", ".join(sorted(set(users))[:3])))
    return 0


if __name__ == "__main__":
    sys.exit(main())
