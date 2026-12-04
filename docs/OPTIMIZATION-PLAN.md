# Optimization plan — from `mobile-v26` (run 40) forward

Written after the run-40 device test. The user reports three separate problems, and
they need to be kept separate, because they have different causes and different
risk profiles:

| # | Report | Nature | Risk of fixing |
|---|--------|--------|----------------|
| A | Look right → camera goes left; stick forward → walks backward | **Logic bug** (my sign handling) | none |
| B | "Very laggy" | **Performance** | low (runtime), high (assets) |
| C | "UI still looks super bad, buttons horribly organized" | **Design** | none |

Measured baseline facts this plan is built on:

* APK payload: `assets/bin` **4841 MB (98.6%)**, `lib` 61 MB, `dex` 6 MB. The bulk is
  artwork, and AssetRipper exports textures with no compression setting, so they are
  almost certainly imported as uncompressed RGBA32. On a phone that is 8 bytes/pixel
  of GPU memory and full-bandwidth sampling — the most likely cause of B.
* Device is a Snapdragon 8 Gen 3: CPU is not the bottleneck, GPU bandwidth and
  texture memory are.
* The game reads the Input System directly (`BCKeyInput`): `Keyboard.current` through
  a KeyCode→Key table, `Mouse.current.delta` × 0.075, `Mouse.current.scroll`.
  There is no UGUI `Button`/`Selectable` anywhere (`interactable_sites=0`).
* Five scenes: `MainMenu` (menu + loadout + deployment) and four map scenes.
* Content passes (`TEXTURE_PASS`/`PNG_PASS`) have twice caused deployment to stall at
  "Preparing routes…". Runtime changes have never broken deployment. That asymmetry
  dictates the order below: **runtime first, assets last and isolated.**

---

## Phase 0 — Control correctness (one build, no asset changes)

Stop guessing signs. Every sign decision so far was a guess, and the guess has been
wrong four times. Replace it with four independent signs and an on-device calibration
that takes ten seconds.

1. **Four signs, four preferences, one application point each.**
   `LookSignX`, `LookSignY` applied only in `AddLook()`; `MoveSignX`, `MoveSignY`
   applied only in `UpdateStick()`. Today `_invertX/_invertY` live near the camera
   path and are mentally shared, which is how a camera fix was able to make movement
   worse.
2. **Defaults matching what the device just reported:** `LookSignX` flipped,
   `MoveSignY` flipped (stick up → `S`), `LookSignY` and `MoveSignX` left unflipped
   until observed.
3. **Calibration screen** (first run after install, skippable, reachable from the
   settings panel): three prompts — "swipe right", "swipe up", "push the stick
   forward". Each records whether the response matched; the sign is set from the
   answer, not from a constant. Written to `PlayerPrefs` and echoed as
   `calib: lookX=… lookY=… moveY=…` in the diagnostics file.
4. **Log the input path once per session** so the next report is data, not a
   description: which keys were held, the accumulated look delta, and the sign set in
   effect. If movement is still inverted after this, the log distinguishes "we sent
   the wrong key" from "the game maps that key the other way".
5. **Deadzone/shape sanity:** confirm the stick's Y grows upward in GUI space before
   concluding anything about signs.

Exit criterion: on device, all three calibration prompts answer "correct" without
touching settings by hand.

---

## Phase 1 — Measure, in the same build (no extra cost)

Nothing below can be prioritised without numbers, and we currently have none: the
diagnostics record FPS but not what is spending the frame.

Add a guarded `ProfilerRecorder` block (each recorder in its own try/catch, so a
missing marker degrades to `-1` rather than breaking the build):

* Render: `Batches`, `SetPass Calls`, `Triangles`, `Vertices`, `Shadow Casters`.
* Memory: `Total Used Memory`, `Texture Memory`, `GC Used Memory`.
* CPU: `GC Allocated In Frame`, main-thread and render-thread frame time.

Sampled once a second, averaged over 5 s, written as one `perf:` line per sample to
`chickenwar-diag.txt` (already uploaded to Drive by the existing rclone step).

Also record **scene name + preset + render scale** on each line, so a Drive log
becomes a per-scene performance table across the five scenes.

**A/B for my own overhead:** the overlay already hides on four-finger tap. Measure
30 s with controls shown and 30 s hidden in the same map. If hiding them recovers
more than a few frames, the overlay — not the game — is the lag, and that changes
everything downstream.

Exit criterion: one Drive log with ≥ 60 samples across ≥ 2 map scenes, plus a
baseline comparison (unmodified build, same map, same 30 s).

---

## Phase 2 — Runtime levers (cheap, reversible, no deploy risk)

Ordered by expected gain per unit of risk. Each gets a switch in the settings panel so
the device test can A/B it without a rebuild.

