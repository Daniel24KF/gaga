#!/usr/bin/env python3
"""Per-scene dependency audit: what each scene asks for and does not get.

Three of four maps hang before the deploy screen. The reconstruction exports what it
can and drops what it cannot decode, silently, so a scene can reference an object that
does not exist and still be a valid scene file. Whatever the loader waits for then
never arrives.

Every Unity object reference carries a local fileID, and the main asset of a class uses
classID * 100000 (Texture2D 28 -> 2800000, Mesh 43 -> 4300000, MonoScript 115 ->
11500000, NavMeshData 196 -> 19600000). That is enough to say *what kind* of thing is
missing without needing the missing file.
"""
import argparse
import os
import re
import sys
from collections import Counter, defaultdict

GUID = re.compile(r"guid:\s*([0-9a-fA-F]{32})")
FILE_ID = re.compile(r"\{fileID:\s*(-?\d+)")

CLASS_NAMES = {
    1: "GameObject", 4: "Transform", 21: "Material", 28: "Texture2D", 43: "Mesh",
    48: "Shader", 49: "TextAsset", 56: "Light", 64: "MeshCollider", 74: "AnimationClip",
    83: "AudioClip", 84: "Renderer", 114: "ScriptableObject", 115: "MonoScript",
    128: "Font", 196: "NavMeshData", 199: "ParticleSystemRenderer",
    212: "SpriteRenderer", 213: "Sprite", 238: "NavMeshObstacle",
}

ZERO = "0000000000000000f000000000000000"


def class_name(file_id):
    try:
        value = int(file_id)
    except ValueError:
        return "other"
    if value <= 0:
        return "internal"
    return CLASS_NAMES.get(value // 100000, "class%s" % (value // 100000))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--top", type=int, default=12)
    args = parser.parse_args()

    assets = args.assets
    if not os.path.isdir(assets):
        print("scene_refs: no Assets directory")
        return 0

    known = set()
    for root, _dirs, files in os.walk(assets):
        for name in files:
            if not name.endswith(".meta"):
                continue
            try:
                with open(os.path.join(root, name), "r", encoding="utf-8", errors="replace") as handle:
                    head = handle.read(300)
            except OSError:
                continue
            match = GUID.search(head)
            if match:
                known.add(match.group(1).lower())

    rows = []
    for root, _dirs, files in os.walk(assets):
        for name in sorted(files):
            if not name.endswith(".unity"):
                continue
            path = os.path.join(root, name)
            try:
                with open(path, "r", encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue

            total = 0
            missing = Counter()
            examples = []
            for match in re.finditer(r"\{fileID:\s*(-?\d+),\s*guid:\s*([0-9a-fA-F]{32}),\s*type:\s*\d+\}", text):
                file_id, guid = match.group(1), match.group(2).lower()
                total += 1
                if guid == ZERO or guid in known:
                    continue
                kind = class_name(file_id)
                missing[kind] += 1
                if len(examples) < 4:
                    examples.append("%s/%s" % (kind, guid[:8]))

            counts = ", ".join("%s:%d" % item for item in missing.most_common())
            rows.append((sum(missing.values()), name, total, counts, examples))

    rows.sort(reverse=True)
    for broken, name, total, counts, examples in rows[: args.top]:
        print("scene_refs: %-28s refs=%d unresolved=%d %s%s"
              % (name, total, broken, counts,
                 ("  e.g. " + ", ".join(examples)) if examples else ""))
    worst = rows[0][0] if rows else 0
    print("scene_refs: scenes=%d worst_unresolved=%d" % (len(rows), worst))
    return 0


if __name__ == "__main__":
    sys.exit(main())
