#!/usr/bin/env python3
"""Find materials that reference something the reconstruction does not contain.

On the device these show up as blinding white shapes: a material whose texture GUID
resolves to nothing renders white, and the sniper scope, the window frame and the
foliage cards all showed exactly that. This tool resolves every GUID a material
references against the .meta files that exist, reports the count, and can write a
placeholder at the missing GUID so the shape stops shouting.

Placeholders are 4x4 OPAQUE WHITE PNGs with a hand-written .meta carrying the missing
GUID, so Unity imports them and the reference resolves. Nothing else in the project is
touched. They must be opaque: the first attempt wrote fully transparent pixels with
`alphaTestReferenceValue: 0.5`, so any surface using that material was alpha-test
*clipped away* rather than drawn, which is the suspected cause of a walkable mask going
away. Opaque white resolves the reference without discarding the geometry.
"""
import argparse
import os
import re
import zlib
import struct
import sys

GUID = re.compile(r"guid:\s*([0-9a-fA-F]{32})", re.IGNORECASE)
SHADER = re.compile(r"m_Shader:\s*\{[^}]*guid:\s*([0-9a-fA-F]{32})", re.IGNORECASE)
PROPERTY = re.compile(r"(?<!\w)name:\s*(\S+)")

META_TEMPLATE = """fileFormatVersion: 2
guid: {guid}
TextureImporter:
  internalIDToNameTable: []
  externalObjects: {{}}
  serializedVersion: 12
  mipmaps:
    mipMapMode: 0
    enableMipMap: 0
  isReadable: 0
  sRGBTexture: 1
  alphaTestReferenceValue: 0.5
  alphaIsTransparency: 0
  textureType: 0
  textureShape: 1
  maxTextureSize: 4
  textureCompression: 1
  compressionQuality: 50
  mipmapFilter: 0
  wrapU: 1
  wrapV: 1
  filterMode: 1
  aniso: 0
  userData:
  assetBundleName:
  assetBundleVariant:
"""


def placeholder_png(path):
    """4x4 opaque white RGBA PNG, written without depending on Pillow."""
    width = height = 4
    raw = b"".join(b"\x00" + b"\xff" * (width * 4) for _ in range(height))

    def chunk(tag, data):
        body = tag + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    blob = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")
    with open(path, "wb") as handle:
        handle.write(blob)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--fill", action="store_true", help="write opaque white placeholders")
    parser.add_argument("--top", type=int, default=10)
    args = parser.parse_args()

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
    missing = {}
    # What each missing GUID is actually bound to. Without this, "distinct_missing=1 users=1515"
    # cannot be acted on: one GUID shared by 1515 materials could be a shared atlas, a mask, or
    # a single broken reference, and each needs a different answer.
    properties = {}
    shaders = {}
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
            relative = os.path.relpath(path, assets)
            shader = SHADER.search(text)
            current = "?"
            for line in text.splitlines():
                if SHADER.search(line):
                    continue
                prop = PROPERTY.search(line)
                if prop:
                    current = prop.group(1)
                for value in GUID.findall(line):
                    value = value.lower()
                    if value in known:
                        resolved += 1
                        continue
                    missing.setdefault(value, []).append(relative)
                    properties.setdefault(value, set()).add(current)
                    if shader:
                        shaders.setdefault(value, set()).add(shader.group(1).lower())

    filled = 0
    if args.fill and missing:
        out = os.path.join(assets, "ChickenwarPlaceholders")
        os.makedirs(out, exist_ok=True)
        for guid, users in missing.items():
            base = os.path.join(out, "missing_" + guid[:12])
            if not os.path.exists(base + ".png"):
                placeholder_png(base + ".png")
                with open(base + ".png.meta", "w", encoding="utf-8") as handle:
                    handle.write(META_TEMPLATE.format(guid=guid))
            filled += 1

    print("material_audit: materials=%d refs_resolved=%d distinct_missing=%d users=%d filled=%d"
          % (materials, resolved, len(missing), sum(len(v) for v in missing.values()), filled))
    for guid, users in list(missing.items())[: args.top]:
        unique = sorted(set(users))
        print("material_audit: missing %s in %s" % (guid[:12], ", ".join(unique[:3])))
        # The full GUID is what has to be searched for in the original archive; the property
        # says whether a white fill can even be right (an alpha-clipped card is not white).
        print("material_audit: missing %s property=%s shader=%s users=%d example=%s"
              % (guid,
                 ",".join(sorted(properties.get(guid, set()))[:6]),
                 ",".join(sorted(shaders.get(guid, set()))[:3]) or "?",
                 len(unique),
                 unique[0] if unique else "?"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
