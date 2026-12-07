#!/usr/bin/env python3
"""
scan_unity_project.py — Extensible multi-bot static profiler, mechanic detector
and GitHub Actions workflow inspector for Unity Android projects.

Part of the `unity-android-optimizer-swarm` skill. It statically inspects a Unity
repository (Assets/, ProjectSettings/, Packages/, .github/workflows/) and emits a
structured JSON + Markdown report. Every finding is tagged with one of the 6
specialist bots:

    [CpuScriptBot] [GcMemoryBot] [GpuRenderBot] [PhysicsThreadBot]
    [BugHunterBot] [GitHubCiBot]

plus a severity (CRITICAL/HIGH/MEDIUM/LOW) and an exact file:line.

The rule engine is a clean plugin table. SkillEvolutionBot appends
game-specific rules via `scripts/game_specific_rules.py` (EXTRA_RULES).
"""
from __future__ import annotations

import argparse
import glob
import json
import os
import re
import sys
from dataclasses import dataclass, field, asdict
from typing import Optional

# --------------------------------------------------------------------------- #
# Models
# --------------------------------------------------------------------------- #
BOTS = [
    "CpuScriptBot",
    "GcMemoryBot",
    "GpuRenderBot",
    "PhysicsThreadBot",
    "BugHunterBot",
    "GitHubCiBot",
]
SEVERITY_ORDER = {"CRITICAL": 0, "HIGH": 1, "MEDIUM": 2, "LOW": 3, "INFO": 4}


@dataclass
class Finding:
    bot: str
    rule_id: str
    severity: str
    file: str
    line: int
    message: str
    fix_hint: str = ""

    def to_dict(self) -> dict:
        return asdict(self)


@dataclass
class RuleSpec:
    id: str
    bot: str
    title: str
    severity: str
    scope: str            # cs | projectsettings | workflow | manifest | any
    match: str            # regex pattern
    in_hot_method: bool = False
    message: str = ""
    fix_hint: str = ""


# --------------------------------------------------------------------------- #
# Hot-method tracking for C# files
# --------------------------------------------------------------------------- #
HOT_METHODS = {"Update", "FixedUpdate", "LateUpdate"}
_METHOD_RE = re.compile(
    r"^\s*(?:public|private|protected|internal|static|override|virtual|new|\s)*?"
    r"\b(?:void|IEnumerator)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\("
)


def _strip_strings(line: str) -> str:
    """Crude string/char literal stripper so brace counting ignores literals."""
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
            i += 1  # closing quote
            continue
        out.append(c)
        i += 1
    return "".join(out)


def iter_cs_lines(path: str):
    """Yield (line_no, raw_line, in_hot, method_name, brace_depth)."""
    depth = 0
    method = None
    in_hot = False
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as fh:
            for ln, raw in enumerate(fh, 1):
                line = _strip_strings(raw)
                # detect top-level method definitions (depth 1 == inside class)
                m = _METHOD_RE.match(line)
                if m and depth == 1:
                    method = m.group(1)
                    in_hot = method in HOT_METHODS
                # brace accounting on the stripped line
                for ch in line:
                    if ch == "{":
                        depth += 1
                    elif ch == "}":
                        if depth == 1:
                            method, in_hot = None, False
                        depth = max(0, depth - 1)
                yield ln, raw.rstrip("\n"), in_hot, method or "", depth
    except OSError:
        return


# --------------------------------------------------------------------------- #
# Environment detection
# --------------------------------------------------------------------------- #
def _read(path: str) -> Optional[str]:
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as fh:
            return fh.read()
    except OSError:
        return None


