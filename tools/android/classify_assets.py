#!/usr/bin/env python3
"""Identify the extensionless blobs that make up most of the APK.

Run 47091084727 finally named the payload: `assets/bin` is 5602 MB of the APK, 98.8 %,
and the largest single file in the archive is only 8 MB - so it is thousands of files, not
a few videos. The project composition points the same way: 4444 MB of `.png` plus 3015 MB
of files with *no extension at all*, and AssetRipper names those by hash
(`Assets/Resources/57676375d60ba364a8b91ffcb1517375`).

That explains why the texture pass and the PNG pass both failed to move the APK: the PNGs
are only part of the story, and the extensionless half cannot be reached by anything that
filters on `*.png`. This tool says what those blobs actually are, by reading their magic
bytes, so the next optimisation pass can target them instead of guessing again.

usage: classify_assets.py <project-dir> [--top 12]
"""

from __future__ import annotations

import os
import sys
from collections import defaultdict

SIGNATURES = (
    (b"\x89PNG\r\n\x1a\n", "png"),
    (b"\xff\xd8\xff", "jpeg"),
    (b"RIFF", "riff (wav/webp)"),
    (b"OggS", "ogg"),
    (b"UnityFS", "unityfs bundle"),
    (b"UnityWeb", "unityweb bundle"),
    (b"UnityRaw", "unityraw bundle"),
    (b"PK\x03\x04", "zip"),
    (b"%YAML", "unity yaml text"),
    (b"KTX ", "ktx texture"),
    (b"DDS ", "dds texture"),
    (b"\x00\x00\x00\x00", "zero-filled"),
)


def sniff(path: str) -> str:
    try:
        with open(path, "rb") as handle:
            head = handle.read(16)
    except OSError:
        return "unreadable"

    for signature, name in SIGNATURES:
        if head.startswith(signature):
            return name

    printable = sum(1 for byte in head if 32 <= byte < 127 or byte in (9, 10, 13))
    if head and printable == len(head):
        return "ascii/text"
    return "binary/other"


def human(size: int) -> str:
    return f"{size / 1048576:.0f}M"


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("usage: classify_assets.py <project-dir> [--top N]")
        return 2

    root = argv[1]
    top = 12
    if "--top" in argv:
        top = int(argv[argv.index("--top") + 1])

    buckets: dict[str, int] = defaultdict(int)
    counts: dict[str, int] = defaultdict(int)
    largest: list[tuple[int, str, str]] = []
    extensionless = 0

    for base, _, files in os.walk(root):
        for name in files:
            path = os.path.join(base, name)
            if name.endswith((".meta", ".cs", ".asset", ".prefab", ".unity", ".mat", ".shader")):
                continue
            try:
                size = os.path.getsize(path)
            except OSError:
                continue

            if os.path.splitext(name)[1]:
                continue

            kind = sniff(path)
            extensionless += 1
            buckets[kind] += size
            counts[kind] += 1
            largest.append((size, kind, os.path.relpath(path, root)))

    total = sum(buckets.values())
    print(f"classify: extensionless files={extensionless} total={human(total)}")
    for kind, size in sorted(buckets.items(), key=lambda item: item[1], reverse=True)[:top]:
        print(f"classify: {human(size):>7}  {100 * size / max(1, total):5.1f}%  "
              f"{kind}  ({counts[kind]} files)")

    print("classify: largest extensionless files")
    for size, kind, name in sorted(largest, reverse=True)[:top]:
        print(f"classify: {human(size):>7}  {kind:16}  {name}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
