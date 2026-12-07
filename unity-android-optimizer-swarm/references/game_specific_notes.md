# Game-Specific Notes — SkillEvolutionBot Logbook

> **Append-only.** SkillEvolutionBot writes here during Phase 0 (post-recon) and
> Pass 7 (post-CI). Do not delete prior entries; each run makes the skill smarter.
> Every insight here should have a matching rule in `scripts/game_specific_rules.py`
> (for scanner patterns) and/or a CI fix in `# CI Failure Patterns` below.

---

## How to use this file
- `# Detected Environment` — filled by recon (auto) at each run.
- `# Mechanic Insights` — what this game's bottleneck actually is + the tailored fix.
- `# Learned Scanner Rules` — new regexes/strategies added to game_specific_rules.py.
- `# CI Failure Patterns` — every Unity/IL2CPP/Gradle failure seen in CI + the heal.

---

## Detected Environment (last run)
<!-- auto-filled by scan_unity_project.py --recon-only -->
- Repository:
- Render pipeline:
- Input system:
- Android backend:
- Unity version:
- Packages:
- Mechanics:

---

## Mechanic Insights

<!-- Example template — copy per game:
### <GameName / genre>
- Mechanics observed: <...>
- Dominant bottleneck: <CPU/GPU/GC/physics>
- Tailored strategy: <...>
- Evidence (file:line): <...>
-->

### _TEMPLATE_PLACEHOLDER_
- Mechanics observed:
- Dominant bottleneck:
- Tailored strategy:
- Evidence (file:line):

---

## Learned Scanner Rules

<!-- Each entry mirrors a RuleSpec in game_specific_rules.py -->
- `CPU-BULLETHELL-001` — per-frame projectile alloc in fire loop → pool (Bot 1/Bot 2)
- `PHYS-WAVESPAWN-001` — wave spawner scans all enemies each frame → active Set + timer (Bot 4)

---

## CI Failure Patterns

<!-- Each entry: Symptom (log regex) -> Root cause -> Heal -> Taught rule -->
- _NONE_YET_

<!-- Example:
### Unity: "BuildFailedException: Android SDK not found"
- Root cause: runner missing ANDROID_HOME / JDK.
- Heal: add actions/setup-java + set ANDROID_HOME in workflow.
- Taught rule: CI-NO-SDK (already in core).
-->

## CHICKENWAR reconnaissance (2026-12-07)

- The actual APK workflow reconstructs assets from a Windows build and restores
  original compiled DLLs. The decompiled C# is for inspection and is **not** compiled
  into the APK. A scanner cannot measure all runtime code from the exported project.
- Five scenes are listed in the recovered export: MainMenu, trenchmap, airport,
  truevillage and forestmap. The recovered package manifest does not list URP/HDRP.
  The workflow selects Unity 6000.0.67f1, IL2CPP and ARM64 at build time.
- Inspection of BCWeapon.cs shows casingPrefab instantiation; BC_Casing.prefab has a
  collider and non-kinematic rigidbody. The field is also used during reload and
  spawning can reactivate objects, so merely deactivating a prefab is not a safe fix.
- BCTacticalWorld.cs contains runtime NavMesh source collection and asynchronous
  updates. Do not infer map stall causes or remove generation from these signatures.
- Prior phone logs show invalid graphics pass errors during combat, but do not prove
  a particular source is the cause of FPS drops. Profile and test on the device.
- The skill verifier needs PyYAML; it must not report a successful YAML check when
  that dependency is unavailable. Use a virtual environment where system Python is
  externally managed. Recon now writes its requested JSON; missing settings are unknown.
- Android IL2CPP/ARM64 configuration does not prove 16 KB ELF and APK ZIP alignment;
  inspect the built artifact and merged manifest rather than matching a Gradle flag.
