# CHICKENWAR optimization — work in progress

## Scope and limitations

The game is rebuilt from a Windows archive by `.github/workflows/phase3-apk.yml`.
The build restores compiled game DLLs; the separately decompiled source is evidence,
not a set of source files compiled into the Android APK. The full reconstructed game
is not present in this checkout. The scan below is therefore **only a partial sample**:
five decompiled scripts, the mobile touch overlay, the package manifest, five project
settings files, one scene, one prefab and the build workflow. Results cannot establish
whole-game coverage, an FPS gain, or a fully safe build. Reconstructed files are kept
under ignored `artifacts/` and are not committed.

## Recon

The available export contains MainMenu, trenchmap, airport, truevillage and forestmap.
The manifest does not declare URP or HDRP. The build workflow selects Unity 6000.0.67f1,
IL2CPP and ARM64; those choices are applied by the build rather than proven by the
recovered settings. The decompiled game includes firearm casing spawning and runtime
NavMesh source collection/builds. The inspected casing prefab has a collider and a
non-kinematic Rigidbody. Prior phone logs report invalid graphics passes and FPS dips,
but do not establish their cause. See `docs/INVESTIGATION-2026-12-05.md`.

## Partial static scans — not performance measurements

| Scanner findings | Before | After |
| --- | ---: | ---: |
| Total | 63 | 63 |
| Critical | 3 | 3 |
| High | 1 | 1 |
| Medium | 35 | 35 |
| Low | 24 | 24 |

These are heuristic findings, not confirmed defects; decompiler wrappers and
throttled work can trigger false positives. They do not measure allocations or FPS.
The baseline and current scan JSON and Markdown files are in ignored `artifacts/`.

## Change

The injected touch layer builds its `KeyboardState` directly rather than allocating
and copying a temporary array whenever the held key set changes. It still sends a
state only when that set changes. The public Unity Input System `KeyboardState.Set`
API sets the same bit values as the array constructor in the upstream implementation.
The shipped package version, Unity compilation, touch behavior, and actual allocation
and FPS impact still require build and device validation.

## Verification and CI

- Skill verifier self-test: **PASS**, using a virtual environment with PyYAML.
- Existing Android Python unit tests plus alignment parser tests: **23 passed**. They do not exercise the touch code.
- Partial-project verifier: **FAIL**. It flags two log calls inside the throttled
  update path, cannot infer the workflow's build-time Android settings from the sampled
  project settings, and requires a reduction in heuristic finding count (63 → 63).
- The partial-project verification has **not passed**. A build was nevertheless
  started to test Unity compilation and collect APK diagnostics; it does not turn the
  failed verification into a pass. Build run: https://github.com/Daniel24KF/gaga/actions/runs/47844863307
- The build contains a diagnostic for native ELF and stored ZIP 16 KiB alignment
  and attempts to dump merged manifest flags. Results, runtime behavior, FPS improvement,
  and a new APK artifact have not yet been verified.
- Existing earlier successful build (not this change):
  https://github.com/Daniel24KF/gaga/actions/runs/47675176426

## Skill maintenance

The skill now writes the requested recon JSON, does not guess a backend when settings
are absent, treats missing PyYAML as a failed validation instead of a pass, removes a
backwards 16 KB regex, and records casing and navigation investigation leads. The
repackaged `unity-android-optimizer-swarm.skills` excludes Python bytecode.
