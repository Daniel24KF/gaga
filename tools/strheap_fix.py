#!/usr/bin/env python3
"""Normalise mangled metadata names in the #Strings heap of a .NET assembly, in place.

Why: CHICKENWAR's Assembly-CSharp was protected with names no compiler would ever emit,
e.g. ``BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18``.  Mono binds
references lazily so the shipped Windows build copes, but UnityLinker resolves everything
up front and aborts the Android build with ``Unresolved type reference``.

How: the CLI metadata ``#Strings`` heap holds every type / method / field / parameter name.
Each entry is a NUL-terminated UTF-8 string addressed by byte offset, so rewriting bytes
*inside* an entry (never changing its length) renames a definition and every reference to
it in one step, with no offset fix-ups.  Definitions and references use the same rule, so
they keep matching; the pending reference simply starts resolving.

Only bytes from a conservative blacklist are replaced, all with ``_``:
  # ( ) ? ' , : ; ! % & * + | \\ " / [ ] { } ^ ~ <space>  and any byte <0x20 or >=0x7F.
Deliberately legal and untouched: letters, digits, ``_ . ` < > $ @ = -``.
``=`` must survive (``<PrivateImplementationDetails>/__StaticArrayInitTypeSize=24`` is
normal Roslyn output present in shipped Unity assemblies) and ``-`` must survive
(``Assembly-CSharp-firstpass``-style assembly identities must keep matching their files).

The ``#US`` (user string) heap is never touched: only metadata names live in ``#Strings``.

usage: strheap_fix.py <directory-with-dlls> ...
"""

from __future__ import annotations

import sys
from pathlib import Path

# Characters that never appear in a legitimate metadata name but do appear in obfuscated
# ones.  Everything else is left alone, so assembly identities, Roslyn's
# ``<Method>g__Local|0_0`` names, ``__StaticArrayInitTypeSize=24`` and native module names
# all survive untouched.
LEGAL_EXTRA = set(b"_`<>$@=-|.")
SUSPECT = set(b"#()?',:;!%&*^~[]{}\" ")


def is_illegal(entry: bytes, index: int) -> bool:
    byte = entry[index]
    if byte >= 0x7F or byte < 0x20:
        return True  # non-ASCII / control: the obfuscator's Unicode-format-character names
    if byte in b"0123456789":
        return False
    if 0x41 <= byte <= 0x5A or 0x61 <= byte <= 0x7A:
        return False
    if byte in LEGAL_EXTRA:
        return False
    return byte in SUSPECT


class PE:
    def __init__(self, data: bytes) -> None:
        self.data = data
        if data[:2] != b"MZ":
            raise ValueError("not a PE file (no MZ)")
        pe = int.from_bytes(data[0x3C:0x40], "little")
        if data[pe : pe + 4] != b"PE\0\0":
            raise ValueError("not a PE file (no PE signature)")
        coff = pe + 4
        self.sections_count = int.from_bytes(data[coff + 2 : coff + 4], "little")
        optional_size = int.from_bytes(data[coff + 16 : coff + 18], "little")
        optional = coff + 20
        magic = int.from_bytes(data[optional : optional + 2], "little")
        directories = optional + (96 if magic == 0x10B else 112)
        cli_rva = int.from_bytes(data[directories + 14 * 8 : directories + 14 * 8 + 4], "little")
        if cli_rva == 0:
            raise ValueError("no CLR header (not a managed assembly)")
        self.sections = []
        table = optional + optional_size
        for index in range(self.sections_count):
            header = table + 40 * index
            virtual_size = int.from_bytes(data[header + 8 : header + 12], "little")
            virtual_address = int.from_bytes(data[header + 12 : header + 16], "little")
            raw_size = int.from_bytes(data[header + 16 : header + 20], "little")
            raw_pointer = int.from_bytes(data[header + 20 : header + 24], "little")
            self.sections.append((virtual_address, virtual_size, raw_size, raw_pointer))
        self.cli_offset = self.rva_to_offset(cli_rva)

    def rva_to_offset(self, rva: int) -> int:
        for virtual_address, virtual_size, raw_size, raw_pointer in self.sections:
            span = max(virtual_size, raw_size)
            if virtual_address <= rva < virtual_address + span:
                return raw_pointer + (rva - virtual_address)
        raise ValueError(f"RVA 0x{rva:X} is outside every section")


