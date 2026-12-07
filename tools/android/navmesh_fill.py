#!/usr/bin/env python3
"""Give scenes that reference a missing NavMeshData a NavMeshData to reference.

Only one baked navigation asset survived the extraction, but several scenes ask for
one each. A scene whose navmesh reference resolves to nothing is a scene whose route
build cannot finish - which is what a map stuck on a loading screen looks like.

This copies the surviving asset to every missing GUID. The navigation graph will not
match the geometry in those maps, so AI pathing there will be wrong, but a map that
loads with imperfect paths is worth more than a map that never loads. Nothing existing
is modified; new files carry the missing GUIDs.
"""
import argparse
import hashlib
import os
import re
import shutil
import sys

GUID_FIELD = re.compile(r"guid:\s*([0-9a-fA-F]{32})")
NAVMESH_REF = re.compile(r"\{fileID:\s*19600000,\s*guid:\s*([0-9a-fA-F]{32})", re.IGNORECASE)
ZERO = "0000000000000000f000000000000000"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    assets = args.assets
    if not os.path.isdir(assets):
        print("navmesh_fill: no Assets directory")
        return 0

    known = {}
    navmesh_source = None
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if not name.endswith(".meta"):
                continue
            path = os.path.join(root, name)
            try:
                with open(path, "r", encoding="utf-8", errors="replace") as handle:
                    head = handle.read(400)
            except OSError:
                continue
            match = GUID_FIELD.search(head)
            if not match:
                continue
            known[match.group(1).lower()] = path

    # The surviving navigation asset is not necessarily called "NavMesh": AssetRipper names
    # things after their scene, and a native asset's meta says mainObjectFileID 19600000 (class
    # 196, NavMeshData). Both signals are checked, plus the file contents as a last resort -
    # run 49 reported "no NavMeshData asset found" for something that does exist.
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if navmesh_source is not None:
                break
            path = os.path.join(root, name)
            if name.endswith(".asset.meta"):
                try:
                    with open(path, "r", encoding="utf-8", errors="replace") as handle:
                        text = handle.read(600)
                except OSError:
                    continue
                if "19600000" in text:
                    navmesh_source = path
                    break
                asset = path[:-5]
                try:
                    with open(asset, "rb") as handle:
                        head = handle.read(4096)
                except OSError:
                    continue
                if b"NavMeshData" in head:
                    navmesh_source = path
                    break

    if navmesh_source is None:
        print("navmesh_fill: no NavMeshData asset found to copy")
        return 0

    source_asset = navmesh_source[:-5]
    missing = set()
    scenes = 0
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if not name.endswith((".unity", ".prefab")):
                continue
            path = os.path.join(root, name)
            try:
                with open(path, "r", encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            scenes += 1
            for guid in NAVMESH_REF.findall(text):
                guid = guid.lower()
                if guid != ZERO and guid not in known:
                    missing.add(guid)

    filled = 0
    if missing and not args.dry_run:
        out = os.path.join(assets, "ChickenwarNavmesh")
        os.makedirs(out, exist_ok=True)
        for guid in sorted(missing):
            target = os.path.join(out, "navmesh_" + guid[:12] + ".asset")
            if os.path.exists(target):
                continue
            try:
                shutil.copyfile(source_asset, target)
                with open(navmesh_source, "r", encoding="utf-8", errors="replace") as handle:
                    meta = handle.read()
                meta = re.sub(r"^guid:\s*[0-9a-fA-F]{32}", "guid: " + guid, meta, count=1, flags=re.MULTILINE)
                with open(target + ".meta", "w", encoding="utf-8") as handle:
                    handle.write(meta)
                filled += 1
            except OSError:
                pass

    print("navmesh_fill: scenes=%d distinct_missing_navmesh=%d filled=%d source=%s%s"
          % (scenes, len(missing), filled, os.path.basename(source_asset),
             " (dry-run)" if args.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
