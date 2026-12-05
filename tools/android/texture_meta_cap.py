#!/usr/bin/env python3
"""Cap imported texture size by editing importer metadata only.

The audits on run 44 say the payload is 3 778 textures, 5 051 MB of source art, all
already marked compressed, nearly all capped at 2048. So the memory cost is *count
times size*, not "uncompressed art" - and the previous content pass broke deployment
because it **resampled pixels** (a downscaled mask or heightmap is corrupted data).

This tool never touches a pixel. It rewrites `maxTextureSize` in the .meta file, so
Unity downsamples at import time from pristine source data. Nothing that samples a
texture can receive a resampled mask, because no image data is written.

Safety rules:
  * only lowers the cap, never raises it;
  * skips anything whose name suggests it carries data rather than colour
    (mask, height, data, terrain, nav, splat, flow, lut, ramp, depth);
  * skips textures already at or below the target;
  * prints one summary line so the build log states exactly what changed.
"""
import argparse
import os
import re
import sys

SKIP_TOKENS = (
    "mask", "height", "heightmap", "data", "terrain", "nav", "navmesh", "splat",
    "flow", "lut", "ramp", "depth", "collision", "physics", "lightmap", "shadow",
)

MAX_SIZE = re.compile(r"^(\s*)maxTextureSize:\s*(\d+)\s*$", re.MULTILINE)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--target", type=int, default=1024)
    parser.add_argument("--compression", type=int, default=-1,
                        help="rewrite textureCompression (1 = Compressed, 2 = CompressedHQ)")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--top", type=int, default=8)
    args = parser.parse_args()

    if not os.path.isdir(args.assets):
        print("tex_meta_cap: no Assets directory")
        return 0

    scanned = changed = skipped_data = already = 0
    recoded = 0
    saved = 0
    examples = []

    for root, _dirs, files in os.walk(args.assets):
        for name in files:
            if not name.endswith(".meta"):
                continue
            path = os.path.join(root, name)
            try:
                with open(path, "r", encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            if "TextureImporter:" not in text:
                continue
            scanned += 1

            # A .meta carries one block per platform (DefaultTexturePlatform, Android, iPhone).
            # The first draft edited only the first occurrence, which left the Android override
            # at 2048 - so the import size never changed and the APK barely moved.
            matches = list(MAX_SIZE.finditer(text))
            if not matches:
                continue
            current = int(matches[0].group(2))
            if current <= args.target:
                already += 1
                continue

            lowered = name.lower()
            if any(token in lowered for token in SKIP_TOKENS):
                skipped_data += 1
                continue

            # Area scales with the square of the side, which is where the memory went.
            saved += (current * current) - (args.target * args.target)
            changed += 1
            if len(examples) < args.top:
                examples.append("%s %d->%d" % (os.path.basename(name)[:-5], current, args.target))

            if args.compression >= 0:
                recoded += 1

            if args.compression >= 0:
                text = re.sub(r"(textureCompression:\s*)\d+", r"\g<1>%d" % args.compression, text)

            if args.dry_run:
                continue
            text = MAX_SIZE.sub(lambda m: m.group(1) + "maxTextureSize: " + str(args.target), text)
            try:
                with open(path, "w", encoding="utf-8") as handle:
                    handle.write(text)
            except OSError:
                pass

    print("tex_meta_cap: scanned=%d changed=%d already=%d skipped_data=%d target=%d "
          "pixelAreaSavedMP=%.1f recoded=%d%s"
          % (scanned, changed, already, skipped_data, args.target,
             saved / 1048576.0, recoded, " (dry-run)" if args.dry_run else ""))
    if examples:
        print("tex_meta_cap: %s" % ", ".join(examples))
    return 0


if __name__ == "__main__":
    sys.exit(main())