def detect_environment(repo: str) -> dict:
    env = {
        "render_pipeline": "Built-in (unknown)",
        "input_system": "legacy (unknown)",
        "packages": [],
        "mechanics": [],
        "unity_version": None,
        "android_backend": "unknown",
    }

    manifest = _read(os.path.join(repo, "Packages", "manifest.json")) or ""
    deps = set(re.findall(r'"(com\.unity\.[a-z0-9.\-]+|com\.exitgames\.[\w.\-]+|'
                         r'mirror-netcode|com\.cantybits\.[\w.\-]+|spine-unity)"', manifest))
    pkgs = []
    if "com.unity.render-pipelines.universal" in deps:
        env["render_pipeline"] = "URP"
    elif "com.unity.render-pipelines.high-definition" in deps:
        env["render_pipeline"] = "HDRP"
    elif manifest:
        env["render_pipeline"] = "Built-in (package evidence only)"
    for d in sorted(deps):
        pkgs.append(d)
    env["packages"] = pkgs

    # input system via code usage if package detection is weak
    cs_blob = _read_all_cs(repo)
    if "com.unity.inputsystem" in deps or "UnityEngine.InputSystem" in cs_blob:
        env["input_system"] = "InputSystem"
    elif "UnityEngine.Input" in cs_blob:
        env["input_system"] = "legacy"

    # Unity version from ProjectVersion.txt
    pv = _read(os.path.join(repo, "ProjectSettings", "ProjectVersion.txt")) or ""
    m = re.search(r"m_EditorVersion:\s*([0-9a-zA-Z.]+)", pv)
    env["unity_version"] = m.group(1) if m else None

    # Android scripting backend / arch (accepts both literal strings and Unity enum values)
    ps = _read(os.path.join(repo, "ProjectSettings", "ProjectSettings.asset")) or ""
    il2cpp = bool(re.search(r"IL2CPP", ps, re.I)) or bool(re.search(r"(?:m_)?[Ss]criptingBackend:\s*1\b", ps))
    arch = re.search(r"androidTargetArchitectures:\s*(\d+)", ps)
    arm64 = ("ARM64" in ps) or (arch is not None and (int(arch.group(1)) & 2))
    backend_match = re.search(r"(?:m_)?[Ss]criptingBackend:\s*(\d+)\b", ps)
    if il2cpp:
        env["android_backend"] = "IL2CPP" + ("+ARM64" if arm64 else "")
    elif backend_match and backend_match.group(1) == "0":
        env["android_backend"] = "Mono" + ("+ARM64" if arm64 else "")

    # ---- Mechanic detection (regex over C# source) ----
    MECH_PATTERNS = {
        "bullet-hell": [r"FireRate", r"BulletPool", r"SpawnBullet", r"maxBullets"],
        "wave-spawner": [r"WaveSpawner", r"SpawnWave", r"EnemySpawner", r"WaveManager"],
        "procedural-gen": [r"Procedural", r"GenerateChunk", r"Noise\.|Simplex", r"ChunkManager"],
        "open-world-stream": [r"SceneManager\.LoadSceneAsync", r"Addressables\.Load", r"Streaming"],
        "ai-target-search": [r"FindNearestEnemy", r"OverlapSphere", r"TargetSearch", r"AcquireTarget"],
        "inventory-grid": [r"Inventory", r"GridCell", r"Slot\[", r"InventorySlot"],
        "navmesh-ai": [r"NavMeshAgent", r"NavMesh\.CalculatePath", r"agent\.SetDestination"],
        "dots-ecs": [r"SystemBase", r"IJobEntity", r"EntityManager"],
    }
    found_mech = []
    for mech, pats in MECH_PATTERNS.items():
        if any(re.search(p, cs_blob) for p in pats):
            found_mech.append(mech)
    env["mechanics"] = found_mech
    return env


def _read_all_cs(repo: str) -> str:
    parts = []
    for p in glob.glob(os.path.join(repo, "Assets", "**", "*.cs"), recursive=True):
        c = _read(p)
        if c:
            parts.append(c)
    return "\n".join(parts)


