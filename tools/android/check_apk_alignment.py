#!/usr/bin/env python3
"""Report ELF PT_LOAD and stored APK native-library alignment (16 KiB).

This is a diagnostic, not a substitute for a device test or a manifest check.
"""
import argparse
import struct
import zipfile

PAGE = 16384


def elf_load_segments(stream):
    ident = stream.read(16)
    if len(ident) != 16 or ident[:4] != b'\x7fELF' or ident[4] not in (1, 2) or ident[5] not in (1, 2):
        raise ValueError('not a supported ELF file')
    endian = '<' if ident[5] == 1 else '>'
    is64 = ident[4] == 2
    fmt = endian + ('HHIQQQIHHHHHH' if is64 else 'HHIIIIIHHHHHH')
    rest = stream.read(struct.calcsize(fmt))
    if len(rest) != struct.calcsize(fmt):
        raise ValueError('truncated ELF header')
    header = struct.unpack(fmt, rest)
    phoff, phentsize, phnum = header[4], header[8], header[9]
    phfmt = endian + ('IIQQQQQQ' if is64 else 'IIIIIIII')
    size = struct.calcsize(phfmt)
    if phentsize < size or phnum == 0 or phnum > 4096:
        raise ValueError('invalid ELF program headers')
    segments = []
    for index in range(phnum):
        stream.seek(phoff + index * phentsize)
        raw = stream.read(size)
        if len(raw) != size:
            raise ValueError('truncated ELF program header')
        fields = struct.unpack(phfmt, raw)
        if fields[0] == 1:
            offset, vaddr, align = (fields[2], fields[3], fields[7]) if is64 else (fields[1], fields[2], fields[7])
            segments.append((offset, vaddr, align))
    if not segments:
        raise ValueError('no PT_LOAD segments')
    return segments


def local_data_offset(apk, info):
    apk.seek(info.header_offset)
    header = apk.read(30)
    if len(header) != 30 or header[:4] != b'PK\x03\x04':
        raise ValueError('invalid ZIP local header')
    name_len, extra_len = struct.unpack_from('<HH', header, 26)
    return info.header_offset + 30 + name_len + extra_len


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('apk')
    args = parser.parse_args()
    failures = 0
    with open(args.apk, 'rb') as raw, zipfile.ZipFile(raw) as archive:
        libs = [i for i in archive.infolist() if i.filename.startswith('lib/') and i.filename.endswith('.so')]
        if not libs:
            print('FAIL: no native libraries found')
            return 1
        for info in libs:
            try:
                with archive.open(info) as lib:
                    segments = elf_load_segments(lib)
                elf_ok = all(a >= PAGE and (a & (a - 1)) == 0 and o % PAGE == v % PAGE for o, v, a in segments)
                data_offset = local_data_offset(raw, info)
                stored = info.compress_type == zipfile.ZIP_STORED
                zip_ok = not stored or data_offset % PAGE == 0
                print(f'{info.filename}: ELF={"PASS" if elf_ok else "FAIL"} '
                      f'alignments={[a for _, _, a in segments]} '
                      f'ZIP={"N/A" if not stored else "PASS" if zip_ok else "FAIL"} '
                      f'{"stored offset=" + str(data_offset) if stored else "compressed (extraction required)"}')
                failures += not (elf_ok and zip_ok)
            except (ValueError, OSError, EOFError, struct.error, zipfile.BadZipFile) as exc:
                failures += 1
                print(f'{info.filename}: FAIL: {exc}')
    print(f'Native 16 KiB alignment: {"FAIL" if failures else "PASS"}; libraries={len(libs)} failures={failures}')
    return 1 if failures else 0


if __name__ == '__main__':
    raise SystemExit(main())