def strings_heap(data: bytes) -> tuple[int, int]:
    pe = PE(data)
    cli = pe.cli_offset
    metadata_rva = int.from_bytes(data[cli + 8 : cli + 12], "little")
    metadata = pe.rva_to_offset(metadata_rva)
    if data[metadata : metadata + 4] != b"BSJB":
        raise ValueError("no metadata signature (BSJB)")
    version_length = int.from_bytes(data[metadata + 12 : metadata + 16], "little")
    cursor = metadata + 16 + version_length
    cursor += 2  # flags
    stream_count = int.from_bytes(data[cursor : cursor + 2], "little")
    cursor += 2
    for _ in range(stream_count):
        offset = int.from_bytes(data[cursor : cursor + 4], "little")
        size = int.from_bytes(data[cursor + 4 : cursor + 8], "little")
        cursor += 8
        start = cursor
        while data[cursor] != 0:
            cursor += 1
        name = data[start:cursor].decode("ascii", "replace")
        cursor += 1
        cursor = (cursor + 3) & ~3
        if name == "#Strings":
            return metadata + offset, size
    raise ValueError("no #Strings stream")


def sanitise(data: bytearray, start: int, size: int, limit: int = 25) -> tuple[int, int, list[str]]:
    if start <= 0 or start + size > len(data):
        raise ValueError("strings heap is outside the file")
    # Guard against having mis-located the heap: metadata names are NUL-terminated and
    # never contain control characters, while #Blob/#GUID/#US regions are full of them.
    control = [byte for byte in data[start:start + size] if byte < 0x20 and byte != 0]
    if control:
        raise ValueError(f"region does not look like #Strings ({len(control)} control bytes)")
    report: list[str] = []
    changed = 0
    entries = 0
    cursor = start
    end = start + size
    while cursor < end:
        entry_start = cursor
        while cursor < end and data[cursor] != 0:
            cursor += 1
        raw = bytes(data[entry_start:cursor])
        cursor += 1
        if not raw:
            continue
        entries += 1
        if b"/" in raw or b"\\" in raw:
            continue  # path-like entry (native module or embedded resource name)
        bad = [index for index in range(len(raw)) if is_illegal(raw, index)]
        if not bad:
            continue
        for index in bad:
            data[entry_start + index] = 0x5F  # '_'
        changed += 1
        if len(report) < limit:
            before = raw.decode("utf-8", "backslashreplace")
            after = bytes(data[entry_start:entry_start + len(raw)]).decode("utf-8", "backslashreplace")
            report.append(f"    '{before}' -> '{after}'")
    return entries, changed, report


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("usage: strheap_fix.py <directory-with-dlls> ...")
        return 2
    total_files = 0
    total_changed = 0
    for directory in argv[1:]:
        root = Path(directory)
        if not root.is_dir():
            print(f"strheap_fix: no directory at {root}")
            continue
        for dll in sorted(root.glob("*.dll")):
            try:
                original = dll.read_bytes()
                start, size = strings_heap(original)
                data = bytearray(original)
                entries, changed, report = sanitise(data, start, size)
                total_files += 1
                if changed:
                    total_changed += changed
                    dll.write_bytes(bytes(data))
                print(f"  {dll.name}: strings={entries} entriesSanitised={changed}"
                      f"{' (rewritten)' if changed else ''}")
                for line in report:
                    print(line)
            except Exception as exception:  # noqa: BLE001 - report and carry on
                print(f"  {dll.name}: SKIPPED ({type(exception).__name__}: {exception})")
    print(f"strheap_fix: {total_files} assembly(ies) parsed, {total_changed} mangled name(s) normalised")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