# --------------------------------------------------------------------------- #
# Core rule table (SkillEvolutionBot may extend via game_specific_rules.py)
# --------------------------------------------------------------------------- #
CORE_RULES: list[RuleSpec] = [
    # ---------------- CpuScriptBot ----------------
    RuleSpec("CPU-GETCOMPONENT", "CpuScriptBot", "Per-frame GetComponent", "CRITICAL",
             "cs", r"\bGetComponent<", True,
             "GetComponent<T>() in a hot loop allocates/looks up every frame. Cache it in Awake/Start.",
             "Cache the component reference once (see CachedMonoBehaviour in unity_mobile_patterns.md)."),
    RuleSpec("CPU-FIND", "CpuScriptBot", "GameObject.Find in hot loop", "CRITICAL",
             "cs", r"GameObject\.(Find|FindWithTag|FindGameObjectWithTag|FindObjectOfType)", True,
             "Find* in Update traverses the hierarchy every frame. Cache a reference or use a registry.",
             "Cache the target via a serialized field or a ServiceLocator."),
    RuleSpec("CPU-CAMERAMAIN", "CpuScriptBot", "Camera.main cache miss", "HIGH",
             "cs", r"Camera\.main", True,
             "Camera.main does a FindObjectOfType internally each access. Cache it.",
             "Cache mainCamera in Awake()."),
    RuleSpec("CPU-LINQ", "CpuScriptBot", "LINQ allocation in hot loop", "HIGH",
             "cs", r"\.(Where|Select|ToList|FirstOrDefault|OrderBy|GroupBy)\s*\(", True,
             "LINQ allocates enumerators/arrays in hot paths, causing GC spikes.",
             "Replace with manual loops or cached Lists."),
    RuleSpec("CPU-STRINGCONCAT", "CpuScriptBot", "Per-frame string concat in UI", "MEDIUM",
             "cs", r"(text|Text|tmpText|label)\s*(\+|=)\s*.*\+", True,
             "String concatenation allocates in per-frame UI updates.",
             "Use string.Format / StringBuilder / TMP text caching."),
    RuleSpec("CPU-INSTANTIATE", "CpuScriptBot", "Unpooled Instantiate in hot path", "HIGH",
             "cs", r"\bInstantiate\s*<", True,
             "Instantiate/Destroy in hot loops thrashes GC and the allocator.",
             "Use ObjectPool<T> from unity_mobile_patterns.md."),
    RuleSpec("CPU-DESTROY", "CpuScriptBot", "Destroy in hot path", "MEDIUM",
             "cs", r"\bDestroy\s*\(", True,
             "Destroy() in hot loops fragments memory; prefer pooling + SetActive(false).",
             "Return the object to a pool instead of Destroy."),
    RuleSpec("CPU-MECHLOOP", "CpuScriptBot", "Mechanic-specific heavy hot loop", "HIGH",
             "cs", r"(for|foreach)\s*\(.*\)\s*\{[^}]*(Find|Distance|OverlapSphere|agent|Target)", True,
             "Heavy per-frame mechanic loop (AI search / spawn / grid scan). Offload or throttle.",
             "Cache results, throttle with a timer, or move to Jobs/async."),

    # ---------------- GcMemoryBot ----------------
    RuleSpec("GC-WAITFORSECONDS", "GcMemoryBot", "Uncached WaitForSeconds", "HIGH",
             "cs", r"new\s+WaitForSeconds", False,
             "new WaitForSeconds allocates a yield instruction each call. Use a cached instance.",
             "Use YieldCache.WaitForSeconds(x) from unity_mobile_patterns.md."),
    RuleSpec("GC-RAYCAST-ALLOC", "GcMemoryBot", "Allocating physics query", "MEDIUM",
             "cs", r"Physics\.(Raycast|SphereCast|OverlapSphere|BoxCast)\s*\(", False,
             "Allocating physics APIs create arrays/results each call.",
             "Use RaycastNonAlloc / OverlapSphereNonAlloc with a pre-sized buffer."),
    RuleSpec("GC-LIST-NO-CAP", "GcMemoryBot", "List/Dictionary without capacity", "MEDIUM",
             "cs", r"new\s+(List<[^>]+>|Dictionary<[^>]+>|HashSet<[^>]+>)\s*\(\s*\)", False,
             "Collection created without capacity resizes (copies) as it grows.",
             "new List<T>(expectedCount) to pre-size."),
    RuleSpec("GC-STRINGBUILDER", "GcMemoryBot", "StringBuilder without capacity", "MEDIUM",
             "cs", r"new\s+StringBuilder\s*\(\s*\)", False,
             "new StringBuilder() with no capacity allocates and resizes as it grows.",
             "Use new StringBuilder(capacity) or pool one instance."),
    RuleSpec("GC-RESOURCES", "GcMemoryBot", "Resources.Load without UnloadUnusedAssets", "LOW",
             "cs", r"Resources\.(Load|LoadAsync)", False,
             "Resources.Load keeps assets resident; pair with Resources.UnloadUnusedAssets().",
             "Call Resources.UnloadUnusedAssets() on scene transitions."),
    # GC-ONDESTROY-LEAK handled by function rule (absence of symmetric -= / OnDestroy).

    # ---------------- GpuRenderBot ----------------
    RuleSpec("GPU-CANVAS-REBUILD", "GpuRenderBot", "ForceUpdateCanvases in code", "HIGH",
             "cs", r"Canvas\.ForceUpdateCanvases|CanvasGroup\.|GetComponent<Canvas>", False,
             "Forcing canvas rebuilds / mixing static HUD with dynamic canvases causes rebuild storms.",
             "Split static HUD canvases from per-frame canvases (see unity_mobile_patterns.md)."),
    RuleSpec("GPU-NEW-MATERIAL", "GpuRenderBot", "new Material in hot path", "MEDIUM",
             "cs", r"new\s+Material\s*\(", True,
             "Creating materials at runtime breaks batching; cache and share.",
             "Instantiate shared material once, or use MaterialPropertyBlock."),
    # GPU-SHADOWS / GPU-SRP-BATCHER handled by function rules (value-aware).

    # ---------------- PhysicsThreadBot ----------------
    # PHYS-FIXED-STEP handled by function rules (value-aware).
    RuleSpec("PHYS-NAVMESH", "PhysicsThreadBot", "NavMeshAgent present (tune update)", "MEDIUM",
             "cs", r"NavMeshAgent|agent\.SetDestination", False,
             "NavMesh agents update pathing on the main thread by default.",
             "Throttle agent.updateFrequency / offload path requests."),
    RuleSpec("PHYS-RIGIDBODY", "PhysicsThreadBot", "Rigidbody without sleep tuning", "LOW",
             "cs", r"\bRigidbody\b", False,
             "Ensure Rigidbody sleep thresholds allow inactive bodies to sleep.",
             "Tune sleepThreshold / use interpolation only where needed."),

    # ---------------- BugHunterBot ----------------
    RuleSpec("BUG-NULL-DEREF", "BugHunterBot", "Possible null dereference", "HIGH",
             "cs", r"GetComponent<[^>]+>\(\)\.[A-Za-z]", False,
             "GetComponent result used immediately without a null check can throw at runtime.",
             "Null-check or cache the reference in Awake/Start."),
    RuleSpec("BUG-FIND-AWAKE", "BugHunterBot", "FindObjectOfType in Awake (race risk)", "MEDIUM",
             "cs", r"(void\s+Awake[^}]*FindObjectOfType|FindObjectOfType[^}]*void\s+Awake)", False,
             "FindObjectOfType in Awake races with other Awake ordering.",
             "Use Start or an explicit init order / ServiceLocator."),
    RuleSpec("BUG-ASYNC-HANG", "BugHunterBot", "Async scene load may hang", "LOW",
             "cs", r"LoadSceneAsync", False,
             "AsyncOperation must be awaited/handled or allowSceneActivation managed.",
             "Track the AsyncOperation and advance it explicitly."),
    # BUG-NO-FRAMERATE handled by function rule (absence detection).
    # BUG-NO-SLEEPTIMEOUT handled by function rule (absence detection).
    RuleSpec("BUG-MANIFEST-EXPORTED", "BugHunterBot", "Manifest may lack android:exported", "MEDIUM",
             "manifest", r"<activity", False,
             "On Android 12+ every <activity>/<receiver>/<service> needs android:exported.",
             "Add android:exported=\"true|false\" to each component (see game_specific_notes.md)."),

    # ---------------- GitHubCiBot ----------------
    # CI-WORKFLOW-MISSING / CI-NO-ARTIFACT / CI-NO-SDK handled by function rules
    # (they express absence of required workflow features).
]


