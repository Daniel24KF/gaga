#!/usr/bin/env python3
"""Turn `unzip -l` output for the built APK into a folder-level size breakdown.

Run 47070048077 is the reason this exists. The PNG pass rewrote 472 files and saved
419 MB on disk, the texture importer pass verified 3775 ETC2 overrides, and the APK
still came out 2,720,472,970 bytes with `assets 5601M` unchanged to the megabyte.
Both passes therefore touch a tree that is not the payload: the 5.6 GB under
`assets/` is copied into the APK by something else, and the only way to know what is
to measure the archive itself rather than the project it came from.

usage: apk_breakdown.py <unzip-l-output> [--top 12]
Prints the largest `assets/...` folders (two path components deep) and the largest
individual entries, so the next optimisation pass has a target instead of a guess.
"""

from __future__ import annotations

import re
import sys
from collections import defaultdict

LINE = re.compile(r"^\s*(\d+)\s+\S+\s+\S+\s+(.+)$")


def parse(path: str) -> list[tuple[int, str]]:
    entries: list[tuple[int, str]] = []
    with open(path, encoding="utf-8", errors="replace") as handle:
        for line in handle:
            match = LINE.match(line.rstrip("\n"))
            if match:
                entries.append((int(match.group(1)), match.group(2).strip()))
    return entries


def human(size: int) -> str:
    return f"{size / 1048576:.0f}M"


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("usage: apk_breakdown.py <unzip-l-output> [--top N]")
        return 2

    top = 12
    if "--top" in argv:
        top = int(argv[argv.index("--top") + 1])

    entries = parse(argv[1])
    if not entries:
        print("apk_breakdown: no entries parsed")
        return 1

    total = sum(size for size, _ in entries)
    groups: dict[str, int] = defaultdict(int)
    for size, name in entries:
        parts = name.split("/")
        key = "/".join(parts[:2]) if name.startswith("assets/") else parts[0]
        groups[key] += size

    print(f"apk_breakdown: entries={len(entries)} total={human(total)}")
    for key, size in sorted(groups.items(), key=lambda item: item[1], reverse=True)[:top]:
        print(f"apk_breakdown: group {human(size):>7}  {100 * size / total:5.1f}%  {key}")

    print("apk_breakdown: largest entries")
    for size, name in sorted(entries, reverse=True)[:top]:
        print(f"apk_breakdown: file  {human(size):>7}  {name}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
