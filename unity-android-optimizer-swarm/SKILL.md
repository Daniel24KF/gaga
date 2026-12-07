# Unity Android Optimizer Swarm — `.skills`

> **Purpose:** Give an AI agent with authenticated GitHub access a self-contained,
> self-improving playbook to take *any* laggy Unity project that builds an Android
> `.apk` through **GitHub Actions**, understand the game's specific genre/mechanics,
> **refine its own rules and scanners** around that game's unique bottlenecks,
> orchestrate **7 specialist optimization bots**, drive and auto-heal the CI build,
> and emit an upgraded `.skills` archive next to the optimized `.apk`.

This bundle is a *living* skill: every run makes the next run smarter.

---

## 0. When to use this skill

- A Unity repository on GitHub builds an Android `.apk` via a GitHub Actions workflow
  (usually under `.github/workflows/`, e.g. `build-android.yml`).
- The game is reported as "laggy", "stuttery", "low FPS", or "build is failing".
- You (the agent) have `gh` authenticated and can push to a branch.

If any prerequisite is missing (no `.apk` workflow, no `gh` auth), say so and stop —
do **not** invent a workflow.

---

## 1. Swarm architecture (7 bots)

| # | Bot | Handles | Owns |
|---|-----|---------|------|
| 0 | **SkillEvolutionBot** (meta) | Game/mechanic recon + self-refinement of this skill | `SKILL.md`, `scripts/scan_unity_project.py`, `references/game_specific_notes.md`, the packaged `.skills` |
| 1 | **CpuScriptBot** | `Update/FixedUpdate/LateUpdate` CPU hotspots | C# hot-loop smells |
| 2 | **GcMemoryBot** | Garbage collection + memory leaks | Allocations, pooling, compression |
| 3 | **GpuRenderBot** | Draw calls, shaders, lights, UI Canvases | `ProjectSettings/`, materials, Canvas splits |
| 4 | **PhysicsThreadBot** | Physics/AI tuning + main-thread offload | `TimeManager`, `PhysicsManager`, `NavMesh` |
| 5 | **BugHunterBot** | Null-refs, races, bootstrap, Android manifest/IL2CPP | Correctness + mobile bootstrap |
| 6 | **GitHubCiBot** | Branch, commits, workflow trigger, auto-heal | CI loop + `.apk` artifact |
| 7 | **SkillEvolutionBot** (curator) | Re-run after CI; package upgraded skill | `--self-test` + export |

Bots 1–5 are *specialists* implemented as rule groups inside
`scripts/scan_unity_project.py` and *fix strategies* documented in
`references/unity_mobile_patterns.md`. Bot 0/7 are the meta-loop. Bot 6 drives GitHub.

---

## 2. Phase 0 — Game & Mechanic Recon + Skill Self-Refinement (Bot 0)

**Do NOT edit game code first.** First understand the game.

1. **Inventory the repo:**
   - `Packages/manifest.json` → render pipeline (`com.unity.render-pipelines.universal`=URP,
     `...high-definition`=HDRP, else Built-in), `com.unity.inputsystem` (InputSystem vs legacy),
     `com.unity.ai.navigation` (NavMesh), Photon / Mirror / Netcode, `com.unity.entities` (DOTS),
     `spine-unity`.
   - `Assets/**/*.cs` → actual mechanics: bullet-hell spawning, wave spawners, procedural /
     open-world chunk streaming, AI target searches, inventory/grid scans.
   - `ProjectSettings/` → pipeline assets, quality, time/physics managers.
   - `.github/workflows/*.yml` → which workflow builds the `.apk`, what Unity version,
     what runner, how it uploads the artifact.

2. **Run the recon scanner:**
   ```bash
   python scripts/scan_unity_project.py --repo . --recon-only \
        --out-json recon.json --out-md recon.md
   ```
   This prints the detected environment + mechanic tags and writes them to
   `references/game_specific_notes.md` (appended, never clobbered).

3. **MANDATORY self-refinement.** Based on what you found, *improve this skill's own
   tooling* so the very next pass (and future runs) are smarter:
   - Append **custom scanner regexes** to `scripts/game_specific_rules.py`
     (e.g. a bullet-hell game gets a rule for `FireRate` loops allocating in `Update`).
   - Add **tailored optimization strategies** + CI-fix notes to
     `references/game_specific_notes.md`.
   - If you changed scanner logic or `SKILL.md` wording, note it in the
     `# Changelog` section below.
   - **Re-package the upgraded skill immediately** (see §7) so the artifact on disk is
     already smarter before you touch game code.

   > Rule of thumb: the more specific the mechanic, the more specific the rule. A
   > tower-defense game's bottleneck (hundreds of projectiles) is different from an
   > open-world RPG's (streaming chunks / NavMesh). Encode that difference.

