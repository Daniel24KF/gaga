# Stuck-map evidence — what is verified, what is still a guess

State re-checked against run **50** (`47457865780`, success, head `7792910`, every content
pass off). The annotations from that run, verbatim:

```
light_audit: lightmaps=0 lightmapMB=0.0 lightingData=0 shaders=74 materials=2092 brokenShaderRefs=1 probes=2 lights=33 occlusionData=0 scenesBakedForOcclusion=0 colourSpace=linear
tex_audit: images=3778 totalMB=5051 meta=3778 over2048=21 compression=2:3778 maxsize=2048:3757,4096:19,8192:2 mipmaps_off=140 readable=4 headers=png-header
material_audit: materials=2092 refs_resolved=5393 distinct_missing=1 users=1515 filled=0
scene_refs: trenchmap.unity              refs=111427 unresolved=11 class0:11
scene_refs: airport.unity                refs=54854 unresolved=14 class0:14
scene_refs: truevillage.unity            refs=4733 unresolved=20 class0:20
scene_refs: forestmap.unity              refs=724 unresolved=21 class0:21
NAVMESH: NavMesh=118 NavMeshData=9 NAVMESH DATA: assets=1 scenes_mentioning_navmesh=5
GATE: 'Preparing routes' not in the decompiled tree
```

## Correction 1 — `payload_fingerprint` did not exist

`git log --all -S payload_fingerprint` is empty in every reachable branch. No such audit
was ever printed. A baseline could therefore not be *proven*; the claim that one existed was
wrong, and that matters because "prove the baseline" was the gate on every asset pass.

## Correction 2 — `perf:` lines could not tell the two stuck-map bugs apart

`perf:` is written from `Update()`. A stopped `perf:` line therefore means *either* "the main
thread stopped" *or* "the diagnostics component stopped running", and only the first is a
freeze. The decisive question (looping vs frozen) was being answered by an ambiguous signal.
`tools/touchcontrols/ChickenwarWatchdog.cs` (runtime only, no asset touched) now keeps the
two apart from a background thread that keeps writing when `Update()` cannot, and states its
own `VERDICT: hard freeze` / `VERDICT: main thread alive in <scene> for Ns`.

## The strongest open lead

Nine `NavMeshData` references across the project but only **one** `NavMeshData` asset.
"Preparing routes" is a routing/navigation phrase. If the one map that deploys is the one
whose navmesh resolves, the hang is a navigation build that waits for a graph that is not
there. This is an **inference**, not a measurement — it is the reason the next asset-
changing experiment should be `NAVMESH_FILL=true` **alone**, and only after a baseline build.

## Answering the question on the APK you already have

The run-50 APK does **not** contain the watchdog, so `chickenwar-heartbeat.txt` will not
appear on it. It can still answer the question, from `chickenwar-diag.txt`:

1. reproduce a map that hangs;
2. copy `Android/data/com.daniel24kf.chickenwar/files/chickenwar-diag.txt` off the phone;
3. read the `perf:` lines. If they run right up to the moment of the stall, the main thread
   was alive — the game is looping or waiting. If they stop well before it, the main thread
   was blocked — a freeze.

`chickenwar-heartbeat.txt` (one line per 2 s plus `PROBE` blocks) only exists in a build
that includes the watchdog, and it makes that reading unambiguous and automatic — including
when the main thread is so blocked that `Update()` can no longer flush anything.

Android 11+ hides `Android/data` from ordinary file managers: use Shizuku, CX File Explorer
or Material Files. Three-finger tap shows the last lines on screen instead.
