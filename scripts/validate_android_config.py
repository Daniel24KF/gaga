#!/usr/bin/env python3
"""Validate Unity Android build configuration when a Unity project is present."""

from __future__ import annotations

from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent.parent


def main() -> int:
    project_version = ROOT / "ProjectSettings" / "ProjectVersion.txt"
    project_settings = ROOT / "ProjectSettings" / "ProjectSettings.asset"

    if not project_version.exists():
        print("INFO: Unity project not initialized yet (ProjectSettings/ProjectVersion.txt not found).")
        print("INFO: Skipping Unity Android configuration checks until Unity project is added.")
        return 0

    version_text = project_version.read_text(encoding="utf-8", errors="ignore")
    if "m_EditorVersion:" not in version_text:
        print("ERROR: ProjectSettings/ProjectVersion.txt is missing m_EditorVersion.", file=sys.stderr)
        return 1

    if not project_settings.exists():
        print("ERROR: ProjectSettings/ProjectSettings.asset is missing.", file=sys.stderr)
        return 1

    print("OK: Unity Android project configuration files are present.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