---

## 3. Bot specialist reference (what each bot looks for)

### Bot 1 — CpuScriptBot (CPU hotspots)
Scans `Assets/**/*.cs`, attribute-aware to `Update/FixedUpdate/LateUpdate`:
- Per-frame `GetComponent<>()`, `GameObject.Find*()`, `Camera.main` cache misses.
- LINQ allocations in hot loops (`.Where/.Select/.ToList/.FirstOrDefault`).
- String concatenation in per-frame UI updates.
- Unpooled `Instantiate`/`Destroy` in hot paths.
- **Mechanic-specific loops**: AI target search, wave spawner iterates, inventory/grid
  scans, bullet-hell fire-rate loops.

### Bot 2 — GcMemoryBot (GC + memory)
- `new WaitForSeconds` not cached → use `YieldCache.WaitForSeconds`.
- Allocating physics: `Physics.Raycast` / `OverlapSphere` → `...NonAlloc`.
- `List<T>`/`Dictionary` not pre-sized with capacity.
- `StringBuilder` not pooled.
- Missing `Resources.UnloadUnusedAssets()` where `Resources.Load` is used.
- Texture/audio compression tuning; `OnDestroy` event unsubscription leaks.

### Bot 3 — GpuRenderBot (GPU / draw calls / UI)
Audits `ProjectSettings/` + `Assets/`:
- SRP Batcher / GPU Instancing compatibility (URP/HDRP).
- Static/dynamic batching; shadow distance & cascade reduction; baked real-time lights.
- **Canvas hygiene**: split static HUD canvases from dynamic per-frame canvases to stop
  full-canvas rebuilds; disable `Raycast Target` on non-interactive UI.

### Bot 4 — PhysicsThreadBot (physics / AI / jobs)
- `TimeManager.asset` `m_FixedTimestep` tuning.
- `PhysicsManager.asset` Layer Collision Matrix (disable impossible pairs).
- `Rigidbody` sleep / interpolation thresholds.
- `NavMeshAgent` update intervals / offloading.
- Move heavy mechanic math/pathfinding off the main thread (Jobs / async) without
  breaking gameplay feel.

### Bot 5 — BugHunterBot (integrity + mobile)
- Null-reference risks (e.g. `GetComponent<T>()` result used unguarded).
- `Awake`/`OnEnable`/`Start` race conditions; `SceneManager` async load hangs.
- Missing mobile bootstrap: `Application.targetFrameRate = 60` and
  `Screen.sleepTimeout = SleepTimeout.NeverSleep`.
- `AndroidManifest.xml` / IL2CPP / ARM64 / **16 KB page-alignment** rules.

### Bot 6 — GitHubCiBot (branch + CI + auto-heal)
- Create a protected branch (e.g. `perf/bot-swarm-opt`); keep `main` untouched.
- Atomic, well-labeled commits per bot:
  `perf(cpu): ...`, `perf(gc): ...`, `perf(gpu-ui): ...`, `fix(bugs): ...`.
- Inspect `.github/workflows/*.yml`; trigger the `.apk` build
  (`gh workflow run` or push trigger).
- Poll `gh run list` / `gh run view --log-failed` until done.
- **On CI failure:** diagnose the failed log, patch the fix in-repo,
  **teach SkillEvolutionBot the new failure pattern** (append to
  `references/game_specific_notes.md` + `scripts/game_specific_rules.py`),
  push, and re-run until green.
- Download/link the resulting `.apk` artifact; verify 16 KB `.so` alignment +
  manifest flags.

### Bot 7 — SkillEvolutionBot (curator)
- Runs **after** Phase 0 (post-recon) and **after** CI (post-fix).
- Appends discovered patterns, custom regexes, and CI auto-heal rules.
- Runs `python scripts/verify_unity_opt.py --self-test` (must stay green).
- Exports the upgraded `/home/user/artifacts/unity-android-optimizer-swarm.skills`.

---

## 4. Mandatory iterative workflow

```
Pass 0   Recon + refine skill → recon.json/recon.md + game_specific_notes.md
         baseline scan → OPTIMIZATION_REPORT.md (ranked BEFORE metrics)
Pass 1   CpuScriptBot      → commit perf(cpu):...
Pass 2   GcMemoryBot       → commit perf(gc):...
Pass 3   GpuRenderBot      → commit perf(gpu-ui):...
Pass 4   PhysicsThreadBot  → commit perf(physics):...
Pass 5   BugHunterBot      → commit fix(bugs):...
         (every pass: `git diff` / `git checkout` rollback guard if syntax fails)
Pass 6   verify_unity_opt.py → push → GitHubCiBot builds .apk
         → auto-heal CI until green
         → re-package upgraded .skills
         → write AFTER metrics + .apk location into OPTIMIZATION_REPORT.md
```

