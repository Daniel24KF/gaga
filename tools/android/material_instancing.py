#!/usr/bin/env python3
"""Turn on GPU instancing for every material that does not already use it.

The project ships VisualDesignCafe's instancing library, which means the art was
authored for instanced rendering - but AssetRipper rebuilds materials with the flag
off, so identical foliage and props are submitted one draw call at a time. The flag is
metadata; a shader without instancing support simply ignores it.
"""
import argparse
import os
import re
import sys

FLAG = re.compile(r"^(\s*)m_EnableInstancingVariants:\s*0\s*$", re.MULTILINE)
PRESENT = re.compile(r"^\s*m_EnableInstancingVariants:", re.MULTILINE)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    if not os.path.isdir(args.assets):
        print("material_instancing: no Assets directory")
        return 0

    materials = enabled = 0
    for root, _dirs, files in os.walk(args.assets):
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

            edited = text
            if FLAG.search(edited):
                edited = FLAG.sub(lambda m: m.group(1) + "m_EnableInstancingVariants: 1", edited)
            elif not PRESENT.search(edited):
                # Insert next to the shader keywords, which every AssetRipper material has.
                edited = re.sub(r"(^(\s*)m_ShaderKeywords:.*$)",
                                r"\1\n\2m_EnableInstancingVariants: 1",
                                edited, count=1, flags=re.MULTILINE)

            if edited != text:
                enabled += 1
                if not args.dry_run:
                    try:
                        with open(path, "w", encoding="utf-8") as handle:
                            handle.write(edited)
                    except OSError:
                        pass

    print("material_instancing: materials=%d enabled=%d%s"
          % (materials, enabled, " (dry-run)" if args.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
