#!/usr/bin/env python3
"""Cheap mesh import settings, applied to metadata only.

Two knobs matter and both are pure metadata:

  * isReadable - a readable mesh keeps a second, CPU-side copy of every vertex in
    memory. The game renders meshes; it does not read them back.
  * meshCompression - compresses vertex data (position/normal/uv) at import, trading a
    little precision for a smaller resident set.

Only ModelImporter and MeshImporter blocks are touched, and only to make them
cheaper: readable is never turned on, compression is never lowered.
"""
import argparse
import os
import re
import sys

READABLE = re.compile(r"^(\s*)isReadable:\s*1\s*$", re.MULTILINE)
COMPRESSION = re.compile(r"^(\s*)meshCompression:\s*0\s*$", re.MULTILINE)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    if not os.path.isdir(args.assets):
        print("mesh_meta_pass: no Assets directory")
        return 0

    scanned = readable_off = compressed = 0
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
            if "ModelImporter:" not in text and "MeshImporter:" not in text:
                continue
            scanned += 1

            edited = text
            edited, hits = READABLE.subn(lambda m: m.group(1) + "isReadable: 0", edited)
            if hits:
                readable_off += hits
            edited, hits = COMPRESSION.subn(lambda m: m.group(1) + "meshCompression: 1", edited)
            if hits:
                compressed += hits

            if edited != text and not args.dry_run:
                try:
                    with open(path, "w", encoding="utf-8") as handle:
                        handle.write(edited)
                except OSError:
                    pass

    print("mesh_meta_pass: scanned=%d readable_off=%d compressed=%d%s"
          % (scanned, readable_off, compressed, " (dry-run)" if args.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