def load_extra_rules(path: Optional[str]) -> list[RuleSpec]:
    rules: list[RuleSpec] = []
    candidates = []
    if path:
        candidates.append(path)
    # auto-load from the script's own folder
    here = os.path.dirname(os.path.abspath(__file__))
    candidates.append(os.path.join(here, "game_specific_rules.py"))
    for c in candidates:
        if not os.path.exists(c):
            continue
        ns: dict = {}
        try:
            with open(c, "r", encoding="utf-8") as fh:
                exec(compile(fh.read(), c, "exec"), ns)  # noqa: S102 - trusted skill file
        except Exception as exc:  # pragma: no cover - defensive
            print(f"[warn] could not load extra rules {c}: {exc}", file=sys.stderr)
            continue
        for spec in ns.get("EXTRA_RULES", []) or []:
            try:
                rules.append(RuleSpec(**spec))
            except TypeError as exc:
                print(f"[warn] bad rule in {c}: {exc}", file=sys.stderr)
    return rules


# --------------------------------------------------------------------------- #
# Scanning engine
# --------------------------------------------------------------------------- #
CS_RE = re.compile(r"\.cs$")
YML_RE = re.compile(r"\.ya?ml$")
ASSET_RE = re.compile(r"\.asset$")
MANIFEST_RE = re.compile(r"AndroidManifest\.xml$")


