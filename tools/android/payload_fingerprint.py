#!/usr/bin/env python3
"""Hash the complete Assets tree before/after optional passes; never write into it."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys


def fingerprint(root):
    root = Path(root)
    if not root.is_dir() or root.is_symlink():
        raise ValueError('Assets must be an existing non-symlink directory')
    digest = hashlib.sha256()
    count = total = 0
    for folder, dirs, files in os.walk(root, followlinks=False, onerror=lambda exc: (_ for _ in ()).throw(exc)):
        dirs.sort()
        files.sort()
        for name in dirs:
            if (Path(folder) / name).is_symlink():
                raise ValueError('symlinked directory in Assets: ' + str(Path(folder) / name))
        for name in files:
            path = Path(folder) / name
            if path.is_symlink() or not path.is_file():
                raise ValueError('non-regular asset: ' + str(path))
            rel = path.relative_to(root).as_posix().encode('utf-8', 'surrogateescape')
            file_hash = hashlib.sha256()
            size = 0
            with path.open('rb') as handle:
                while True:
                    block = handle.read(1024 * 1024)
                    if not block:
                        break
                    size += len(block)
                    file_hash.update(block)
            digest.update(len(rel).to_bytes(8, 'big'))
            digest.update(rel)
            digest.update(size.to_bytes(8, 'big'))
            digest.update(file_hash.digest())
            count += 1
            total += size
    return {'algorithm': 'sha256-path-size-content-v1', 'files': count, 'bytes': total, 'sha256': digest.hexdigest()}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('assets')
    parser.add_argument('--stage', required=True, choices=['before', 'after'])
    parser.add_argument('--output', required=True)
    parser.add_argument('--compare', help='before JSON; report whether trees match')
    parser.add_argument('--require-unchanged', action='store_true', help='fail on a changed tree')
    args = parser.parse_args()
    if args.require_unchanged and not args.compare:
        parser.error('--require-unchanged needs --compare')
    if Path(args.output).resolve().is_relative_to(Path(args.assets).resolve()):
        parser.error('--output must be outside Assets')
    result = fingerprint(args.assets)
    with open(args.output, 'w', encoding='utf-8') as f:
        json.dump(result, f, sort_keys=True)
        f.write('\n')
    print('payload_fingerprint: stage=%s files=%d bytes=%d sha256=%s' % (args.stage, result['files'], result['bytes'], result['sha256']))
    if args.compare:
        with open(args.compare, encoding='utf-8') as f:
            before = json.load(f)
        same = before == result
        print('payload_fingerprint: unchanged=' + str(same).lower())
        if args.require_unchanged and not same:
            return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