| Lever | Change | Expected | Risk |
|-------|--------|----------|------|
| Render scale | `ScalableBufferManager.ResizeBuffers(s, s)` — 1.0 / 0.85 / 0.7 | **Highest.** Quadratic in pixels; 0.85 ≈ 28% fewer pixels, nearly invisible on a phone | none, fully reversible at runtime |
| Target frame rate | Uncap (`-1`) on High, 60 on Medium, 45 on Low, `vSyncCount=0` | Removes a 20 ms cap if the game can beat it | none |
| Mipmap limit | `QualitySettings.globalTextureMipmapLimit` = 0/1/2 | Cuts texture memory 4× per level, softens distance | none |
| Texture streaming | `QualitySettings.streamingMipmapsActive` + budget | Reduces peak residency | none |
| Shadows | distance 24/60/90, cascades 1/2/4, `HardOnly` on Low | Sun shadows over big maps are expensive | visual |
| LOD | `lodBias` 0.6/1.0/1.2, `maximumLODLevel` 1 on Low | Fewer triangles in foliage | visual |
| Pixel lights | 1/2/4 | Per-pixel lights are the classic mobile killer | visual |
| Anisotropic | 0/1/2 | AF is bandwidth-expensive | slight |
| MSAA | 0 everywhere on mobile | 4× MSAA is bandwidth on tile GPUs | edges |
| Physics | `fixedDeltaTime` 0.02 (keep), trim collider layers if profiling shows physics | unknown until Phase 1 | gameplay — do not touch blind |
| GC | audit our own per-frame allocations: cached strings, no LINQ in `Update`, no `ToArray()` per frame, no per-frame `new Vector2[]` in the scan | our overlay allocates visibly | none |

**Also to check in Phase 1 output:** if `Batches` is in the thousands, the fix is
instancing/atlasing, not settings — and that is an asset change, so it belongs in
Phase 4 with a rollback plan.

Exit criterion: a preset table (Low/Medium/High) with measured FPS per scene, and a
default preset chosen from it.

---

## Phase 3 — UI, organised properly

"The buttons are horribly organized" is a layout problem, and it is independent of
performance. Design rules, applied once:

1. **Two thumb zones, nothing in between.** Left third: stick. Right third: look.
   Middle band stays empty — that is where the game's HUD lives.
2. **Actions in a thumb arc**, not a row: primary (FIRE) at the natural resting angle
   of the right thumb, secondary (AIM, JUMP) on the arc outboard of it, utility
   (RELOAD, CROUCH, SPRINT, USE, LIGHT) in a second, smaller arc. Fixed 3-position
   grid, equal spacing, no wrapped text.
3. **Icons, not words.** "RELOAD" wrapping to "RELOA/D" is exactly the smudge the user
   keeps seeing. Draw the ring plus a glyph; keep text only in the settings panel.
4. **DPI-aware sizing:** radius in `dp`, clamped to 8–11% of the short screen edge, so
   a 1440p phone and a 1080p phone look the same.
5. **Safe area:** respect `Screen.safeArea` for notches and gesture bars.
6. **Consistent visual language:** one stroke weight, one alpha per state (idle /
   pressed / disabled), rounded caps, no drop shadows.
7. **Settings inside the game's own panel** — still blocked on knowing the toolkit.
   The `ui:` diagnostics line (canvas/text/graphic/tmp/uidoc/raycaster counts) answers
   it; until then, the four-finger toggle and a compact panel are the fallback.

Exit criterion: screenshots of all five scenes with no control overlapping HUD, and no
wrapped text anywhere.

---

## Phase 4 — Assets, isolated and reversible (the only deploy-risky phase)

The previous texture pass broke deployment because it **resampled** (PNG downscale).
A mask or heightmap sampled by the route builder is exactly what a downscale would
corrupt. So: **compress, never resize.**

1. Pilot on one folder of artwork only (character/prop textures), ETC2/ASTC at the
   original dimensions, `Read/Write` off, mipmaps on for world textures only.
2. Build with `TEXTURE_PASS=true` for the pilot. Verify deployment **before** anything
   else — if "Preparing routes…" returns, revert and record which folder caused it.
3. Widen folder by folder: pilot → UI → environment → everything. One build per step.
4. Never touch `*_Mask`, `*_Height`, `*_Data`, terrain, or navmesh-adjacent textures.
5. Keep the unmodified asset path one commit away at all times.

Expected: the 4.8 GB payload is dominated by textures that a phone can hold at a
quarter of the size with no visible difference at phone screen sizes.

Exit criterion: deploy still works, texture memory down, no visible softening at
reading distance.

---

## Lighting on the trees — why "add AO and shadows" is the wrong first move

The suggestion was: add ambient occlusion and shadows to fix the ugly lighting on
trees. Both parts are worth taking seriously, and both would make the current build
worse if done now, because they are *effects* being prescribed for what is very
likely a *correctness* bug.