def _match_scope(scope: str, path: str) -> bool:
    base = os.path.basename(path)
    low = path.lower()
    if scope == "any":
        return True
    if scope == "cs":
        return bool(CS_RE.search(base))
    if scope == "workflow":
        return ".github/workflows" in low and bool(YML_RE.search(base))
    if scope == "projectsettings":
        return base in (
            "ProjectSettings.asset", "QualitySettings.asset", "GraphicsSettings.asset",
            "TimeManager.asset", "PhysicsManager.asset",
        ) or ("projectsettings" in low and bool(ASSET_RE.search(base)))
    if scope == "manifest":
        return bool(MANIFEST_RE.search(base)) or base == "AndroidAppManifest.xml"
    return False


# --------------------------------------------------------------------------- #
# Value-aware function rules (things regex-on-presence cannot express)
# --------------------------------------------------------------------------- #
def _cs_contains(repo: str, needle: str) -> bool:
    for p in glob.glob(os.path.join(repo, "Assets", "**", "*.cs"), recursive=True):
        if needle in (_read(p) or ""):
            return True
    return False


def _cs_files_list(repo: str) -> list[str]:
    return glob.glob(os.path.join(repo, "Assets", "**", "*.cs"), recursive=True)


def _apply_function_rules(repo: str, env: dict) -> list[Finding]:
    out: list[Finding] = []
    ps = _read(os.path.join(repo, "ProjectSettings", "ProjectSettings.asset")) or ""
    qs = _read(os.path.join(repo, "ProjectSettings", "QualitySettings.asset")) or ""
    tm = _read(os.path.join(repo, "ProjectSettings", "TimeManager.asset")) or ""
    ph = _read(os.path.join(repo, "ProjectSettings", "PhysicsManager.asset")) or ""

    # BUG-ARM64: IL2CPP + ARM64 required for Play Store
    if "IL2CPP" not in env["android_backend"] or "ARM64" not in env["android_backend"]:
        out.append(Finding("BugHunterBot", "BUG-ARM64", "HIGH",
                           "ProjectSettings/ProjectSettings.asset", 0,
                           "Android backend must be IL2CPP + ARM64 (16 KB page-aligned) for Play Store.",
                           "Set scriptingBackend=IL2CPP, Target Architectures=ARM64."))

    # GC-ONDESTROY-LEAK: event subscription without symmetric -= / OnDestroy
    for p in _cs_files_list(repo):
        txt = _read(p) or ""
        if not re.search(r"\+=\s*\w+", txt):
            continue
        has_on_destroy = bool(re.search(r"void\s+OnDestroy\s*\(", txt))
        has_unsub = "+=" in txt and "-=" in txt
        if not has_on_destroy or not has_unsub:
            rel = os.path.relpath(p, repo)
            out.append(Finding("GcMemoryBot", "GC-ONDESTROY-LEAK", "MEDIUM", rel, 0,
                               "Event subscription without symmetric -= in OnDestroy; risk of leak.",
                               "Add void OnDestroy(){ handler -= OnEvent; }."))

    # BUG-NO-FRAMERATE: explicit frame pacing
    if not _cs_contains(repo, "Application.targetFrameRate"):
        out.append(Finding("BugHunterBot", "BUG-NO-FRAMERATE", "HIGH",
                           "Assets/**/*.cs", 0,
                           "No Application.targetFrameRate in code; mobile frame pacing uncapped.",
                           "Set Application.targetFrameRate = 60 in MobileBootstrap.cs."))

    # GPU-SRP-BATCHER: only meaningful for URP/HDRP
    if env["render_pipeline"] in ("URP", "HDRP"):
        if "m_SRPBatcher: 1" not in qs and "m_SRPBatcher: 1" not in ps:
            out.append(Finding("GpuRenderBot", "GPU-SRP-BATCHER", "HIGH",
                               "ProjectSettings/QualitySettings.asset", 0,
                               "SRP Batcher disabled; higher draw-call overhead on URP/HDRP.",
                               "Set m_SRPBatcher: 1 in QualitySettings.asset."))

    # GPU-SHADOWS: excessive shadow distance (>= 1000)
    m = re.search(r"m_ShadowDistance:\s*([0-9.]+)", qs + ps)
    if m and float(m.group(1)) >= 1000:
        out.append(Finding("GpuRenderBot", "GPU-SHADOWS", "MEDIUM",
                           "ProjectSettings/QualitySettings.asset", 0,
                           f"Large shadow distance ({m.group(1)}) forces many objects into shadow pass.",
                           "Reduce shadow distance / cascades for mobile (e.g. 120)."))

    # PHYS-FIXED-STEP: extreme fixed timestep (mobile-friendly ~0.02)
    m = re.search(r"m_FixedTimestep:\s*([0-9.]+)", tm)
    if m:
        v = float(m.group(1))
        if v < 0.01 or v > 0.04:
            out.append(Finding("PhysicsThreadBot", "PHYS-FIXED-STEP", "MEDIUM",
                               "ProjectSettings/TimeManager.asset", 0,
                               f"Fixed timestep {v}s is outside the mobile-friendly 0.01–0.04 range.",
                               "Tune m_FixedTimestep (e.g. 0.02) and use interpolation."))

    # BUG-NO-SLEEPTIMEOUT: absence across all C#
    if not _cs_contains(repo, "Screen.sleepTimeout"):
        out.append(Finding("BugHunterBot", "BUG-NO-SLEEPTIMEOUT", "MEDIUM",
                           "Assets/**/*.cs", 0,
                           "No Screen.sleepTimeout in code; screen may dim/sleep during play.",
                           "Set Screen.sleepTimeout = SleepTimeout.NeverSleep."))

    # GitHub Actions CI absence checks (per android workflow)
    wf_dir = os.path.join(repo, ".github", "workflows")
    android_wfs = []
    if os.path.isdir(wf_dir):
        for f in sorted(os.listdir(wf_dir)):
            if f.endswith((".yml", ".yaml")):
                txt = _read(os.path.join(wf_dir, f)) or ""
                if re.search(r"buildTarget:\s*Android|targetPlatform:\s*Android"
                             r"|-Android|androidBuild|\.apk", txt):
                    android_wfs.append((f, txt))

    if not android_wfs:
        out.append(Finding("GitHubCiBot", "CI-WORKFLOW-MISSING", "CRITICAL",
                           ".github/workflows/", 0,
                           "No GitHub Actions workflow that builds an Android .apk was found.",
                           "Add .github/workflows/build-android.yml using game-ci/unity-builder."))
    else:
        for fname, txt in android_wfs:
            rel = os.path.join(".github", "workflows", fname)
            if not re.search(r"upload-artifact|\.apk", txt):
                out.append(Finding("GitHubCiBot", "CI-NO-ARTIFACT", "MEDIUM", rel, 0,
                                   "Android workflow builds but does not publish the .apk artifact.",
                                   "Add actions/upload-artifact for the built .apk."))
            if not re.search(r"actions/setup-java|android.*sdk|ANDROID_HOME", txt, re.I):
                out.append(Finding("GitHubCiBot", "CI-NO-SDK", "MEDIUM", rel, 0,
                                   "Android build may fail without JDK/SDK available to the runner.",
                                   "Add actions/setup-java + ANDROID_HOME or use a Unity Android image."))
    return out


