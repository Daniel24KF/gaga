#!/usr/bin/env bash
set -euo pipefail

STRICT_ANDROID="${1:-}"

echo "=== Dependency Check ==="
missing_core=0
for cmd in git bash python3; do
  if command -v "$cmd" >/dev/null 2>&1; then
    echo "[OK] $cmd: $(command -v "$cmd")"
  else
    echo "[MISSING] $cmd (required)"
    missing_core=1
  fi
done

echo ""
echo "=== Optional / Android & Unity Build Tools ==="
for cmd in java javac sdkmanager adb unity-editor; do
  if command -v "$cmd" >/dev/null 2>&1; then
    echo "[OK] $cmd: $(command -v "$cmd")"
  else
    echo "[NOT INSTALLED] $cmd"
  fi
done

if [ "$missing_core" -ne 0 ]; then
  echo "ERROR: One or more core dependencies are missing." >&2
  exit 1
fi

if [ "$STRICT_ANDROID" = "--strict-android" ]; then
  for cmd in java sdkmanager; do
    if ! command -v "$cmd" >/dev/null 2>&1; then
      echo "ERROR: Strict Android mode enabled and $cmd is missing." >&2
      exit 1
    fi
  done
fi

echo "Dependency check completed."
