#!/usr/bin/env python3
"""
verify_unity_opt.py — Post-patch regression, syntax, mechanic-safety and Android
compatibility gate for the unity-android-optimizer-swarm skill.

Checks (each returns a pass/fail with detail):
  1. Balanced braces/parens/brackets across modified .cs files (syntax sanity).
  2. No Debug.Log spam inside hot methods (Update/FixedUpdate/LateUpdate).
  3. ProjectSettings targets ARM64 + IL2CPP + 60 FPS mobile frame pacing
     (Application.targetFrameRate present in code).
  4. Every .github/workflows/*.yml parses as valid YAML.
  5. Hotspot reduction vs. a Pass-0 baseline scan (optional; --baseline/--current).

`--self-test` builds throwaway fixtures, asserts the *good* case passes and the
*detectors* catch the *bad* case, then exits 0. SkillEvolutionBot must keep this green.
"""
from __future__ import annotations

import argparse
import glob
import json
import os
import re
import sys
import tempfile

try:
    import yaml  # PyYAML
except ImportError:  # pragma: no cover
    yaml = None


# --------------------------------------------------------------------------- #
# helpers
# --------------------------------------------------------------------------- #
def _strip_strings(line: str) -> str:
    out, i, n = [], 0, len(line)
    while i < n:
        c = line[i]
        if c == '"' or c == "'" or (c == "@" and i + 1 < n and line[i + 1] == '"'):
            quote = '"' if c != "'" else "'"
            i += 2 if c == "@" else 1
            while i < n and line[i] != quote:
                if line[i] == "\\":
                    i += 2
                else:
                    i += 1
            i += 1
            continue
        out.append(c)
        i += 1
    return "".join(out)


def _strip_comments(text: str) -> str:
    out = []
    for line in text.splitlines():
        s = _strip_strings(line)
        # remove // comments (after string strip, safe enough)
        idx = s.find("//")
        if idx != -1:
            s = s[:idx]
        out.append(s)
    return "\n".join(out)


_BALANCE = {")": "(", "]": "[", "}": "{"}
_OPEN = set("([{")


def balanced(text: str) -> bool:
    text = _strip_comments(text)
    stack = []
    for ch in text:
        if ch in _OPEN:
            stack.append(ch)
        elif ch in _BALANCE:
            if not stack or stack[-1] != _BALANCE[ch]:
                return False
            stack.pop()
    return not stack


HOT_METHODS = {"Update", "FixedUpdate", "LateUpdate"}
_METHOD_RE = re.compile(
    r"^\s*(?:public|private|protected|internal|static|override|virtual|new|\s)*?"
    r"\b(?:void|IEnumerator)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\("
)


def _cs_files(repo: str) -> list[str]:
    return glob.glob(os.path.join(repo, "Assets", "**", "*.cs"), recursive=True)


# --------------------------------------------------------------------------- #
# Checks
# --------------------------------------------------------------------------- #
def check_braces(repo: str) -> tuple[bool, list[str]]:
    bad = []
    for p in _cs_files(repo):
        try:
            with open(p, "r", encoding="utf-8", errors="replace") as fh:
                text = fh.read()
        except OSError:
            continue
        if not balanced(text):
            bad.append(os.path.relpath(p, repo))
    return (len(bad) == 0, bad)


def check_debug_log_in_hot(repo: str) -> tuple[bool, list[str]]:
    hits = []
    for p in _cs_files(repo):
        depth, method, in_hot = 0, None, False
        try:
            with open(p, "r", encoding="utf-8", errors="replace") as fh:
                lines = fh.readlines()
        except OSError:
            continue
        for ln, raw in enumerate(lines, 1):
            line = _strip_strings(raw)
            m = _METHOD_RE.match(line)
            if m and depth == 1:
                method, in_hot = m.group(1), m.group(1) in HOT_METHODS
            for ch in line:
                if ch == "{":
                    depth += 1
                elif ch == "}":
                    if depth == 1:
                        method, in_hot = None, False
                    depth = max(0, depth - 1)
            if in_hot and re.search(r"Debug\.Log\s*\(", raw):
                hits.append(f"{os.path.relpath(p, repo)}:{ln}")
    return (len(hits) == 0, hits)


