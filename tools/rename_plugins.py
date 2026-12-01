#!/usr/bin/env python3
"""Neutralise Unity-reserved assembly identities in an AssetRipper plugin folder.

Why this exists
---------------
AssetRipper's ``ScriptExportMode.DllExportWithoutRenaming`` copies the game's ORIGINAL
managed assemblies into ``Assets/Plugins`` and keeps every ``MonoBehaviour`` reference in
the exported scenes/prefabs pointing inside them:

    m_Script: {fileID: MD4(namespace + class), guid: MD5(assembly file name), type: 3}

That is how Unity resolves scripts stored in precompiled assemblies, so it is the only
route that keeps an obfuscated, non-decompilable project alive. See
``AssetRipper.Export.UnityProjects/Scripts/ScriptHashing.cs``:

  * ``CalculateScriptFileID(namespace, className)`` - independent of the assembly name,
  * ``CalculateAssemblyGuid(assemblyFileName)``     - MD5 of the file name, i.e. the GUID
    stored in the plugin's ``.dll.meta``.

The problem is the assembly identity itself: Unity reserves ``Assembly-CSharp``,
``Assembly-CSharp-firstpass``, ``Assembly-CSharp-Editor`` and
``Assembly-CSharp-Editor-firstpass`` for the assemblies it compiles from loose scripts.
Importing a plugin with one of those identities makes the project fail with
"Multiple assemblies with equivalent identity have been imported" / "Scripts have
compiler errors" (observed in run 46687422442).

What this script does
---------------------
Replaces the byte string ``Assembly-CSharp`` with ``Assembly_CSharp`` **inside the DLL**
(assembly name, module name and every AssemblyReference), renames the file to match, and
renames the ``.dll.meta`` too - keeping the GUID untouched, so no script reference is lost.

The replacement is deliberately **length-preserving** (``-`` -> ``_``), so the .NET
metadata heaps do not shift and the file stays a valid assembly. Unity only rejects an
exact name match, so ``Assembly_CSharp`` (and ``Assembly_CSharp-firstpass``) are fine.

Usage: rename_plugins.py <plugins-directory>
"""

from __future__ import annotations

import pathlib
import sys

RESERVED = b"Assembly-CSharp"
REPLACEMENT = b"Assembly_CSharp"

assert len(RESERVED) == len(REPLACEMENT), "must be length preserving"


def rename_one(dll: pathlib.Path) -> str | None:
    """Patch one DLL in place, rename it when its own identity is reserved.

    Returns a human readable note, or None when the DLL did not mention the
    reserved name at all.
    """
    data = dll.read_bytes()
    patched = data.replace(RESERVED, REPLACEMENT)
    if patched == data:
        return None

    dll.write_bytes(patched)

    new_name = dll.name.replace(RESERVED.decode(), REPLACEMENT.decode())
    if new_name == dll.name:
        # A third-party assembly that merely *references* the game assembly.
        return f"{dll.name}: assembly reference updated in place"

    new_path = dll.with_name(new_name)
    old_meta = dll.with_name(dll.name + ".meta")
    new_meta = new_path.with_name(new_path.name + ".meta")

    if new_path.exists():
        new_path.unlink()
    dll.rename(new_path)

    if old_meta.exists():
        if new_meta.exists():
            new_meta.unlink()
        old_meta.rename(new_meta)
        return f"{new_path.name} (GUID preserved via .meta)"

    return f"{new_path.name} (WARNING: no .meta beside it, script references may break)"


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("usage: rename_plugins.py <plugins-directory>", file=sys.stderr)
        return 2

    directory = pathlib.Path(argv[1])
    if not directory.is_dir():
        print(f"rename_plugins: no directory at {directory}, nothing to do")
        return 0

    dlls = sorted(directory.glob("*.dll"))
    print(f"rename_plugins: {len(dlls)} DLL(s) in {directory}")

    renamed = 0
    failures = 0
    for dll in dlls:
        before = dll.stat().st_size
        try:
            result = rename_one(dll)
        except OSError as error:
            failures += 1
            print(f"rename_plugins: FAILED on {dll.name}: {error}", file=sys.stderr)
            continue
        if result is None:
            print(f"  keep   {dll.name}")
        else:
            renamed += 1
            print(f"  rename {dll.name} -> {result} ({before} bytes, size preserved)")

    if renamed == 0:
        print("rename_plugins: no reserved identity found (nothing to rename)")

    print("rename_plugins: remaining DLLs:", ", ".join(sorted(p.name for p in directory.glob("*.dll"))))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
