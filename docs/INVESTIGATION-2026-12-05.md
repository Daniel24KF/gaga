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
