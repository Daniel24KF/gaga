#!/usr/bin/env python3
"""Audio memory: stream the long clips, compress the short ones.

AudioImporter defaults after a reconstruction are usually "decompress on load" and
uncompressed PCM, which is the most expensive combination for memory. Long clips are
streamed instead of held decoded; music and ambience become Vorbis.
"""
import argparse
import os
import re
import sys

LOAD_TYPE = re.compile(r"^(\s*)loadType:\s*\d+\s*$", re.MULTILINE)
FORMAT = re.compile(r"^(\s*)compressionFormat:\s*0\s*$", re.MULTILINE)

AUDIO_EXTENSIONS = (".wav", ".ogg", ".mp3", ".aif", ".aiff", ".flac")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets")
    parser.add_argument("--stream-kb", type=int, default=512)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    if not os.path.isdir(args.assets):
        print("audio_meta_pass: no Assets directory")
        return 0

    scanned = streamed = recoded = 0
    for root, _dirs, files in os.walk(args.assets):
        for name in files:
            if not name.endswith(".meta"):
                continue
            clip = name[:-5]
            if not clip.lower().endswith(AUDIO_EXTENSIONS):
                continue
            path = os.path.join(root, name)
            try:
                with open(path, "r", encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            if "AudioImporter:" not in text:
                continue
            scanned += 1

            try:
                size_kb = os.path.getsize(os.path.join(root, clip)) / 1024.0
            except OSError:
                size_kb = 0

            edited = text
            edited, hits = FORMAT.subn(lambda m: m.group(1) + "compressionFormat: 1", edited)
            recoded += hits
            if size_kb >= args.stream_kb:
                edited, hits = LOAD_TYPE.subn(lambda m: m.group(1) + "loadType: 2", edited)
                streamed += hits

            if edited != text and not args.dry_run:
                try:
                    with open(path, "w", encoding="utf-8") as handle:
                        handle.write(edited)
                except OSError:
                    pass

    print("audio_meta_pass: clips=%d recoded=%d streamed=%d%s"
          % (scanned, recoded, streamed, " (dry-run)" if args.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