def scan(repo: str, extra_rules: Optional[list[RuleSpec]] = None) -> dict:
    rules = CORE_RULES + (extra_rules or [])
    findings: list[Finding] = []
    seen = set()  # dedupe identical hits

    compiled = []
    for r in rules:
        try:
            compiled.append((r, re.compile(r.match)))
        except re.error as exc:
            print(f"[warn] bad regex for {r.id}: {exc}", file=sys.stderr)

    # gather candidate files
    candidates: list[str] = []
    for dp, _, fs in os.walk(repo):
        for f in fs:
            p = os.path.join(dp, f)
            if _match_scope("cs", p) or _match_scope("workflow", p) or \
               _match_scope("projectsettings", p) or _match_scope("manifest", p):
                candidates.append(p)

    for path in candidates:
        rel = os.path.relpath(path, repo)
        scopes_here = {r.scope for r, _ in compiled if _match_scope(r.scope, path)}
        if not scopes_here:
            continue
        applied = [(r, rx) for r, rx in compiled if _match_scope(r.scope, path)]

        # Read once; line-iterate when needed.
        if path.endswith(".cs"):
            for ln, _raw, in_hot, _method, _depth in iter_cs_lines(path):
                for r, rx in applied:
                    if r.in_hot_method and not in_hot:
                        continue
                    if rx.search(_raw):
                        key = (r.id, rel, ln)
                        if key in seen:
                            continue
                        seen.add(key)
                        findings.append(Finding(
                            r.bot, r.id, r.severity, rel, ln,
                            r.message or r.title, r.fix_hint))
        else:
            text = _read(path) or ""
            for i, line in enumerate(text.splitlines(), 1):
                for r, rx in applied:
                    if r.in_hot_method:
                        continue  # settings/manifest rules are file-global
                    if rx.search(line):
                        key = (r.id, rel, i)
                        if key in seen:
                            continue
                        seen.add(key)
                        findings.append(Finding(
                            r.bot, r.id, r.severity, rel, i,
                            r.message or r.title, r.fix_hint))

    # value-aware function rules (config absence / out-of-range settings)
    env = detect_environment(repo)
    for f in _apply_function_rules(repo, env):
        findings.append(f)

    findings.sort(key=lambda f: (SEVERITY_ORDER.get(f.severity, 9), f.bot, f.file, f.line))
    by_bot: dict[str, list[dict]] = {b: [] for b in BOTS}
    for f in findings:
        by_bot.setdefault(f.bot, []).append(f.to_dict())

    env = detect_environment(repo)
    return {
        "repository": os.path.abspath(repo),
        "environment": env,
        "summary": {
            "total": len(findings),
            "by_severity": _count_by(findings, "severity"),
            "by_bot": {b: len(v) for b, v in by_bot.items()},
        },
        "findings": by_bot,
        "all_findings": [f.to_dict() for f in findings],
    }


