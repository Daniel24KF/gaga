#!/usr/bin/env python3
"""
package_skill.py — Repackage the unity-android-optimizer-swarm skill into a
standard ZIP archive (`<name>.skills`) whose root is the skill folder.

Run from anywhere:  python scripts/package_skill.py
The bundle folder is resolved relative to this file, so re-running after
SkillEvolutionBot refines the skill always ships the latest version.
"""
from __future__ import annotations

import os
import sys
import zipfile

BUNDLE_NAME = "unity-android-optimizer-swarm"
OUT_NAME = "unity-android-optimizer-swarm.skills"
DEFAULT_OUT_DIR = "/home/user/artifacts"


def main() -> int:
    here = os.path.dirname(os.path.abspath(__file__))
    root = os.path.dirname(here)            # .../unity-android-optimizer-swarm
    if os.path.basename(root) != BUNDLE_NAME:
        root = os.path.join(os.path.dirname(root), BUNDLE_NAME)
    if not os.path.isdir(root):
        print(f"[error] bundle folder not found: {root}", file=sys.stderr)
        return 2

    out_dir = os.environ.get("SKILL_OUT_DIR", DEFAULT_OUT_DIR)
    os.makedirs(out_dir, exist_ok=True)
    out = os.path.join(out_dir, OUT_NAME)

    if os.path.exists(out):
        os.remove(out)

    n = 0
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        for dp, dirs, files in os.walk(root):
            dirs[:] = sorted(d for d in dirs if d != "__pycache__")
            for f in sorted(files):
                if f.endswith((".pyc", ".pyo")):
                    continue
                p = os.path.join(dp, f)
                arc = os.path.relpath(p, os.path.dirname(root))  # -> unity-android-optimizer-swarm/...
                z.write(p, arc)
                n += 1
    size = os.path.getsize(out)
    print(f"[done] packaged {n} files -> {out} ({size} bytes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
