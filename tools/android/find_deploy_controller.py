#!/usr/bin/env python3
"""Find the code and the UI object behind the deployment stall.

Three searches have now failed to find "Preparing routes" as a compiled literal: the
decompiled sources, all 113 managed assemblies, and the project's text assets. That
leaves two places it can live, and this tool checks both:

  1. a scene or prefab - Unity serialises UI labels into the scene YAML as m_Text, so the
     phrase would sit in rectangle 771 / .unity files rather than in code. If that hits, the
     nearest m_Script GUID above it is resolved through the project's .meta files, which
     names the component that owns the label;
  2. a controller class rather than a label - so every `interactable` assignment in the
     game's own sources is listed with its enclosing method, which is where a readiness flag
     would be turned into a disabled button.

usage: find_deploy_controller.py <decompiled-dir> <project-dir> [--limit 6]
"""

from __future__ import annotations

import os
import re
import sys

INTERESTING = ("deploy", "loadout", "deployment", "route", "prep", "spawn")
SCRIPT_LINE = re.compile(r"m_Script:\s*\{fileID:\s*\d+,\s*guid:\s*([0-9a-f]{32})")


def context(text: str, index: int, lines_before: int = 6, lines_after: int = 10) -> str:
    start = text.rfind("\n", 0, index)
    for _ in range(lines_before):
        previous = text.rfind("\n", 0, max(0, start))
        if previous < 0:
            break
        start = previous
    end = text.find("\n", index)
    for _ in range(lines_after):
        following = text.find("\n", end + 1) if end >= 0 else -1
        if following < 0:
            break
        end = following
    snippet = text[start + 1:end if end > 0 else len(text)]
    return "\n".join(line.rstrip() for line in snippet.split("\n")[: lines_before + lines_after + 2])


def scan_scenes(project: str, limit: int) -> int:
    hits = 0
    for base, _, files in os.walk(project):
        for name in files:
            if not name.endswith((".unity", ".prefab", ".asset")):
                continue
            path = os.path.join(base, name)
            try:
                if os.path.getsize(path) > 8 * 1024 * 1024:
                    continue
                with open(path, encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            for match in re.finditer(r"Preparing", text):
                snippet = context(text, match.start(), 3, 3)
                print(f"LABEL: {os.path.relpath(path, project)}")
                print(snippet)
                guid = None
                for script in SCRIPT_LINE.finditer(text, 0, match.start()):
                    guid = script.group(1)
                if guid:
                    print(f"LABEL: owning script guid={guid}")
                hits += 1
                if hits >= limit:
                    return hits
    return hits


def map_guid(project: str, guid: str) -> str | None:
    for base, _, files in os.walk(project):
        for name in files:
            if not name.endswith(".meta"):
                continue
            path = os.path.join(base, name)
            try:
                with open(path, encoding="utf-8", errors="replace") as handle:
                    head = handle.read(400)
            except OSError:
                continue
            if guid in head:
                return os.path.relpath(path[:-5], project)
    return None


def scan_raw(project: str, limit: int) -> int:
    """Byte-level catch-all: any file under the project containing the ASCII 'Preparing'.

    The extension list was a guess - if the label lives in a localisation table with an
    unfamiliar suffix, or inside a small binary, an extension filter misses it. Reading the
    bytes cannot miss it, and the files are small enough for this to be cheap.
    """
    hits = 0
    needle = b"Preparing"
    for base, _, files in os.walk(project):
        for name in files:
            path = os.path.join(base, name)
            try:
                if os.path.getsize(path) > 24 * 1024 * 1024:
                    continue
                with open(path, "rb") as handle:
                    blob = handle.read()
            except OSError:
                continue
            if needle not in blob:
                continue
            print(f"RAW: {os.path.relpath(path, project)} ({len(blob)} bytes)")
            index = blob.find(needle)
            window = blob[max(0, index - 160):index + 160]
            print("RAW: " + window.decode("utf-8", errors="replace").replace("\n", " ")[:320])
            hits += 1
            if hits >= limit:
                return hits
    return hits


def scan_code(root: str, limit: int) -> int:
    shown = 0
    for base, _, files in os.walk(root):
        for name in files:
            if not name.endswith(".cs"):
                continue
            lowered = name.lower()
            path = os.path.join(base, name)
            try:
                with open(path, encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            for match in re.finditer(r"interactable\s*=", text):
                interesting = any(token in lowered for token in INTERESTING) or any(
                    token in text[max(0, match.start() - 400):match.start()].lower()
                    for token in ("deploy", "route", "prep"))
                if not interesting:
                    continue
                print(f"CODE: {os.path.relpath(path, root)}")
                print(context(text, match.start(), 4, 4))
                shown += 1
                if shown >= limit:
                    return shown
    return shown


def main(argv: list[str]) -> int:
    if len(argv) < 3:
        print("usage: find_deploy_controller.py <decompiled-dir> <project-dir>")
        return 2

    root, project = argv[1], argv[2]
    limit = 6
    if "--limit" in argv:
        limit = int(argv[argv.index("--limit") + 1])

    labels = scan_scenes(project, limit) if os.path.isdir(project) else 0
    print(f"SUMMARY: label_hits={labels}")

    if labels == 0 and os.path.isdir(project):
        raw = scan_raw(project, limit)
        print(f"SUMMARY: raw_hits={raw}")

    if labels == 0:
        codes = scan_code(root, limit) if os.path.isdir(root) else 0
        print(f"SUMMARY: interactable_sites={codes}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
