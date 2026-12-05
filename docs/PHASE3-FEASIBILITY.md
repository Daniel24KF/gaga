# Phase 3 feasibility — one-shot GitHub Actions → APK pipeline

Investigated 2026-12-01. **Nothing pushed, no run started.** Draft only.

Revised after the Dummywar `build-android.yml` reference (host-based Unity CLI
build + credential licence) was provided — that removes the two biggest risks.

---

## Verdict

| Requirement | Verdict | Evidence |
|---|---|---|
| Download archive from current source | **OK** | 4.12 GB from Drive in **56 s** (run 46659922148). `rclone` read-only; `[gdrive]` used for the download only. |
| Reconstruct with AssetRipper | **OK** | Synchronous export (source-verified) finished in ~3.5 min; 5 scenes: `trenchmap`, `airport`, `truevillage`, `forestmap`, `MainMenu`. |
| Runner disk space | **OK without Docker** | Stock free ~14 GB, but the Android editor image in the game-ci route alone is **7.32 GB**. The Dummywar route installs the **host** editor + Android module instead, so `free-disk-space` is enough. |
| Execution time | **OK** | download 1 + unzip 1 + ilspy 0.5 + export ~4 + editor install 3–6 (1 with cache) + import 20–60 + Mono build 5–15 + upload 1–3 ≈ **35–90 min**; timeout 240 min, hard cap 6 h. |
| Unity licensing | **SOLVED — proven in Dummywar** | `buildalon/activate-unity-license@v3` with `license: personal` + `username`/`password`; it drives the official Unity CLI/licensing client, so **no `.ulf`** (which is machine-bound and rejected on runners) and no dead manual-activation flow. |
| Android build | **OK** | `buildalon/unity-setup@v3` (`unity-version: 6000.0.67f1`, `build-targets: Android`, `cache-installation: true`) + direct `"$UNITY_EDITOR_PATH" -batchmode -buildTarget Android -executeMethod …`. |
| Upload APK only | **OK, one privacy caveat** | `actions/upload-artifact` of the single `.apk`; `/tmp` holds everything else and dies with the runner. |

---

## What the Dummywar reference changes

* **Licensing is no longer a blocker.** The credential route the research pointed
  at is exactly what Dummywar already uses successfully. Required secrets:
  `UNITY_USERNAME` (or `UNITY_EMAIL`) + `UNITY_PASSWORD`, account 2FA off.
