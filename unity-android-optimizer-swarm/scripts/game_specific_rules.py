#!/usr/bin/env python3
"""
game_specific_rules.py — SkillEvolutionBot extension point.

This file is auto-loaded by `scan_unity_project.py` (from the same folder, or via
`--extra-rules`). Append game-specific RuleSpecs to EXTRA_RULES whenever the recon
phase discovers a unique bottleneck or a new CI failure pattern.

RuleSpec fields:
    id          unique string, e.g. "CPU-BULLETHELL-001"
    bot         one of the 6 bots: CpuScriptBot / GcMemoryBot / GpuRenderBot /
                PhysicsThreadBot / BugHunterBot / GitHubCiBot
    title       short human title
    severity    CRITICAL | HIGH | MEDIUM | LOW
    scope       cs | projectsettings | workflow | manifest | any
    match       regex run against each matching line
    in_hot_method  True => only flag when the line is inside Update/FixedUpdate/LateUpdate
    message     what is wrong
    fix_hint    how to fix (referencing unity_mobile_patterns.md)
"""
from __future__ import annotations

EXTRA_RULES: list[dict] = [
    # --- Seed rules: bullet-hell & wave-spawner games (common lag sources) ---
    {
        "id": "CPU-BULLETHELL-001",
        "bot": "CpuScriptBot",
        "title": "Per-frame projectile allocation in fire loop",
        "severity": "HIGH",
        "scope": "cs",
        "match": r"(FireRate|fireRate)\s*[^;]*Instantiate\s*<",
        "in_hot_method": True,
        "message": "Bullet-hell fire loop allocates projectiles per frame; pool them.",
        "fix_hint": "Use ObjectPool<Bullet> from unity_mobile_patterns.md.",
    },
    {
        "id": "GC-BULLETHELL-002",
        "bot": "GcMemoryBot",
        "title": "Bullet pool not drained (GC pressure)",
        "severity": "MEDIUM",
        "scope": "cs",
        "match": r"Destroy\s*\([^)]*bullet|Destroy\s*\([^)]*projectile",
        "in_hot_method": True,
        "message": "Destroying bullets/projectiles instead of returning them to a pool.",
        "fix_hint": "Return to ObjectPool<T> and SetActive(false) instead of Destroy().",
    },
    {
        "id": "PHYS-WAVESPAWN-001",
        "bot": "PhysicsThreadBot",
        "title": "Wave spawner iterates all enemies every frame",
        "severity": "MEDIUM",
        "scope": "cs",
        "match": r"(for|foreach)\s*\([^)]*enemies?|EnemyManager\.Instance\.AllEnemies",
        "in_hot_method": True,
        "message": "Wave spawner / enemy manager scans the whole enemy list each frame.",
        "fix_hint": "Maintain an active-enemy Set and throttle scans with a timer.",
    },
    # These are investigation leads, not verified performance problems.
    {
        "id": "CW-CASING-SPAWN", "bot": "GcMemoryBot",
        "title": "CHICKENWAR casing instantiation", "severity": "MEDIUM",
        "scope": "cs", "match": r"Instantiate\s*\(\s*casingPrefab\s*\)",
        "message": "Casing allocation exists; determine frequency and cost on device.",
        "fix_hint": "Preserve reload and ejection behavior; profile before changing this code.",
    },
    {
        "id": "CW-NAVMESH-BUILD", "bot": "PhysicsThreadBot",
        "title": "CHICKENWAR runtime navigation build", "severity": "LOW",
        "scope": "cs", "match": r"NavMeshBuilder\.(?:CollectSources|UpdateNavMeshDataAsync)",
        "message": "Runtime navigation generation detected; investigate load-time cost.",
        "fix_hint": "Do not remove or alter navmesh generation without validating map deployment.",
    },
]