def check_android_settings(repo: str) -> tuple[bool, list[str]]:
    issues = []
    # ARM64 + IL2CPP in ProjectSettings.asset
    ps_path = os.path.join(repo, "ProjectSettings", "ProjectSettings.asset")
    ps = ""
    if os.path.exists(ps_path):
        with open(ps_path, "r", encoding="utf-8", errors="replace") as fh:
            ps = fh.read()
    il2cpp = ("IL2CPP" in ps) or bool(re.search(r"(?:m_)?[Ss]criptingBackend:\s*1\b", ps, re.I))
    arch = re.search(r"androidTargetArchitectures:\s*(\d+)", ps)
    arm64 = ("ARM64" in ps) or (arch is not None and (int(arch.group(1)) & 2))
    if not il2cpp:
        issues.append("ProjectSettings.asset: scriptingBackend IL2CPP not detected")
    if not arm64:
        issues.append("ProjectSettings.asset: ARM64 architecture not detected")
    # targetFrameRate present in any C#
    has_fps = any(
        "Application.targetFrameRate" in open(p, "r", encoding="utf-8", errors="replace").read()
        for p in _cs_files(repo)
    )
    if not has_fps:
        issues.append("no Application.targetFrameRate in code (mobile frame pacing)")
    return (len(issues) == 0, issues)


def check_workflows(repo: str) -> tuple[bool, list[str]]:
    if yaml is None:
        return (False, ["PyYAML not installed; YAML validation cannot run. Install PyYAML."])
    issues = []
    wf = glob.glob(os.path.join(repo, ".github", "workflows", "*.yml"))
    wf += glob.glob(os.path.join(repo, ".github", "workflows", "*.yaml"))
    for p in wf:
        try:
            with open(p, "r", encoding="utf-8", errors="replace") as fh:
                yaml.safe_load(fh)
        except yaml.YAMLError as exc:
            issues.append(f"{os.path.relpath(p, repo)}: invalid YAML ({exc})")
    return (len(issues) == 0, issues)


def check_hotspot_reduction(baseline: str, current: str) -> tuple[bool, list[str]]:
    if not baseline or not current:
        return (True, ["baseline/current not provided; skipping reduction gate"])
    try:
        with open(baseline, "r", encoding="utf-8") as fh:
            b = json.load(fh)
        with open(current, "r", encoding="utf-8") as fh:
            c = json.load(fh)
    except OSError as exc:
        return (False, [f"could not read baseline/current: {exc}"])
    b_sev = b.get("summary", {}).get("by_severity", {})
    c_sev = c.get("summary", {}).get("by_severity", {})
    b_ch = b_sev.get("CRITICAL", 0) + b_sev.get("HIGH", 0)
    c_ch = c_sev.get("CRITICAL", 0) + c_sev.get("HIGH", 0)
    b_total = b.get("summary", {}).get("total", 0)
    c_total = c.get("summary", {}).get("total", 0)
    notes = [f"baseline HIGH+CRITICAL={b_ch} -> current {c_ch}",
             f"baseline total={b_total} -> current {c_total}"]
    ok = (c_ch <= b_ch) and (c_total < b_total)
    return (ok, notes)


def run_all(repo: str, baseline: str, current: str) -> dict:
    results = {}
    ok, detail = check_braces(repo)
    results["braces"] = {"pass": ok, "detail": detail}
    ok, detail = check_debug_log_in_hot(repo)
    results["debug_log_hot"] = {"pass": ok, "detail": detail}
    ok, detail = check_android_settings(repo)
    results["android_settings"] = {"pass": ok, "detail": detail}
    ok, detail = check_workflows(repo)
    results["workflow_yaml"] = {"pass": ok, "detail": detail}
    ok, detail = check_hotspot_reduction(baseline, current)
    results["hotspot_reduction"] = {"pass": ok, "detail": detail}
    return results