* **game-ci/Docker is out.** No 7.3 GB image pull, no Docker layer overhead, and
  no `unity-builder@v5/v6` upgrade question. Buildalon installs the editor + the
  Android SDK/NDK module directly onto the runner ("when the `android` module is
  installed for a project, the project's Android target SDK is installed too").
* **The t64 lib dance is kept verbatim** — it was the fix for missing Linux
  runtime libs for the editor, so the draft reuses it and additionally asserts
  `ldd "$UNITY_EDITOR_PATH"` has no `not found`.

## Remaining real risks (not blockers)

1. **Compile risk in reconstructed sources.** AssetRipper output rarely compiles
   untouched (missing namespaces, duplicate types, ILSpy artefacts) and the
   project ships **Windows-only native plugins** (`VisualDesignCafe.Rendering.*`,
   `ALP8310_ControllerGlobal.dll`, `Plugins/x86_64/*`). The draft deletes PC-only
   plugin folders inside the build entry point; expect 1–3 iterations.
2. **Mono vs IL2CPP.** Mono is much faster but **ARMv7 only** — ARM64 requires
   IL2CPP (NDK compile, adds 20–40 min). Draft starts Mono/ARMv7 for a fast first
   green build; switch later if the target device needs 64-bit.
3. **APK size.** PC assets are ~4.3 GB; Unity re-compresses to ETC2/ASTC, so
   expect 1–4 GB. If it overshoots: texture max-size caps, ASTC block size, drop
   `NatureRendererDemo` / `BodycamPrototype` demo content.
4. **Touch controls need source patches.** Gameplay uses legacy `Input`
   (`FPS_MouseLook`, `FPS_RigidbodyFirstPersonController`, `GunShoot`), so an
   on-screen stick cannot be faked through the Input System. Patch the scripts
   and inject the overlay with `[RuntimeInitializeOnLoadMethod]` (no scene edits).
5. **Artifact privacy.** `gaga` is public ⇒ its artifacts are downloadable by
   anyone. Options: make the repo private, upload a password-protected zip, or
   accept 7-day retention exposure.

---

## The draft workflow (`phase3-apk.yml`, 17 steps, uncommitted)

```
 1 checkout (lfs)
 2 jlumbroso/free-disk-space        (android:false, as in Dummywar)
 3 rclone + download zip            (READ ONLY from Drive)
 4 unzip -> $RUNNER_TEMP ; delete the zip immediately
 5 .NET 8 + ilspycmd                (readable sources for the touch work)
 6 AssetRipper download
 7 AssetRipper export -> $GITHUB_WORKSPACE/game
      verified by: HTTP 302 + "Finished post-export" + "Finished processing assets"
 8 verify: ProjectVersion == 6000.0.67f1, >=5 scenes, >=200 files, print inventory
 9 rm -rf extracted game data       (frees ~4.3 GB before Unity)
10 DRY_RUN stop                     (~10 min feedback loop, no Unity cost)
11 buildalon/unity-setup@v3         unity-version 6000.0.67f1, build-targets Android
12 Linux runtime libs + ldd check   (Dummywar block, verbatim + assertion)
13 buildalon/activate-unity-license@v3  license: personal, username/password
14 write Assets/Editor/AndroidBuild.cs
      strips PC-only plugin folders, sets app id / Mono / ARMv7 / minSdk 24,
      auto-detects scenes under Assets/scenes (MainMenu first), builds the APK
15 "$UNITY_EDITOR_PATH" -batchmode -quit -nographics -buildTarget Android
      -executeMethod AndroidBuild.Build -logFile -   (+ grep "BUILD RESULT: Succeeded")
16 verify APK exists, print size
17 upload artifacts: APK (7 days) + logs only
```

Costs: ~35–90 min of **free** public-repo Actions minutes per run, no paid
runners, no third-party storage, **zero Drive writes**.

Staging:

| Milestone | Proves | Cost |
|---|---|---|
| **M0** `dry_run: true` | archive → export → inventory, disk headroom | ~10 min |
| **M1** Mono/ARMv7 build | project compiles, APK exists | ~45–90 min |
| **M2** plugin/compile fixes | green repeatedly | +N runs |
| **M3** touch overlay + patched look/move | playable on the phone | +N runs |

---

## Decisions (settled 2026-12-01)

1. **Licensing** — reuse the Dummywar method *verbatim*:
   `buildalon/activate-unity-license@v3` with `license: personal`,
   `username: ${{ secrets.UNITY_USERNAME }}`, `password: ${{ secrets.UNITY_PASSWORD }}`.
   No fallback secret name, no `.ulf`.
   *2FA:* neither the action README nor its input list mentions 2FA, and
   **nothing here asks you to disable it**. If your Dummywar account activates
   today, the same credentials work here unchanged. 2FA would only surface as an
   activation error in M1, and that is the only situation in which it becomes a
   question.
2. **APK exposure** — repo stays **public**, artifacts are publicly downloadable
   by design, **retention 7 days**, no password-protected zip.
3. **M1** — approved as a **build test**: "compiles + an APK exists" with stock
   keyboard/mouse controls. Every artifact/summary label says *build test only,
   not playable*; touch controls are M3.
4. **Cleanup** — `phase2-reconstruct-gdrive2.yml` and
   `docs/ALTERNATE_DRIVE_SETUP.md` deleted (they were never committed and nothing
   referenced them). Original archive and all source data untouched.
5. **Order** — **M0 first** (`dry_run: true`), M1 only after M0 is green.

## Architecture: ARMv7 vs ARM64

* Mono (used by the Dummywar build) supports **ARMv7 only**; ARM64 requires
  **IL2CPP** (NDK compile, +20–40 min per run).
* An ARMv7 APK installs on any device whose ABI list contains
  `armeabi-v7a`. 64-bit-only devices (some 2024+ flagship/Android 14+ GKI
  builds) reject it with *"app not installed" / no matching ABI*.
* Phone-only ways to check the device, both without a PC:
  * Termux: `getprop ro.product.cpu.abilist` → if `armeabi-v7a` is listed, ARMv7 works.
  * Settings → About phone → Processor / CPU info (or any "Device Info" app).
* The workflow therefore takes `android_arch: armv7 | arm64`; switching is one
  input, and the build script picks Mono/ARMv7 or IL2CPP/ARM64 automatically.
  The APK's real ABIs are printed and written to the run summary after the build.
  **ARMv7 is not treated as final until that list is checked against your device.**

## Status notes

* Phase 2 run `46659922148` ended **cancelled** at 14:49:38 UTC (1 h 3 m) — not
  cancelled by me. Partial project remains in Drive; nothing deleted.
* `chickenwar-win-64.zip` re-verified untouched: 4,121,057,923 B,
  md5 `baeefd7ae26bb17069130c1cbed29686`, `modifiedTime 2026-11-27T01:37:10Z`.
* Old `phase2-reconstruct-gdrive2.yml` draft is now obsolete for the APK goal
  (it uploads a whole project to Drive). Say the word and I'll delete it.
