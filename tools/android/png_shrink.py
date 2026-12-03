#!/usr/bin/env python3
"""Shrink the PNG payload AssetRipper writes into the reconstructed project (M4).

The APK from run 47053377942 is 96 % `assets/`: 5601 MB of Unity data files, and the
source tree's PNGs alone are 4997 MB. Changing the *importer* settings did nothing
(ETC2/2048/texture pass verified, APK size unchanged to within a kilobyte), which means
those images reach the device as image files rather than as imported textures - the game
loads them itself. So the only lever that moves the APK is the images on disk.

What this does, per PNG:
  * resizes anything larger than --max on its long edge (Lanczos) - 4096 and 8192 px
    source art is far beyond what a phone screen needs;
  * re-encodes with max deflate, so even images under the cap usually get smaller;
  * leaves 16-bit and float images completely alone (heightmaps, masks - resizing or
    re-encoding those causes banding);
  * skips lightmaps, cookies, terrain splat/control maps and Editor assets, exactly like
    the importer pass, because those break rather than shrink.

It is bounded by --budget seconds: whatever is not converted keeps its original bytes, so
a long-running job can never be the reason a build fails.

usage: png_shrink.py <project-or-assets-dir> [--max 2048] [--budget 1200]
"""

from __future__ import annotations

import sys
import time
from pathlib import Path

from PIL import Image

EXCLUDED = ("lightmap", "cookie", "terrain", "splat", "_control", "/editor/")
SKIP_MODES = ("I;16", "I", "F")


def is_excluded(path: Path) -> bool:
    lowered = str(path).lower()
    return any(token in lowered for token in EXCLUDED)


def shrink(path: Path, max_size: int) -> tuple[int, int, str]:
    before = path.stat().st_size
    try:
        with Image.open(path) as image:
            image.load()
            if image.mode in SKIP_MODES:
                return before, before, "skip16"
            width, height = image.size
            if max(width, height) <= max_size and before < 1_500_000:
                return before, before, "small"
            if max(width, height) > max_size:
                scale = max_size / float(max(width, height))
                target = (max(1, int(width * scale)), max(1, int(height * scale)))
                working = image.resize(target, Image.LANCZOS)
            else:
                working = image.copy()
            if working.mode == "P":
                working = working.convert("RGBA")
    except Exception as exception:  # noqa: BLE001 - one bad file must never stop the pass
        return before, before, f"error:{type(exception).__name__}"

    try:
        working.save(path, "PNG", optimize=True, compress_level=9)
    except Exception as exception:  # noqa: BLE001
        return before, before, f"error:{type(exception).__name__}"
    finally:
        working.close()

    return before, path.stat().st_size, "ok"


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("usage: png_shrink.py <dir> [--max N] [--budget S]")
        return 2

    root = Path(argv[1])
    max_size = 2048
    budget = 1200
    index = 2
    while index < len(argv):
        if argv[index] == "--max" and index + 1 < len(argv):
            max_size = int(argv[index + 1])
            index += 2
        elif argv[index] == "--budget" and index + 1 < len(argv):
            budget = int(argv[index + 1])
            index += 2
        else:
            index += 1

    if not root.exists():
        print(f"png_shrink: no directory at {root}")
        return 1

    started = time.time()
    scanned = 0
    changed = 0
    skipped = 0
    errors = 0
    before_total = 0
    after_total = 0

    for path in root.rglob("*.png"):
        if not path.is_file() or is_excluded(path):
            skipped += 1
            continue

        scanned += 1
        before, after, status = shrink(path, max_size)
        if status == "ok" and after < before:
            changed += 1
            before_total += before
            after_total += after
        elif status.startswith("error"):
            errors += 1
        else:
            skipped += 1

        if scanned % 250 == 0:
            print(f"png_shrink: {scanned} scanned, {changed} shrunk, "
                  f"{(time.time() - started):.0f}s")
        if time.time() - started > budget:
            print(f"png_shrink: budget {budget}s reached after {scanned} files")
            break

    print(f"png_shrink: scanned={scanned} shrunk={changed} skipped={skipped} errors={errors} "
          f"max={max_size} saved={(before_total - after_total) / 1048576:.0f}MB "
          f"of {before_total / 1048576:.0f}MB in {(time.time() - started):.0f}s")

    biggest = sorted(((p.stat().st_size, p) for p in root.rglob("*.png") if p.is_file()),
                     reverse=True)[:10]
    for size, path in biggest:
        print(f"png_shrink: still-large {size / 1048576:8.1f}MB {path}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