Run the static scanner at Pass 0 and again after Pass 5 to prove hotspot reduction:
```bash
python scripts/scan_unity_project.py --repo . --out-json pass0.json --out-md pass0.md
# ... apply bot passes ...
python scripts/scan_unity_project.py --repo . --out-json pass5.json --out-md pass5.md
python scripts/verify_unity_opt.py --repo . --baseline pass0.json --current pass5.json
```

---

## 5. Extending the scanners (SkillEvolutionBot contract)

`scripts/scan_unity_project.py` loads an **optional** `scripts/game_specific_rules.py`
that defines `EXTRA_RULES` — a list of rule specs. Append new game-specific rules there;
the core engine never needs editing.

Rule spec (regex-based, the common case):
```python
EXTRA_RULES = [
  {
    "id": "CPU-BULLETHELL-001",
    "bot": "CpuScriptBot",
    "title": "Per-frame projectile allocation in fire loop",
    "severity": "HIGH",
    "scope": "cs",                 # cs | projectsettings | workflow | manifest | any
    "match": r"FireRate.*Instantiate<",
    "in_hot_method": True,         # only flag inside Update/FixedUpdate/LateUpdate
    "message": "Bullet-hell fire loop allocates per frame; pool projectiles.",
    "fix_hint": "Use ObjectPool<Bullet> from unity_mobile_patterns.md.",
  },
]
```
Pass the file explicitly with `--extra-rules scripts/game_specific_rules.py` (the scanner
auto-loads it from its own folder too).

CI auto-heal rules live in `references/game_specific_notes.md` under `# CI Failure Patterns`.

---

## 6. Repo layout (this bundle)

```
unity-android-optimizer-swarm/
├── SKILL.md                      # this file
├── scripts/
│   ├── scan_unity_project.py     # extensible multi-bot static profiler
│   ├── verify_unity_opt.py       # regression / syntax / android gate (+ --self-test)
│   └── game_specific_rules.py    # SkillEvolutionBot extension point (seed rules)
└── references/
    ├── unity_mobile_patterns.md   # drop-in C# helpers + presets
    └── game_specific_notes.md     # mechanic insights + learned CI fixes (append-only)
```

---

## 7. Packaging the upgraded `.skills`

The artifact is a **standard ZIP** whose root is the folder
`unity-android-optimizer-swarm/`. Re-package after every refinement:

```bash
python - <<'PY'
import zipfile, os
root = "unity-android-optimizer-swarm"
out  = "/home/user/artifacts/unity-android-optimizer-swarm.skills"
if os.path.exists(out): os.remove(out)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for dp,_,fs in os.walk(root):
        for f in fs:
            p=os.path.join(dp,f); z.write(p, os.path.relpath(p,"."))
print("packaged", out)
PY
```

A convenience runner is `scripts/package_skill.py` (if present) — but the snippet above is
self-sufficient and dependency-free.

---

## 8. Self-test (never ship a broken scanner)

```bash
python scripts/verify_unity_opt.py --self-test     # must print SELF-TEST: PASS
```
This builds throwaway fixtures, asserts the *good* case passes and the *detectors* catch
the *bad* case, then exits 0. If SkillEvolutionBot changes scanner logic, this gate must
stay green.

---

## 9. OPTIMIZATION_REPORT.md (output contract)

The bot swarm writes a report with:
- **Detected environment**: pipeline, input system, physics/AI SDKs, mechanic tags.
- **BEFORE metrics** (Pass 0 scan counts by bot + severity).
- **Per-bot changes** (commits + file:line fixes).
- **AFTER metrics** (Pass 5 scan counts) + reduction %.
- **CI result**: workflow run id, green/auto-healed, `.apk` artifact URL/path, 16 KB
  `.so` alignment + manifest flag verification.

---

## 10. Changelog (SkillEvolutionBot appends here)

- `v1.0.0` — Initial bundle: 7-bot architecture, recon+self-refine, scanner + verifier,
  mobile patterns, game-specific notes template.
- `v1.0.1` — CHICKENWAR leads; recon JSON output; avoid guessed missing backend;
  require PyYAML for the verifier; exclude bytecode from skill packages. Reconstructed
  DLL-backed games require separate runtime validation and cannot be optimized by
  editing decompiled reference sources alone.