# --------------------------------------------------------------------------- #
# Self-test
# --------------------------------------------------------------------------- #
def _self_test() -> int:
    fails = []
    tmp = tempfile.mkdtemp(prefix="verify_selftest_")

    # ---- GOOD repo (expect all checks pass) ----
    good = os.path.join(tmp, "good")
    os.makedirs(os.path.join(good, "Assets", "Scripts"))
    os.makedirs(os.path.join(good, "ProjectSettings"))
    os.makedirs(os.path.join(good, ".github", "workflows"))

    good_cs = '''using UnityEngine;
public class Player : MonoBehaviour {
    public Camera cam;
    void Awake() { cam = Camera.main; Application.targetFrameRate = 60;
        Screen.sleepTimeout = SleepTimeout.NeverSleep; }
    void Update() {
        // no allocations, no debug spam
        transform.position += Vector3.forward * Time.deltaTime;
    }
}'''
    with open(os.path.join(good, "Assets", "Scripts", "Player.cs"), "w") as fh:
        fh.write(good_cs)

    good_ps = ("PlayerSettings:\n  m_ScriptingBackend: 1 # IL2CPP\n"
               "  androidTargetArchitectures: 3 # ARM64\n")
    with open(os.path.join(good, "ProjectSettings", "ProjectSettings.asset"), "w") as fh:
        fh.write(good_ps)

    good_wf = ("name: build-android\non: [push]\njobs:\n  build:\n"
               "    runs-on: ubuntu-latest\n    steps:\n"
               "      - uses: actions/checkout@v4\n")
    with open(os.path.join(good, ".github", "workflows", "build-android.yml"), "w") as fh:
        fh.write(good_wf)

    r_good = run_all(good, None, None)
    for name, res in r_good.items():
        if not res["pass"]:
            fails.append(f"GOOD case failed check '{name}': {res['detail']}")

    # ---- BAD repo (expect detectors to CATCH it) ----
    bad = os.path.join(tmp, "bad")
    os.makedirs(os.path.join(bad, "Assets", "Scripts"))
    os.makedirs(os.path.join(bad, "ProjectSettings"))
    os.makedirs(os.path.join(bad, ".github", "workflows"))

    bad_cs = '''using UnityEngine;
public class Bad : MonoBehaviour {
    void Update() {
        var go = GameObject.Find("x"); // alloc + find
        var list = new System.Collections.Generic.List<int>();
        Debug.Log("hot"); // spam in hot loop
    }
'''  # intentionally missing the final closing brace -> unbalanced
    with open(os.path.join(bad, "Assets", "Scripts", "Bad.cs"), "w") as fh:
        fh.write(bad_cs)

    bad_ps = "PlayerSettings:\n  m_ScriptingBackend: 0\n"  # no IL2CPP/ARM64, no fps
    with open(os.path.join(bad, "ProjectSettings", "ProjectSettings.asset"), "w") as fh:
        fh.write(bad_ps)

    # tab-indented line -> invalid YAML (PyYAML forbids tabs)
    bad_wf = "name: build\njobs:\n\tbuild:\n  runs-on: ubuntu-latest\n"
    with open(os.path.join(bad, ".github", "workflows", "build-android.yml"), "w") as fh:
        fh.write(bad_wf)

    r_bad = run_all(bad, None, None)
    # Expect: braces FAIL, debug_log_hot FAIL, android_settings FAIL, workflow FAIL
    expected_fail = {"braces", "debug_log_hot", "android_settings", "workflow_yaml"}
    for name in expected_fail:
        if r_bad[name]["pass"]:
            fails.append(f"BAD case did NOT catch issue in '{name}'")

    # ---- reduction gate logic (uses temp JSON files, as the CLI does) ----
    base = {"summary": {"total": 10, "by_severity": {"CRITICAL": 2, "HIGH": 3, "MEDIUM": 5}}}
    cur_good = {"summary": {"total": 4, "by_severity": {"CRITICAL": 0, "HIGH": 1, "MEDIUM": 3}}}
    cur_bad = {"summary": {"total": 15, "by_severity": {"CRITICAL": 4, "HIGH": 5, "MEDIUM": 6}}}
    b_path, g_path, d_path = os.path.join(tmp, "base.json"), os.path.join(tmp, "good.json"), os.path.join(tmp, "bad.json")
    for p, obj in ((b_path, base), (g_path, cur_good), (d_path, cur_bad)):
        with open(p, "w") as fh:
            json.dump(obj, fh)
    bb, _ = check_hotspot_reduction(b_path, g_path)
    if not bb:
        fails.append("reduction gate rejected a genuine improvement")
    rb, _ = check_hotspot_reduction(b_path, d_path)
    if rb:
        fails.append("reduction gate accepted a non-improvement")

    # cleanup
    import shutil
    shutil.rmtree(tmp, ignore_errors=True)

    if fails:
        print("SELF-TEST: FAIL")
        for f in fails:
            print("  - " + f)
        return 1
    print("SELF-TEST: PASS  (good case passes; detectors catch bad case; reduction gate correct)")
    return 0


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Unity optimization verification gate.")
    ap.add_argument("--repo", default=".", help="Unity repository root.")
    ap.add_argument("--baseline", default=None, help="Pass-0 scan JSON for reduction gate.")
    ap.add_argument("--current", default=None, help="Current scan JSON for reduction gate.")
    ap.add_argument("--self-test", action="store_true", help="Run built-in self-test.")
    ap.add_argument("--json", default=None, help="Write results JSON here.")
    args = ap.parse_args(argv)

    if args.self_test:
        return _self_test()

    if not os.path.isdir(args.repo):
        print(f"[error] repo not found: {args.repo}", file=sys.stderr)
        return 2

    results = run_all(args.repo, args.baseline, args.current)
    overall = all(r["pass"] for r in results.values())
    print(f"verify_unity_opt: {'ALL PASS' if overall else 'FAILURES PRESENT'}")
    for name, res in results.items():
        status = "PASS" if res["pass"] else "FAIL"
        print(f"  [{status}] {name}: {res['detail']}")
    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"overall": overall, "results": results}, fh, indent=2)
    return 0 if overall else 1


if __name__ == "__main__":
    raise SystemExit(main())
