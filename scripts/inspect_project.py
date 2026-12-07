#!/usr/bin/env python3
"""Inspect repository structure and detect Unity / Android port readiness."""

from __future__ import annotations

import json
import os
from pathlib import Path
import sys

FORBIDDEN_EXTENSIONS = {".exe", ".msi", ".apk", ".aab", ".rar", ".7z"}
ROOT = Path(__file__).resolve().parent.parent


def inspect() -> dict:
    workflows_dir = ROOT / ".github" / "workflows"
    scripts_dir = ROOT / "scripts"
    project_version_file = ROOT / "ProjectSettings" / "ProjectVersion.txt"

    workflows = sorted(
        p.name for p in workflows_dir.glob("*.y*ml")
    ) if workflows_dir.exists() else []

    sh_scripts = sorted(
        str(p.relative_to(ROOT)) for p in scripts_dir.glob("*.sh")
    ) if scripts_dir.exists() else []

    py_scripts = sorted(
        str(p.relative_to(ROOT)) for p in scripts_dir.glob("*.py")
    ) if scripts_dir.exists() else []

    forbidden_files: list[str] = []
    for dirpath, dirnames, filenames in os.walk(ROOT):
        dirnames[:] = [d for d in dirnames if d not in {".git", "Library", "Temp", "__pycache__"}]
        for fname in filenames:
            ext = Path(fname).suffix.lower()
            if ext in FORBIDDEN_EXTENSIONS:
                rel = str((Path(dirpath) / fname).relative_to(ROOT))
                forbidden_files.append(rel)

    unity_version = None
    if project_version_file.exists():
        for line in project_version_file.read_text(encoding="utf-8", errors="ignore").splitlines():
            if line.startswith("m_EditorVersion:"):
                unity_version = line.split(":", 1)[1].strip()
                break

    return {
        "repository_root": str(ROOT),
        "workflows": workflows,
        "bash_scripts": sh_scripts,
        "python_scripts": py_scripts,
        "unity_project_present": project_version_file.exists(),
        "unity_version": unity_version,
        "assets_dir_present": (ROOT / "Assets").is_dir(),
        "packages_manifest_present": (ROOT / "Packages" / "manifest.json").is_file(),
        "forbidden_files_detected": forbidden_files,
    }


def main() -> int:
    report = inspect()
    print(json.dumps(report, indent=2))
    if report["forbidden_files_detected"]:
        print(
            "ERROR: Forbidden binary/archive files detected in repository:",
            report["forbidden_files_detected"],
            file=sys.stderr,
        )
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
