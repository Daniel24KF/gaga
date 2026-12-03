#!/usr/bin/env python3
"""Find the game-side gate that keeps DEPLOY disabled.

Why this exists: on device the deployment screen shows "Preparing routes..." and a greyed
DEPLOY button. A greyed label is the game's own `Button.interactable = false`, so the
question is not about touch input at all - it is "which condition never becomes true".
Guessing at that cost a build cycle, so instead the pipeline decompiles the game's own
assembly and prints the method that owns the string on the screen.

usage: find_deploy_gate.py <decompiled-dir> <managed-dll-dir> [project-dir] [extracted-dir]
Prints, bounded, for the human-readable notice:
  * the file and enclosing method containing "Preparing routes";
  * which assembly holds the phrase, if the decompiled tree does not;
  * how much NavMesh machinery the project has, since missing baked NavMesh is the
    leading explanation for a route generator stalling silently.
"""

from __future__ import annotations

import os
import re
import subprocess
import sys

PHRASES = ("Preparing routes", "Preparing", "DEPLOY")
MARKERS = ("NavMesh", "NavMeshData", "NavMeshSurface", "BuildNavMesh")


def method_around(text: str, index: int, context: int) -> str:
    """Return the enclosing block around index, bounded by braces."""
    # Walk back to the start of the enclosing member, not to the previous random line.
    start = max(0, index - context * 90)
    lines_before = text[start:index].split("\n")
    for offset in range(len(lines_before) - 1, -1, -1):
        candidate = lines_before[offset]
        if candidate.startswith("    ") and not candidate.startswith("     ") and "(" in candidate:
            start += sum(len(line) + 1 for line in lines_before[:offset])
            break
    depth = 0
    end = index
    opened = False
    limit = min(len(text), index + context * 60)
    cursor = index
    while cursor < limit:
        char = text[cursor]
        if char == "{":
            depth += 1
            opened = True
        elif char == "}":
            depth -= 1
            if opened and depth <= 0:
                end = cursor + 1
                break
        cursor += 1
    if not opened:
        end = min(len(text), index + context * 60)
    snippet = text[start:end]
    lines = snippet.split("\n")
    return "\n".join(lines[:context])


def main(argv: list[str]) -> int:
    if len(argv) < 3:
        print("usage: find_deploy_gate.py <decompiled-dir> <managed-dir>")
        return 2

    root = argv[1]
    managed = argv[2]
    # Run 47107942248 came back empty for "Preparing routes" in the code, which means the
    # label is not a compiled literal: it lives in a text asset (localisation table, JSON,
    # CSV) or is assembled at runtime. So the search covers both, and the bare words as well
    # as the phrase.
    needle = "Preparing routes"
    found = False

    for base, _, files in os.walk(root):
        for name in files:
            if not name.endswith(".cs"):
                continue
            path = os.path.join(base, name)
            try:
                with open(path, encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            index = text.find(needle)
            if index < 0:
                continue
            found = True
            print(f"=== GATE at {os.path.relpath(path, root)} ===")
            print(method_around(text, index, 45))
            print("=== end gate ===")
            break
        if found:
            break

    if not found:
        for base, _, files in os.walk(root):
            for name in files:
                if not name.endswith(".cs"):
                    continue
                path = os.path.join(base, name)
                try:
                    with open(path, encoding="utf-8", errors="replace") as handle:
                        text = handle.read()
                except OSError:
                    continue
                if "Preparing" in text or "routes" in text.lower():
                    print(f"GATE: partial match in {os.path.relpath(path, root)}")
                    found_partial = text.find("Preparing")
                    if found_partial >= 0:
                        print(method_around(text, found_partial, 30))
                    break

    if not found:
        print(f"GATE: '{needle}' not in the decompiled tree, searching assemblies")
        try:
            for name in sorted(os.listdir(managed)):
                if not name.endswith(".dll"):
                    continue
                path = os.path.join(managed, name)
                try:
                    out = subprocess.run(["strings", "-a", path], capture_output=True, text=True).stdout
                except OSError:
                    continue
                for phrase in ("Preparing routes", "Preparing", "DEPLOY"):
                    if phrase in out:
                        print(f"GATE: '{phrase}' found in {name}")
                        break
        except OSError as exception:
            print(f"GATE: assembly scan failed: {exception}")

    totals = {marker: 0 for marker in MARKERS}
    for base, _, files in os.walk(root):
        for name in files:
            if not name.endswith(".cs"):
                continue
            try:
                with open(os.path.join(base, name), encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            for marker in MARKERS:
                totals[marker] += text.count(marker)

    print("NAVMESH: " + " ".join(f"{marker}={count}" for marker, count in totals.items()))

    project = argv[3] if len(argv) > 3 else None
    extracted = argv[4] if len(argv) > 4 else None

    # Text assets: a label this prominent is usually localised, which is invisible to a
    # search of compiled code.
    if project and os.path.isdir(project):
        hits = 0
        for base, _, files in os.walk(project):
            for name in files:
                if not name.endswith((".csv", ".json", ".txt", ".bytes", ".xml", ".asset")):
                    continue
                path = os.path.join(base, name)
                try:
                    with open(path, encoding="utf-8", errors="replace") as handle:
                        blob = handle.read(400000)
                except OSError:
                    continue
                if "Preparing" in blob and "route" in blob.lower():
                    print(f"GATE: text asset {os.path.relpath(path, project)}")
                    index = blob.find("Preparing")
                    print(blob[max(0, index - 200):index + 200].replace("\n", " "))
                    hits += 1
                    if hits > 3:
                        break

    if extracted and os.path.isdir(extracted):
        try:
            result = subprocess.run(
                ["grep", "-rl", "--include=*", "-I", "Preparing routes", extracted],
                capture_output=True, text=True, timeout=120)
            for line in result.stdout.splitlines()[:5]:
                print(f"GATE: raw file {line}")
        except (OSError, subprocess.SubprocessError) as exception:
            print(f"GATE: raw scan failed: {exception}")

    # Navigation data in the reconstructed project is what a route generator would consume.
    if project and os.path.isdir(project):
        navmesh_assets = 0
        navmesh_scenes = 0
        for base, _, files in os.walk(project):
            for name in files:
                lowered = name.lower()
                if "navmesh" in lowered:
                    navmesh_assets += 1
                if lowered.endswith(".unity"):
                    try:
                        with open(os.path.join(base, name), "rb") as handle:
                            blob = handle.read()
                        if b"NavMesh" in blob:
                            navmesh_scenes += 1
                    except OSError:
                        pass
        print(f"NAVMESH DATA: assets={navmesh_assets} scenes_mentioning_navmesh={navmesh_scenes}")

    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