def _count_by(findings: list[Finding], attr: str) -> dict:
    out: dict[str, int] = {}
    for f in findings:
        out[getattr(f, attr)] = out.get(getattr(f, attr), 0) + 1
    return out


# --------------------------------------------------------------------------- #
# Report writers
# --------------------------------------------------------------------------- #
def write_markdown(report: dict, path: str) -> None:
    env = report["environment"]
    lines = ["# Unity Android Optimizer — Scan Report", ""]
    lines.append("## Detected Environment")
    lines.append(f"- Render pipeline: **{env['render_pipeline']}**")
    lines.append(f"- Input system: **{env['input_system']}**")
    lines.append(f"- Android backend: **{env['android_backend']}**")
    lines.append(f"- Unity version: **{env.get('unity_version')}**")
    lines.append(f"- Detected packages: {', '.join(env['packages']) or 'none'}")
    lines.append(f"- Detected mechanics: {', '.join(env['mechanics']) or 'none'}")
    lines.append("")
    lines.append("## Summary")
    s = report["summary"]
    lines.append(f"- Total findings: **{s['total']}**")
    lines.append(f"- By severity: {s['by_severity']}")
    for b, n in s["by_bot"].items():
        lines.append(f"  - {b}: {n}")
    lines.append("")
    for bot in BOTS:
        items = report["findings"].get(bot, [])
        if not items:
            continue
        lines.append(f"## [{bot}] — {len(items)} finding(s)")
        for f in items:
            lines.append(f"- **{f['severity']}** `{f['file']}:{f['line']}` "
                         f"({f['rule_id']}): {f['message']}")
            if f.get("fix_hint"):
                lines.append(f"    - fix: {f['fix_hint']}")
        lines.append("")
    with open(path, "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines))


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Unity Android static profiler & mechanic detector.")
    ap.add_argument("--repo", default=".", help="Path to the Unity repository root.")
    ap.add_argument("--out-json", default="scan_report.json", help="JSON output path.")
    ap.add_argument("--out-md", default="scan_report.md", help="Markdown output path.")
    ap.add_argument("--extra-rules", default=None, help="Optional Python file with EXTRA_RULES.")
    ap.add_argument("--recon-only", action="store_true",
                    help="Only print environment + mechanics, skip per-file scan.")
    args = ap.parse_args(argv)

    if not os.path.isdir(args.repo):
        print(f"[error] repo not found: {args.repo}", file=sys.stderr)
        return 2

    extra = load_extra_rules(args.extra_rules)
    if extra:
        print(f"[info] loaded {len(extra)} extra (game-specific) rule(s).")

    env = detect_environment(args.repo)
    if args.recon_only:
        print(json.dumps(env, indent=2))
        with open(args.out_json, "w", encoding="utf-8") as fh:
            json.dump(env, fh, indent=2)
        return 0

    report = scan(args.repo, extra_rules=extra)
    with open(args.out_json, "w", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2)
    write_markdown(report, args.out_md)

    s = report["summary"]
    print(f"[done] {s['total']} findings across {len(BOTS)} bots.")
    print(f"       by severity: {s['by_severity']}")
    print(f"       JSON -> {args.out_json} | Markdown -> {args.out_md}")
    if s["by_severity"].get("CRITICAL"):
        return 1  # signal "issues found" to callers/CI
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
