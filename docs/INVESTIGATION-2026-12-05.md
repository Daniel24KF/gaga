# Android render and map investigation, 2026-12-05

## Method and limitations

Two read-only GitHub Actions investigations reconstructed the original archive without
Unity or an APK build: [investigation 1](https://github.com/Daniel24KF/gaga/actions/runs/47481745285)
and [investigation 2](https://github.com/Daniel24KF/gaga/actions/runs/47482542098).
The reports and selected source excerpts were also copied to Drive under
`chickenwar-logs/investigation-1` and `chickenwar-logs/investigation-2`. These are
static reconstruction observations, not measurements of the phone or proof of a fix.

## Scope

The exported `Shader/BodycamPrototype_Physical Scope Glass.shader` contains:

```hlsl
//DummyShaderTextExporter
...
float4 frag(Vertex_Stage_Output input) : SV_TARGET
{
    return float4(1.0, 1.0, 1.0, 1.0); // RGBA
}
```

The same file declares `_OpticTex` ("Magnified scene") and `_OpticActive` ("Live
image while aiming"), but its fragment function doesn't use them. The first report
contains this literal line:

```
material: path=Material/ScopeGlass.mat name=ScopeGlass shader=64238c6ff0314b34c8cb2528505acafa shader_meta=Shader/BodycamPrototype_Physical Scope Glass.shader.meta unresolved_guids=none
```

`M4A1ScopeGlass`, `M4ACOGDefaultScopeGlass` and `M4TacticalScopeGlass` also resolve
to that shader in the report. The second export's GUIDs differed; identify a target
by the shader's exact name/path and verified content rather than assuming a fixed GUID.

**Inference:** a lens using this exported shader will render solid white. The report
alone doesn't prove which material appears in the device screenshot or that replacing
this shader restores the original scope: the render texture, UV mapping, reticle, and
other shaders still need investigation and device validation. This is more specific
than the earlier claim that the missing texture GUID caused the scope; that claim was
not established for these scope materials.

The investigation's initial generic audit counted the Unity built-in sentinel
`0000000000000000f000000000000000` as unresolved. It is not evidence of a missing
shader; the audit was corrected to exclude the sentinel, matching the existing scene
audit. Other GUID-resolution results are textual and do not prove asset type.

## Prepared scope experiment (not enabled)

The separately decompiled `BodycamPrototype/BCOpticSight.cs` has a `ScopeCamera`,
creates a square `RenderTexture`, and passes that texture to a lens
`MaterialPropertyBlock.SetTexture` wrapper. The property name in the decompiled call is
obfuscated; it has **not** been proven to be `_OpticTex`. The exported scope shader
itself declares `_OpticTex` and `_OpticActive`.

`tools/android/shaders/PhysicalScopeGlassCandidate.shader` is an experimental shader
that samples `_OpticTex` and adds a provisional reticle. Its UV orientation, reticle
placement, inactive appearance and property binding are assumptions; it is neither the
original shader nor a verified fix. `replace_scope_shader.py` defaults to dry-run and
refuses to modify a non-dummy or ambiguous shader; the tests verify that the `.meta`
file is not changed. The candidate is **not wired into any build** and has not been
compiled with Unity or tested on a device. Its `Texture2D<float4>`, `SamplerState`
and `.Sample(...)` syntax follows the exported `BodycamPrototype/Lens.shader` found
in the same asset export; compatibility of the complete candidate is still unverified.

## Invalid blit calls

Decompiled `BCOptics.cs` and `BCCombatFeedback.cs` both contain wrappers that call
`Graphics.Blit(P_0, P_1, P_2, P_3)`. Both are candidates for the log's invalid pass;
the error does not identify which wrapper or shader was used. No causal attribution
or performance gain is established.

## Maps

Decompiled `BCTacticalWorld.cs` contains `NavMeshBuilder.CollectSources`,
`NavMeshBuilder.UpdateNavMeshDataAsync`, `NavMesh.AddNavMeshData`, and
`NavMesh.CalculateTriangulation`. This verifies runtime navmesh-related code exists;
it does **not** prove it is the wait behind a particular stuck map. Copying another
map's NavMeshData is not justified by these static references alone.

## State

Run 51 was cancelled as requested. No new APK or asset-changing pass was started.
The prior deployable APK remains the fallback. A safe next experiment requires the
previously requested fingerprinted baseline or stuck-map evidence before a content
pass; any replacement shader must first be compiled and its behaviour validated.

## Build 53 device feedback

The owner reports the scope is visible and truevillage opens on their phone, while other maps still get stuck loading. This is a positive device result for that tested scope and map, not proof that all scopes, maps, reticles or aiming behaviour work. Their truevillage diagnostic records 20–30 FPS in several samples and drops as low as 3–6 FPS. It repeatedly reports an invalid Graphics.Blit pass 1 for an unknown material and a BCDisplaySettings Update exception for unsupported desktop display APIs. The log was captured in truevillage, not during a stuck-map load; it does not identify the blocked stage or establish what causes the FPS drops. The prior 1515-reference material audit printed only the first 12 GUID characters; do not conclude the reported GUID was a missing texture. A known Unity built-in GUID shares that prefix.

A local follow-up changes only our diagnostics' copy of repeated invalid-blit errors: it counts them, samples them every five seconds, and retains a supplied first stack if one exists. It neither repairs the rendering call nor guarantees Unity supplies a stack. Unity/player compilation and device behaviour remain untested.

## Battle performance investigation for the next build

The run-53 device log reports `scale=0.45 ... buffer=1.00 screen=2560x1600`; the recorded buffer factor did not reflect the requested scale in those samples. Run 54 requests an Android output height of 720 and must be checked on device; its effect on FPS, the on-screen controls, scope and menu is not yet known. A screenshot or diagnostic showing actual `screen=` dimensions plus a comparable battle FPS is needed before calling it a successful optimization.

The decompiled `BCCombatFeedback` has a public rendering method taking two `RenderTexture`s. Its blur branch uses two temporary render textures and invokes Graphics.Blit with the same material at passes 0 and 1, and it obtains a shader through an obfuscated Resources.Load string. This is a plausible candidate for the repeated invalid pass and extra rendering work, **not an identification** of the unknown runtime material or proof that disabling the component would bypass its public method. Its Update also controls feedback state. Do not disable it blindly: find its caller and shader identity before choosing a targeted bypass or restoring the missing pass.

The original game's `BCDisplaySettings` contains its own display resolution and monitor logic, including `Screen.mainWindowDisplayInfo` and `Screen.SetResolution`. The stack trace identifies its Update as throwing on Android, but disabling the component could affect its other display responsibilities. Any workaround is experimental and must check menus and rendering on-device. No measured FPS improvement from it is established.

## Run 55 device result and next experiment

The owner's run-55 log records `screen=1152x720` during battle: the output-resolution request took effect on that device. It still reports predominantly 24–30 FPS with severe dips, and `buffer=1.00` despite changing `scale`, so the target was not met. The screenshot still shows rectangular effects. The log names invalid passes for `Hidden/PostProcessing/Bloom`, `Lut2DBaker` and `SubpixelMorphologicalAntialiasing`, plus `Hidden/BodycamPrototype/Held Weapon Focus Mask` and a separate unknown-material Graphics.Blit pass 1. It also reports `shadows=All` in a gameplay diagnostic despite the low/shadows-off preference; another actor may be overriding the setting, but the log alone does not identify it. The display workaround logged a suspension after one battle exception; menu exceptions still occurred. The tree collider and navigation messages identify load-stage work, not a measured cause of battle FPS.

The next experimental runtime change locates the legacy `UnityEngine.Rendering.PostProcessing.PostProcessLayer` and disables it during battle, restoring instances it disabled on return to MainMenu. This is intended to bypass the named broken post-processing passes and their work, trading away post-processing visuals; it will not repair their shaders, the weapon focus mask, the unknown-material blit, or the square effects. It also periodically reapplies the player's shadow preference and, on Low only, caps LOD bias and pixel lights, because run 55 observed values differing from the requested defaults. The exact runtime package version and any game scripts that may re-enable the layer are not verified. Unity's public PostProcessing repository defines that type and its OnDisable removes legacy command buffers; this is supporting evidence, not proof of the extracted runtime's exact implementation. Verify the picture, scope, menus, errors, shadows and battle FPS on device; restore run 53 if the experiment makes gameplay worse.

## Run 56 regression and recovery

Owner reports truevillage UI trails (objective letters and controls accumulating), a flood of `OpenGL Error: Invalid texture unit!`, and a diagnostic counter of 99264 (this counter includes errors, not necessarily exceptions). A single `fps=60` sample is followed by `fps=0` 22 seconds later; it does not establish stable or playable performance. The provided tail does not contain the first error or identify a shader, caller, or which of the changes caused the regression. Run 56 combined post-processing suspension and periodic quality overrides, so its result cannot isolate either. The post-processing/quality experiment is reverted in the recovery APK to the run-55 touch-controls source; the scope shader and four input sign controls are retained. Run 55 had its own low-FPS and shader-pass issues; run 53 remains the earlier fallback. No claim is made that reverting proves the OpenGL error's cause or resolves the existing issues.

## Shadow-only experiment

Recovery run 57 was cancelled because run 55 is already available and the recovery source duplicated it. The next experiment keeps run 55's rendering and scope, with only one gameplay change: on Android in battle, periodically reapply the user's existing shadow preference if another actor has changed it. The run-55 probe observed `shadows=All`, but this does not prove shadow cost is the bottleneck. This can reduce shadow work only when the preference is OFF and the setting stays off while the camera renders. The application logs corrections; device diagnostics must confirm the effective setting and FPS, and the user should verify visuals and scope. Post-processing remains enabled; the run-56 OpenGL/UI regression's cause remains unproven. Run 55 and 53 remain fallbacks.

## Combined Low experiment

Run 58 was cancelled before completion at the owner's request for a combined build. Relative to run 55, this combines periodic reapplication of the chosen shadow preference with Low LOD bias/pixel-light limits, and more aggressive Low Unity Terrain tree/detail distances and heightmap error. The terrain log reports how many Terrain components were seen; changes do not affect standalone foliage meshes or tree colliders. Distant foliage may pop in and terrain may look coarser. Existing selectable Android 540p and 720p output and scope are retained; resolution preference is not overwritten. No post-processing bypass, asset rewrite passes, AI or navigation changes were added. Effectiveness, rendering and scope need phone testing; this is not a verified FPS improvement. Combined changes make regressions harder to attribute, and run 55/53 remain fallbacks.

## Run 59 battle and effect report

Owner reports smooth play until combat, then severe lag; scope works. Screenshot shows opaque rectangular smoke-like and impact-like cards, but does not establish their specific shader or texture. Truevillage logged one Terrain, a 720p screen, reapplication of Disable shadows and Low LOD; the later probe reads `shadows=Disable lod=0.5`. FPS samples reach 40–60 before falling as low as 2 during play; samples alone do not isolate the bottleneck. `buffer=1.00` persists while `scale` drops, so dynamic resolution savings remain unconfirmed. The invalid blit stack captured `BCCombatFeedback` -> `BCRenderClarity` -> `BCOptics.OnRenderImage`: unlike earlier inference, this identifies the rendering path for that sampled error. Decompiled BCCombatFeedback's RenderTexture method uses a material in blit passes 0 and 1 in its blur branch, while the device error says the material has only one pass. Shader name and precise instruction mapping remain unverified, as does the FPS impact. Direct callers invoke the method, so disabling the component is not necessarily a bypass. A read-only effect-named asset/reference inventory and BCRenderClarity source collection were added to investigate; names are candidates, not proof of a link to the screenshot. No asset has been modified by this investigation.

Investigation run 3 (47595474888) completed successfully and copied effect evidence to Drive. It links several named bullet-decal materials to `KriptoFX/FPS_Pack/Decal` and their respective texture assets, and `MetalSmoke.mat` to `KriptoFX/FPS_Pack/AlphaBlendedAnim` and `Smoke.png`; `Concrete_Impact.prefab` references two concrete dust materials. These are candidate chains, not proof of which effect appears in the owner's screenshot or whether their textures have usable alpha. The inventory reports the exported decal shader has one pass, but did not inspect its fragment/blend implementation. The runtime trace already identifies a combat-feedback blit path; it does not establish that repairing it fixes FPS or the separate effect cards. GitHub artifact download from this sandbox failed with EOF; Drive evidence was readable. No new APK has been built.

## Targeted alpha shader experiment

Read original exported `KriptoFX/FPS_Pack/Decal` and `KriptoFX/FPS_Pack/AlphaBlendedAnim` shader text from Drive: both are `DummyShaderTextExporter` files with `RenderType=Opaque`, no alpha blending and a fragment return of the sampled texture. The names and reference chains make them plausible candidates for opaque bullet/smoke cards, not confirmed matches to the screenshot. A guarded experiment preserves their exported property blocks and meta GUIDs while substituting minimal unlit alpha blending and vertex tint. It does not restore original feature parity (animation/frame blending, cutout, soft particles, noise, or lighting); particle stream layouts and texture alpha were not verified. It may make effects disappear or change them. Both exact input hashes and meta presence are checked before either file is touched. Before/after payload fingerprints run; all texture/meta/material/navmesh passes remain off. Unit tests verify dry-run, preservation and preflight failure, not Unity compilation or device visuals. The separate combat-feedback invalid blit is not changed or claimed fixed; the decompiled source shows a call from BCRenderClarity directly, so disabling a MonoBehaviour is not a reliable safe bypass. Run 59 is the deployable fallback if the shader experiment regresses.

## Run 60 owner report and HitBlur experiment

Owner reports the visible white/square effect problem is fixed in run 60; scope also previously worked. This confirms the reported result, not which of the two modified shaders was responsible or that all effects are correct. CI: `BUILD RESULT: Succeeded size=8343595246 path=/home/runner/work/gaga/gaga/game/build/Android/Chickenwar.apk`; artifact `chickenwar-apk-run60` remains the fallback. Device report still has battle dips and thousands of errors. A probe recorded `Invalid pass number (1) for Graphics.Blit (Material "Hidden/Bodycam/HitBlur" with 1 passes)`; the stack names BCCombatFeedback, BCRenderClarity, BCOptics. The exported `hitblur.shader` is confirmed a one-pass DummyShaderTextExporter returning white. The decompiled feedback method uses passes 0 and 1 and temporary lower-resolution buffers. The next experiment replaces only that verified file with two simple source-copy passes, preserving name and .meta; it does not implement the original hit blur/compositing. The second pass copies the lower-resolution intermediate so the picture can become soft/blocky while this effect is active, and the behavior must be checked on device. This targets the named error but does not remove the two blits, fix the other post-processing passes, or establish an FPS gain. A guarded input hash and payload fingerprint apply; run 60 remains available if picture, scope, or performance regresses.

## Toggle aim request

Owner requested tapping AIM once to aim, tapping again to stop. Touch controls now latch right mouse on the initial AIM finger assignment (not every held frame), retain it after finger release, and toggle it off on the next AIM touch. Existing FIRE remains a held input. The latch resets on detected game menu, control panel, hidden controls, scene change, lost touchscreen, pause and focus loss; focus/pause also queue a right-button release. Menu detection is imperfect, and game input/scope behavior must be verified on device. This does not change the four movement/look sign flips. Build 61 attempt 2 succeeded with the HitBlur experiment, but the owner has not tested it yet. The next build combines that experiment with toggle aim; run 60 remains the known visually working fallback.

## Combined targeted post-processing experiment

The owner observed FPS dropping when gunshots are audible even while facing empty terrain; this does not identify audio, AI, or rendering as the cause. A decompiled `BCGunshotAudio` contains clip loading, sample access and a cache, but the evidence does not establish its cost or justify altering the obfuscated assembly. No audio or bot behavior is disabled.

The next combined build retains the aim toggle, HitBlur passthrough and run-60 effect fixes. On Android Low in battle only, it uses reflection to disable Bloom and ColorGrading in per-volume runtime profiles and changes SMAA to None; this targets the named Bloom, Lut2DBaker and SMAA invalid-pass reports and reduces those effects' work if the shipped runtime honors the settings. It leaves the post-processing layer enabled, unlike the reverted run-56 experiment. It restores modified fields on scene change, leaving Low, menu and destruction. The public Unity PostProcessing source confirms these field and property names, but the shipped package version, override interaction, shader behavior and FPS gains remain unverified. Profile creation and polling have costs; other blits and Held Weapon Focus Mask are not fixed. Expect reduced bloom/color grading/antialiasing; test menus, scope, UI, picture, error counts and FPS on phone. If it regresses, revert the targeted post-processing experiment; run 60 remains the visual fallback. Combined changes make attribution difficult. All asset passes remain off except the previously guarded scope, effect and HitBlur shader replacements.

## Owner combat report after targeted Low post settings

The supplied log prints `CHICKENWAR Low post: PostProcessLayer.antialiasingMode=None`, `ColorGrading.active=False`, and `Bloom.active=False`, matching the run-63 implementation. The exact installed APK/build ID is not logged and should be confirmed. After navigation readiness it samples up to 60 fps but repeatedly drops to 2–9 fps during the owner's described gunfire; the log does not timestamp individual shots or attribute the stutters to projectiles. The anonymous invalid-blit count reaches 5657 and `exceptions=5729` also includes other errors; the error occurs at both high and low FPS, so correlation does not establish sole cost. A separate named Held Weapon Focus Mask invalid DrawRenderer pass 1 persists. `buffer=1.00` despite `scale=0.45` continues to leave dynamic-resolution effectiveness unproven; rendering profiler counters are unavailable. Search for the named focus-mask shader by likely Drive names returned no matches and is not proof of absence. Continue investigating projectiles, AI and combat audio, and identify the anonymous blit without assuming it is the previously identified HitBlur. The owner reports severe lag, so the targeted settings are not a demonstrated solution.

Run 63 CI annotation: `BUILD RESULT: Succeeded size=8343707146 path=/home/runner/work/gaga/gaga/game/build/Android/Chickenwar.apk`; GitHub artifact `chickenwar-apk-run63` unexpired through 2026-12-13T10:26:49Z. HitBlur replacement annotation confirms apply and unchanged meta; runtime behavior still needs confirmation. Drive upload not verified.

## Casing removal experiment

The owner observes casings accumulating independently during firing and requests removing them for a performance test. The exported `BC_Casing.prefab` contains a child `Brass case / single supplied shell`, an enabled capsule collider, nonkinematic Rigidbody with gravity, and a renderer; `seconds: 7` is a script field, not independently verified lifetime. Its exact hash is `ec0938d4e76258baf67f5396d45cf78d3b12629fe854139961d4ac2ecd06257c` and prefab GUID is `614d98bbec4b6a740a5755225844d0fd`. The guarded pass sets only its root GameObject inactive, preserving all other bytes and its meta. This should prevent normal spawned inactive instances from running scripts, rendering or physics; if game code reactivates them, it may not work. Instantiation may still cost time, and weapon use / other references are not yet fully traced. It doesn't modify actual bullets or sound. Verify casing disappearance, all weapon behavior and FPS on device; FPS benefit is unproven and errors may persist. If gameplay regresses, revert casing-prefab pass. Build 63 and 60 are available fallbacks. Other changes are unchanged from run 63.

Casing runs 64–67 failed at the preflight guard before Unity build: the exported prefab GUID changes between exports. Run 67 preserved the actual prefab; comparing it byte-for-byte with the earlier export showed only script fileID/GUID and mesh/material GUID references changed. Both match canonical SHA256 `21ee4b726cf3e034e95353273081cac6fe47283a0f83d07b358b4cf46100ac1c` after normalizing GUID values and script fileIDs. The corrected guard validates that canonical hash, a single valid meta GUID, a unique named root and exact active-field pattern; it changes only root active state and leaves references/meta intact. This does not verify the identity of normalized referenced assets, and device behavior remains untested. Both real exports pass dry-run and 20 local unit tests pass. Earlier build failed safely, no casing APK yet.

## Casing spawn suppression after run 68

Owner reports casings remain visible. The decompiled BCWeapon ejection function checks `casingPrefab` for null and returns; otherwise it invokes its spawn helper, gets the Rigidbody, applies velocity and sets `LastCasing`. The helper explicitly calls `GameObject.SetActive(true)`, explaining why setting the prefab root inactive is not sufficient for that code path (other casing sources are possible). The same field is also used by a held-reload-shell path, so reload visuals and behavior need testing. On Android in battle, the new experimental runtime pass scans active `BodycamPrototype.BCWeapon` components once per second and clears only their `casingPrefab` field, restoring saved values on scene/menu exit or overlay destruction. It does not directly alter projectiles, hit logic, muzzle effects, or audio. Weapons created and fired between scans may still eject, and code may restore the field. Active-only scanning may miss other casing systems, and polling/reflection itself has a cost. Runtime compilation, spawn suppression, weapon operation, and FPS are unverified on device. Disable the prior ineffective `CASING_PREFAB_PASS`; preserve run 68 and run 63 as fallbacks. If this causes a regression, revert the runtime casing suppression.

## Build 70 device report — dirt, gunfire and reload

Owner reports controls work, severe lag shooting ground with about 15 visible dirt
particles, lag when gunfire is heard, and lag while reloading. The phrasing also says
it "wasn't lag when gunfires went out", so whether the slowdown persists after
shooting stops is unclear. This is an observation, not profiling evidence.

The recovered `Resources/impacts/DirtImpact.prefab` contains two nested rock
particle systems with mesh renderers and enabled world-collision modules, and two
dust systems with collision disabled. The visual observation does not establish
that these are individual Rigidbody objects or prove this prefab causes the lag.
BCImpactEffects has a Dirt material path and loads impact prefabs, but the obfuscated
resource path prevents conclusive linkage to the observed phone effect from the
static inspection alone. Reload-audio decompilation contains Resources.LoadAll and
LoadAudioData, but their timing and cost remain unverified.

A narrowly scoped experiment turns off the two enabled collision modules in that
one prefab; the particles still render but no longer collide or bounce against the
world. It does not change shot damage, weapon, sound or reload code. The script
checks a normalized content hash and two expected modules before changing anything,
so a different AssetRipper export fails closed. Tests cover dry-run, exact-byte
changes and refusal of unexpected input. Actual link to the effect, visual behavior,
FPS change and Unity build remain unverified. The build-69 fallback is unchanged.
Treat gunfire and reload as separate investigations; do not disable audio or reload.
