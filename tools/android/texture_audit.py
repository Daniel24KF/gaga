#!/usr/bin/env python3
"""Inventory texture import settings in a reconstructed Unity project.

The APK payload is 4.8 GB and 98.6 % of it is assets/bin. A phone that is lagging
on that payload is, in practice, either sampling uncompressed textures at full
bandwidth or thrashing GPU memory. Both questions are answerable before a build
finishes: AssetRipper writes a .meta per asset, and the TextureImporter block in
that .meta says whether compression was requested, what the max size is, and
whether mipmaps exist.

Printed as one line so it can go straight into a GitHub annotation.
"""
import argparse
import os
import struct
import sys
from collections import Counter


def png_size(path):
    """Width/height from a PNG IHDR, without loading the image."""
    try:
        with open(path, "rb") as handle:
            head = handle.read(33)
        if head[:8] != b"\x89PNG\r\n\x1a\n":
            return None
        return struct.unpack(">II", head[16:24])
    except Exception:
        return None


def jpeg_size(path):
    """Width/height from a JPEG SOF marker."""
    try:
        with open(path, "rb") as handle:
            data = handle.read(200000)
        index = 2
        while index < len(data) - 9:
            if data[index] != 0xFF:
                index += 1
                continue
            marker = data[index + 1]
            if marker in (0xC0, 0xC1, 0xC2, 0xC3, 0xC5, 0xC6, 0xC7, 0xC9, 0xCA, 0xCB):
                height, width = struct.unpack(">HH", data[index + 5:index + 9])
                return width, height
            length = struct.unpack(">H", data[index + 2:index + 4])[0]
            index += 2 + length
    except Exception:
        pass
    return None


def meta_field(text, name):
    """Value of a YAML field inside a TextureImporter block."""
    for line in text.splitlines():
        stripped = line.strip()
        if stripped.startswith(name + ":"):
            return stripped.split(":", 1)[1].strip()
    return None


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets", help="project Assets directory")
    parser.add_argument("--top", type=int, default=6)
    args = parser.parse_args()

    assets = args.assets
    if not os.path.isdir(assets):
        print("tex_audit: no Assets directory at %s" % assets)
        return 0

    images = {}
    for root, _dirs, files in os.walk(assets):
        for name in files:
            extension = os.path.splitext(name)[1].lower()
            if extension in (".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".tif", ".tiff"):
                path = os.path.join(root, name)
                try:
                    images[path] = os.path.getsize(path)
                except OSError:
                    pass

    total_bytes = sum(images.values())
    width_source = Counter()
    big = 0
    compression = Counter()
    max_sizes = Counter()
    mipmaps_off = 0
    readable = 0
    biggest = []
    metadatas = 0

    for path, size in images.items():
        meta_path = path + ".meta"
        if not os.path.exists(meta_path):
            continue
        try:
            with open(meta_path, "r", encoding="utf-8", errors="replace") as handle:
                text = handle.read(6000)
        except OSError:
            continue
        if "TextureImporter:" not in text:
            continue
        metadatas += 1

        value = meta_field(text, "textureCompression")
        compression[value if value else "unset"] += 1
        value = meta_field(text, "maxTextureSize")
        max_sizes[value if value else "unset"] += 1
        value = meta_field(text, "enableMipMap")
        if value == "0":
            mipmaps_off += 1
        value = meta_field(text, "isReadable")
        if value == "1":
            readable += 1

        dimensions = None
        lower = path.lower()
        if lower.endswith(".png"):
            dimensions = png_size(path)
            width_source["png-header"] += 1
        elif lower.endswith((".jpg", ".jpeg")):
            dimensions = jpeg_size(path)
            width_source["jpeg-header"] += 1
        if dimensions:
            widest = max(dimensions)
            if widest > 2048:
                big += 1
            biggest.append((size, widest, os.path.relpath(path, assets)))

    biggest.sort(reverse=True)
    top = "; ".join("%s %dpx %.1fMB" % (name, widest, size / 1048576.0)
                    for size, widest, name in biggest[: args.top])

    print("tex_audit: images=%d totalMB=%.0f meta=%d over2048=%d compression=%s maxsize=%s "
          "mipmaps_off=%d readable=%d headers=%s"
          % (len(images), total_bytes / 1048576.0, metadatas, big,
             ",".join("%s:%d" % item for item in sorted(compression.items())),
             ",".join("%s:%d" % item for item in sorted(max_sizes.items())),
             mipmaps_off, readable, ",".join(sorted(width_source))))
    if top:
        print("tex_audit: biggest %s" % top)
    return 0


if __name__ == "__main__":
    sys.exit(main())