**The diagnosis to rule out first.** This project is a reconstruction: AssetRipper
rebuilt scenes, materials and meshes out of a built game. Three things commonly do
not survive that trip, and all three make foliage look flat, evenly lit and wrong:

1. **Baked lightmaps.** The `.exr` lightmap textures and the `LightingData` asset are
   referenced by GUID. If they did not export, every surface falls back to a flat
   ambient term — trees stop having the dappled light they were baked with, and no
   amount of added AO will reproduce it.
2. **Broken shader references.** A material whose shader GUID did not resolve renders
   with a fallback: usually flat diffuse, sometimes the error shader. This looks
   exactly like "bad lighting" and is invisible in a screenshot review.
3. **Colour space.** If the project imports as Gamma while the art was authored for
   Linear, everything washes out — the earlier "over-bright rendering" complaint fits
   this precisely.

All three are cheap or free to fix, and fixing them *reduces* GPU cost rather than
adding to it. So they come first, and they can be checked without a device:

`tools/android/lighting_audit.py` counts lightmap textures and LightingData assets,
finds materials whose shader GUID resolves to nothing, counts ReflectionProbes in
scenes, and reports the colour space from `ProjectSettings`. One build, no device,
answers all three questions.

**Then, and only then, the effects — with their real prices:**

| Effect | What it costs on a phone | Honest verdict |
|--------|--------------------------|----------------|
| Screen-space AO (post stack) | 2–4 ms at 1080p, more at 1440p; needs depth+normals, breaks on foliage alpha | Adds contact darkening to trunks and under growth. Worth it **only** on the High preset, at half resolution, after the frame budget is known |
| Realtime shadows from foliage | The most expensive thing in this list: every alpha-tested leaf quad becomes a shadow caster, sampled in every cascade | Do not enable globally. If shadows are wanted on trees, they must be **baked**, or limited to a short cascade (≤ 20 m) around the player |
| Baked AO in vertex colour / lightmap | ~zero runtime cost | The correct answer for foliage. Precomputed, no per-frame sampling |
| Fake AO: darkening decals at tree bases | one extra draw call per variety | Cheapest visible win if the baked data really is gone |

**Order of operations for graphics, then:** correctness (lightmaps, shaders, colour
space) → measure → cheap fakes (mip limit, presets) → optional SSAO on High only →
baked alternatives. AO is a thing to add when the game runs at 60 and has frame time
to spare, not a thing to add while it is being reported as "incredibly laggy".
Adding AO and foliage shadows to the current build would take the frame rate
backwards and make the trees look *darker* rather than *better lit*.

## Verification protocol (every build, same script)

1. Five scenes: main menu, loadout, then four maps — 60 s each.
2. Three resolution/scale settings: native, 0.85, 0.7.
3. Record: average FPS, 1% low, worst hitch, `perf:` line, any control anomaly.
4. Regression checklist: deploy works · overlay absent in menu · look direction
   correct both axes · stick direction correct both axes · all eight actions fire ·
   multitouch move+look · no accidental camera movement from button touches.
5. Ship only when all five scenes pass; a build that regresses deployment is reverted,
   not patched forward.

Acceptance targets (to be confirmed with the user):

* Medium preset, render scale 0.85: **≥ 55 FPS average**, 1% low ≥ 40 in all four maps.
* No hitch > 100 ms in a 30 s window after the first 5 s of a map.
* Total memory < 3 GB.
* Zero control-direction errors in the regression checklist.

---

## One build, not four

The first draft of this plan staged four builds. That was wrong, and the reason is
worth writing down: staging exists to protect *attribution*, and attribution is already
available inside a single APK, because every runtime lever is switchable from the panel
and every `perf:` line records the settings that were live. The one thing that cannot be
attributed from inside a build is an asset change — because it can break deployment at
build time, before the phone sees anything.

So the split is not four builds, it is **two kinds of change**:

| Build | Contents | Why |
|-------|----------|-----|
| `mobile-v27` | everything runtime: four signs, calibration switches, profilers, render scale, mip limit, presets, the new layout | C# and setting values only. Cannot break deployment. A/B is done in the panel, not in a rebuild. |
| `mobile-v28+` | assets: compress-only texture pass, one folder at a time | The only change that has ever broken deployment, so it gets a build of its own, verified for deployment first. |

Each of the four staged builds would have cost seventy-five minutes of build plus an
install and a test round from the user, to answer questions the panel can answer in ten
seconds. The only reason to split is a change that cannot be undone from the running app.

## Do not do

* No resampling of any texture that could be a mask/heightmap/terrain data.
* No change to the content passes without a deploy check in the same build.
* No "optimisations" that change gameplay constants (speed, jump height, physics).
* No dependency of build success on a log line — greps stay in `( … || true )`.
* No second concurrent build: Unity seats cannot activate in parallel.
