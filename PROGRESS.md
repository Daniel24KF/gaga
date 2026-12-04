# CHICKENWAR Android Port — Progress Log

## Completed
- [x] Repository `.gitignore` configured to exclude Unity cache/build folders, APKs, logs, and proprietary Windows archives.
- [x] Validation & inspection scripts created in `scripts/`:
  - `scripts/inspect_project.py` (project structure & forbidden-file check)
  - `scripts/check_dependencies.sh` (core & Android/Unity dependency check)
  - `scripts/validate_android_config.py` (Unity Android configuration check)
- [x] GitHub Actions workflows created in `.github/workflows/`:
  - `ci-validation.yml` (runs on `ubuntu-latest` for push, PR, manual dispatch, and weekly schedule)
  - `unity-android-build.yml` (runs on `ubuntu-latest` with Unity batch-mode / `game-ci/unity-builder`, caches `Library/`, verifies APK output, uploads APK & logs as artifacts)
- [x] Documentation added in `README.md` for workflow usage and APK artifact retrieval.
- [x] Original Windows archive (`chickenwar-win-64.zip`, 4.12 GB) inspected via Google Colab:
  - **Unity Version:** `6000.0.67f1` (Unity 6)
  - **Scripting Backend:** Mono (`MonoBleedingEdge/` + `Chickenwar_Data/Managed/*.dll`)
  - **Core Game Code:** `Assembly-CSharp.dll` (1.86 MB) recovered
  - **Scenes:** 5 levels (`level0` through `level4`, with `level3` being the main 1.41 GB scene)
  - **Input System:** `Unity.InputSystem.dll` + `UnityEngine.InputLegacyModule.dll`

## Phase 2 — AssetRipper reconstruction (investigated, superseded)

- [x] Verified AssetRipper CLI/disk behaviour on `ubuntu-latest` (`test-assetripper-cli.yml`).
- [x] `phase2-reconstruct.yml` run `46659922148` proved the full chain works:
  - Drive download of `chickenwar-win-64.zip` (4.12 GB) in **56 s**
  - `ilspycmd 8.2.0.7535` on .NET 8 needed `DOTNET_ROLL_FORWARD=Major` (exit 150/131 otherwise)
  - AssetRipper 2.0.0 `--headless` export produced all **5 real scenes**:
    `trenchmap` (102.9 MB), `airport` (55.6 MB), `truevillage` (5.5 MB),
    `forestmap` (0.71 MB), `MainMenu` (7.2 KB)
  - Export is **synchronous**: `POST /Export/UnityProject` blocks and returns `302`
    (source-verified in `AssetRipper.GUI.Web/Pages/Commands.cs` + `GameFileLoader.cs`)
- [x] Run ended **cancelled** at 14:49:38 UTC after 1 h 3 m (not by the agent).
- [x] Google Drive of the primary account is **97 % full (≈450 MB free)**; uploading the
      reconstructed project there is not viable. `phase2-reconstruct-gdrive2.yml` and
      `docs/ALTERNATE_DRIVE_SETUP.md` were drafted, then deleted as obsolete.
- [x] Original archive re-verified untouched: 4,121,057,923 B,
      md5 `baeefd7ae26bb17069130c1cbed29686`, `modifiedTime 2026-11-27T01:37:10Z`.

## Phase 3 — end-to-end APK pipeline (active)

Design: one `ubuntu-latest` job, **no Google Drive uploads**, modelled on the
working Dummywar pipeline (`buildalon/unity-setup@v3` +
`buildalon/activate-unity-license@v3` + direct `$UNITY_EDITOR_PATH` build).

- [x] Feasibility investigation written up in `docs/PHASE3-FEASIBILITY.md`.
- [x] `.github/workflows/phase3-apk.yml` created (22 steps):
      download (rclone, read-only) → unzip → ilspycmd → AssetRipper export →
      M0 verification gate → Unity install → Linux libs → licence → build → APK artifact.
- [x] Target architecture: **ARM64 + IL2CPP** (Snapdragon 8 Gen 3); `armv7`/Mono stays as fallback.
- [x] Artifact retention fixed at **7 days**; repo stays public (public artifacts accepted).
- [x] Failed runs publish a ≤1.5 MB log tail to `gdrive:chickenwar-logs/run-<n>/`
      because GitHub log blobs are unreachable from the engineering sandbox.
- [x] Diagnostics are also emitted as **`::error::` / `::notice::` annotations**, which
      stay readable through the checks API even when GitHub log blobs are not.

### Run log (evidence)

| Run | Milestone | Result | Detail |
|-----|-----------|--------|--------|
| `46676406825` | M0 attempt 1 | **failed** | `curl rclone.org/install.sh \| sudo bash` failed (no rclone, no unzip on the trimmed runner) and the Drive sink silently wrote nothing. |
| `46677104166` | **M0** | **passed** (8 m 34 s) | rclone now installs via the fallback path. Export verified: **5 scenes, 21 132 files, 9.0 GB**, 95 GB free afterwards, `ProjectVersion.txt` = `6000.0.67f1`. |
| `46678872141` | M1 attempt 1 | **failed** | Unity credentials present; `buildalon/unity-setup@v3` threw `Error: No version match found!` (`inputs.ts:270`) because AssetRipper writes only `m_EditorVersion:` while the action demands `m_EditorVersionWithRevision: <v> (<changeset>)`. Fix: `version-file: None`. |
| `46680745755` | M1 attempt 2 | **failed** | Unity `6000.0.67f1` installed (20 min) and the Personal licence activated, but Unity aborted with `Scripts have compiler errors`: the decompiled `Assembly-CSharp` contains **thousands of unmendable `CS0246`** errors for obfuscated type names (`X_003Dn_003A_003DBd_007EAr...`) plus `CS0051`. Full log pulled from `gdrive:chickenwar-logs` (Drive sink now works). |

| `46687422442` | M1 attempt 3 | **failed** | `ScriptExportMode: DllExportWithoutRenaming` accepted, M0 gate green, but `rename_plugins` crashed on its first error (unlink + rename to the same path) so `Assembly-CSharp.dll` stayed reserved and Unity still reported script errors. |
| `46689849478` | M1 attempt 4 | **failed** | Rename ran, but `Unity.Timeline.dll` (which only *references* the game assembly) aborted the script. Unity errors were not visible yet, so a compact `unity-errors.txt` sink was added. |
| `46692126890` | M1 attempt 5 | **failed** | Root cause finally visible: `Assets/Editor/AndroidBuild.cs(18,53): error CS0103: The name 'NamedBuildTarget' does not exist` - missing `using UnityEditor.Build;`. Everything else compiled. |
| `46694440896` | M1 attempt 6 | **failed** | Scripts compiled and the Android build actually ran for **54 min**, then the editor died with `Caught fatal signal - signo:11` (exit 139) inside `BuildPipeline` while the shader compiler was working on `DefaultResourcesExtra/TextCore-SDF-SSD.shader`. Added 16 GB swap, `-job-worker-count 2`, GLES3-only graphics API and engine-code stripping. |

| `46707897459` | M1 attempt 7 | **failed** | Added 16 GB swap + `-job-worker-count 2` + GLES3-only + engine-code stripping. Same `Caught fatal signal - signo:11` (exit 139) after 60 min. Post-mortem `memory.txt`: **1.0 Gi used, 15 Gi swap idle** - it is not an out-of-memory kill. |
| `46721558176` | M1 attempt 8 | **failed** | Parked AssetRipper's copied `Assets/DefaultResources*`, same crash at 58 min. Note: `file=Assets/DefaultResourcesExtra/TextCore/TextCore-SDF-SSD.shader` in the shader-compiler logs is Unity's **engine-internal** path for built-in shaders, not a project file, so parking project copies cannot remove it. |

| `46734510149` | M1 attempt 9 | **failed** | AssetRipper release lookup hit unauthenticated GitHub API limits; the download step is now authenticated (`github.token`), retried three times and has a release-tag fallback. |
| `46735601678` | M1 attempt 10 | **failed, new information** | **Xvfb fixed the SIGSEGV** - the build ran through import, `Building scenes`, `Building Resources` and the whole shader compiler (61 min). It then died in IL2CPP: `System.ArgumentException: Unresolved type reference : BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18 in module Assembly_CSharp.dll with scope mscorlib` - the obfuscator left type references with characters no compiler accepts, which Mono tolerated but IL2CPP resolves strictly. |

### Sig-seg follow-up (resolved)

Running the editor under `xvfb-run` **without** `-nographics` removed the shader-compiler
crash entirely (run `46735601678` reached IL2CPP). This is now the default path in the
workflow, with a `-nographics` fallback.

### IL2CPP blocker and the Mono pivot (M2)

`Assembly-CSharp.dll` references types whose names contain `#`, `(`, `?`, `'`, `,`, `:`
(obfuscator output). Mono binds them lazily, which is how the shipped Windows build runs;
IL2CPP resolves every reference up front and aborts the whole build. Until the assembly is
repaired (a full de-obfuscation pass), the pipeline builds **Mono + ARM64** (`ANDROID_ARCH:
mono64`), which still produces `lib/arm64-v8a` for the Snapdragon 8 Gen 3. IL2CPP stays
available behind `ANDROID_ARCH: arm64`.

Unity 6000.0.67f1 batchmode on `ubuntu-latest` crashes in `BuildPipeline` while compiling
**built-in** shaders for GLES3 with `-nographics` (a null graphics device). Shader
compilation on Linux CI is normally done with a virtual display - that is what game-ci's
images do - so the build now runs under `xvfb-run -a -s "-screen 0 1280x1024x24"`
**without** `-nographics` (falling back to `-nographics` if `xvfb-run` is unavailable),
with `ulimit -n 65535`, and reports the last build stage so a repeat failure is pinpointed
instead of guessed.

| `46749490899` | M1 attempt 11 | **failed** | Mono + ARM64 does not exist: Unity accepts the setting but aborts with `UnityException: Target architecture not specified`, and a Mono build that succeeds only ever ships `lib/armeabi-v7a` (confirmed against Unity's own docs and a measured write-up). **ARM64 requires IL2CPP**, so Mono is not a way out. |
| `46759172566` | M2 attempt 1 | **failed, two real findings** | (1) AssetRipper **rewrites** assemblies: 18 of 113 plugin DLLs differed from the archive bytes, so the pristine `Managed/*.dll` are now copied back before the build. Even with pristine bytes the same `Unresolved type reference` appears, so the bad references are in the shipped game binary, not exporter damage. (2) `AsmFix` never ran: Cecil could not resolve `UnityEngine.CoreModule` because the tool ran before Unity was installed. The step now runs after Unity setup and is given Unity's `Data/Managed` search directories, resolves before touching anything, and logs every reference it redirects. |

| `46802522717` | M2 attempt 2 | **failed, key finding** | `AsmFix` now runs with a working resolver (`Data/Managed` + `Data/Managed/UnityEngine`) and finishes cleanly, but finds **0 illegal type references** in the whole plugin set - the junk name `#ua-mV(...)` is not in the TypeRef table at all. The remaining explanation that fits the error text (`scope mscorlib` for a nested type of `BodycamPrototype.BCAirportInsertion`, a type that *is* defined in `Assembly_CSharp.dll`) is a **reference to this module's own type with a wrong resolution scope**. `AsmFix` therefore now repairs two shapes: self-scoped references get re-pointed at the local `TypeDefinition`, and genuinely dangling obfuscated references still go to `System.Object`; it also prints a metadata report (TypeDefs with illegal names, core-library-scoped refs) so the next run is diagnostic even if the fix misses. |
| `46811487179` | M2 attempt 3 | **failed, same error** | AsmFix v3 ran and finished cleanly but changed nothing: `scanned 19 file(s); typeRefs scoped to a core library: 1261; illegal TypeDefs: 98`, then `rescoped 0 self reference(s), redirected 0 dangling reference(s) (0 nested) in 0 rewritten file(s)`, and `rawProbeHits` was not yet reported. All 98 "illegal" TypeDefs are Roslyn's own `<PrivateImplementationDetails>/__StaticArrayInitTypeSize=N` (i.e. `=` is legal and the detector was too strict, not a problem). So the obfuscated token is not a `TypeRef` *name* either, and `Assembly_CSharp.dll` reports no illegal TypeDefs at all. Conclusion: the name is only reachable through the raw `#Strings` heap. New step 19 `tools/strheap_fix.py` normalises that heap byte-wise, in place and length-preserving (`# ( ) ? ' , : ; ! % & * ^ ~ [ ] { }` + non-ASCII -> `_`; path-like, Roslyn `|`, `=`, `-` entries untouched), so a definition and every reference to it are rewritten identically and simply start resolving. Validated on a real 451 KB managed assembly (heap located, 3392 entries, no spurious changes, injected junk name fixed with the file length preserved). Build ran 04:39->05:51 (1h12m); `BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18` unresolved, `Tundra build failed (2.96 s)`, `BUILD FAILED`. |
| `46820533344` | M2 attempt 4 | **failed; two findings** | (a) **`strheap_fix` works and proves where the mangling lives**: `Assembly_CSharp.dll: strings=8782 entriesSanitised=5653 (rewritten)` - the obfuscator renamed 5653 of 8782 metadata names, mixing random ASCII punctuation (`@2,H0`25kklRlm+=VQ&rtwGw"`) with runs of Unicode LTR/RTL/format marks, so the junk is in the `#Strings` heap as expected; 3 more were found in `Unity.InputSystem.dll`, 28 in `Unity.VisualScripting.Core.dll`, 7 in `Unity.VisualScripting.Flow.dll`, 0 elsewhere (`19 assembly(ies) parsed, 5691 mangled name(s) normalised`). (b) **AsmFix v4 did not compile** (`CS0128: A local function named 'SanitizeName' is already defined` - a top-level program cannot overload local functions - plus `CS1503` for every call that expected the one overload that did compile), so no per-assembly report exists for this run. **The important negative result:** the UnityLinker message is byte-identical, still quoting the *original* junk name `#ua-mV(7b?P78!5?'l3,a:18`, even though every mangled `#Strings` entry in `Assembly_CSharp.dll` had just been rewritten in place. A reference read from that heap cannot print its old name, so the linker is resolving a different copy/module than `Assets/Plugins/Assembly_CSharp.dll`. Next run greps the whole project for `#ua-mV` before and after normalising and prints every `Assembly?CSharp*.dll` with size, to identify the actual file. AsmFix was rewritten as a normal static class (`MetadataNames`) so its overloads are legal, and `ci-validation.yml` now runs `dotnet build tools/asmfix/AsmFix.csproj` so a C# mistake costs ~2 minutes instead of an 80-minute run. |
| `46831494766` | M2 attempt 5 | **failed; AsmFix still not compiled** | `strheap_fix` reproduced exactly (`19 assembly(ies) parsed, 5691 mangled name(s) normalised`), but `AsmFix` failed to build again: `Program.cs(199,85): error CS1503: Argument 1: cannot convert from 'method group' to 'object?'` - in Cecil `module.GetTypeReferences().Count` is a method group, not a value (the earlier `CS0128` top-level-local-function error was already fixed). Four different commits were pushed within six minutes, so GitHub dropped the superseded pending run and this was the only pipeline execution of that batch. `ci-validation.yml` now compiles `AsmFix` on every push and is **green** at `7230929`, so the tool builds; the UnityLinker message was again byte-identical. Because ordinary step output is not surfaced through the checks API, the next run writes a dedicated `/tmp/diag/probe.log` (token counts per file before/after normalising) plus a post-build `/tmp/diag/probe-after-build.log` (size, mtime and md5 of every `Assembly?CSharp*.dll` copy including `Library/ScriptAssemblies`, and whether each copy still contains `#ua-mV`), which answers the open question - **which copy of the assembly does UnityLinker actually read**. |
| `46842686693` | M2 attempt 6 | **failed, but the obfuscation blocker is broken** | `AsmFix` compiled and ran: `Assembly_CSharp.dll: assembly='Assembly_CSharp' typeRefs=372 namesSanitized=11 rescoped=0 redirected=0 probeHits=0`, rewritten; `AsmFix: sanitized 11 name(s), rescoped 0 self reference(s), redirected 1 unresolved reference(s); 0 file failure(s)`. `strheap_fix` had left 11 names untouched (heap entries containing `/`, which it deliberately skips), and normalising those was the missing piece: **the `#ua-mV(7b?P78!5?'l3,a:18` unresolved-type-reference error is gone.** The new failure was self-inflicted: the redirect pass fired on `UnityEngine.SceneManagement.Scene` (Cecil's resolver cannot see `UnityEngine.CoreModule`) and rewrote that *return type* to `System.Object`, so UnityLinker now stops at `System.InvalidOperationException: Found a method reference we cannot resolve to a method definition: System.Object UnityEngine.SceneManagement.Scene::get_handle()`. Fixed by gating redirection on references whose *original* name was obfuscated - ordinary engine references are never touched again. Probes: `game/AuxiliaryFiles/GameAssemblies/Assembly-CSharp.dll` (1906688 B) is AssetRipper's untouched original and sits outside `Assets`; after the build all five `Assembly?CSharp*.dll` copies and every DLL under `Assets`/`Library`/`obj` report **0** hits of `#ua-mV`, so the name really was gone and the linker had simply moved on. |
| `46853077994` | M2 attempt 7 | **failed; IL2CPP codegen reached** | Best result so far: with the redirect pass disabled the pipeline got all the way into IL2CPP. `AsmFix: sanitized 11 name(s), rescoped 0 self reference(s), redirected 0 unresolved reference(s); 0 file failure(s)`, the obfuscated type-reference error stayed gone, and Bee ran **8652 build items**, including `ExtractUsedFeatures` for all 48 player assemblies and `IL2CPP_CodeGen`. IL2CPP then failed in 5.6 s with `Error: IL2CPP error for method 'System.Void System.Collections.Generic.HashSet`1/Enumerator::System.Collections.IEnumerator.Reset()' ... System.InvalidOperationException: Failed to compare two elements in the array. ---> System.ArgumentException: Unhandled compare for <Module>/_____(100 underscores) and <Module>/_____(100 underscores)` from `Unity.IL2CPP.DataModel.Awesome.Ordering.OrderingCompareExtensions.Compare(TypeReference, TypeReference)`. **Root cause: my own sanitizer.** The obfuscator named hundreds of types with nothing but Unicode format characters, so collapsing them to `_` mapped many distinct types onto identical names and IL2CPP could not order two different types. Fix: sanitised names now carry a stable FNV-1a fingerprint of the original (`_ua_mV_7b_P78_5__l3_a_18_3f2a1b9c`), which keeps every name unique while definitions and references still agree. `strheap_fix` no longer runs before `AsmFix` - it cannot deduplicate and it was erasing the distinct originals - it now runs afterwards purely as a no-op net. |
| `46867182345` | M2 attempt 8 | **failed; IL2CPP compiled, Gradle is the last hurdle** | The collision-safe rename worked: `Assembly_CSharp.dll: typeRefs=372 namesSanitized=5618`, `AsmFix: sanitized 5655 name(s), rescoped 0, redirected 0; 0 file failure(s)`, and the previous `Unhandled compare` is gone. UnityLinker, IL2CPP code generation **and** the full C++ compile all completed; the job reached the Gradle packaging step and died there in 27 s: `A problem occurred configuring project ':launcher'. > android.defaultConfig.versionCode is set to 0, but it should be a positive integer.` (Gradle 8.13 `assembleRelease`, Unity's bundled OpenJDK). AssetRipper's exported `ProjectSettings` carry no bundle version, so `AndroidBuild.cs` now sets `PlayerSettings.bundleVersion = "1.0.0"` and `PlayerSettings.Android.bundleVersionCode = 1` (plus an explicit `targetSdkVersion = Auto`). This run also confirmed the pruning left `Assembly_CSharp` the only obfuscated assembly in the link set (`0` hits of `#ua-mV` anywhere under `Assets`/`Library`/`obj`). |
| `46881768202` | M2 attempt 9 | **failed; Gradle ran 4m35s, payload exceeds 4 GB** | `versionCode` fix worked and Gradle executed 73 tasks (`:unityLibrary:buildCMakeRelWithDebInfo[arm64-v8a]`, `:launcher:mergeDexRelease`, `:unityLibrary:stripReleaseDebugSymbols`, ...) before dying at `:unityLibrary:bundleReleaseLocalLintAar` with `Archive's size exceeds the limit of 4GByte. To build this archive, please enable the zip64 extension.` - the reconstructed asset payload is bigger than a plain zip can hold. Fixed by a `IPostGenerateGradleAndroidProject` editor hook (`Assets/Editor/GradleZip64.cs`) that appends `allprojects { tasks.withType(Zip).configureEach { zip64 = true } }` to the generated Gradle root - the project only exists inside `BuildPlayer`, so patching it beforehand is impossible - and adds `org.gradle.jvmargs` if absent. This is also the first run on the new caches: `toolchain-*`, `assetripper-*` and `unity-project-*` entries are created. |
| `46896680218` | M2 attempt 10 | **failed; caches work, new crash is the fd limit** | First run on the caches: the job reached script compilation in **29 min instead of 75** (`strheap_fix` now only finds 51 leftovers because `AsmFix` cleans first, `AsmFix: sanitized 5655 name(s) ... 0 file failure(s)`). It then died with `Caught fatal signal - signo:6` (exit 134) and Unity's own assertion tells the story: `mono/.../pal_utilities.h:160: ToFileDescriptor: Assertion 'fd < sysconf(_SC_OPEN_MAX) && "Requested file descriptor exceeds maximum number of files allowed to be open at a time."' failed` while Bee started the ILPP server (`DisplayProgressbar: Compiling Scripts`). `ulimit -n 65535` was not enough for 20k assets, so the step now raises it to the hard maximum and sets `fs.file-max=2097152` (via sudo) and prints both limits. `Library/PlayerScriptAssemblies` was dropped from the project cache - it made Unity recompile anyway and a half-written script assembly set from a failed run is exactly the incomplete output that must never be cached; `Library/ShaderCache` stays (key bumped to `v2`). |
| `46902597431` | **M2 attempt 11 - APK PRODUCED** | **success (1h25m)** | First green pipeline: `ulimit` fix held, IL2CPP compiled, Gradle packaged and signed, artifact **`chickenwar-apk-run24`, 2,775,897,250 bytes (2.78 GB)**, retention 7 days. The user installed it on a Snapdragon 8 Gen 3 phone: it opens, runs smoothly and renders correctly - so the port is real, not just a build. **Open issue: no controls.** Diagnosis from the decompiled `BCKeyInput.cs` (Drive, private): the game reads Unity's new Input System directly - `Keyboard.current` (movement/actions via a KeyCode->Key table), `Mouse.current.delta` (look, x0.075) and `Mouse.current.scroll` (wheel) - and every one of those is **null on a phone**, which is exactly the symptom: it renders, it just never receives input. |
| `47006507724` | **M3 attempt 1 - APK WITH CONTROLS** | **success (58 min)** | Overlay compiled after the `TouchControl.press` fix and the whole pipeline stayed green: `AsmFix: sanitized 5655 name(s)`, `strheap_fix: 19 assembly(ies) parsed, 51 mangled name(s) normalised`, `BUILD RESULT: Succeeded size=8342099700 path=.../Chickenwar.apk`, artifact **`chickenwar-apk-run26`, 2,775,929,475 bytes**, retention 7 days. Caching paid off: 58 min end to end versus 1 h 25 m for the same build without warm caches. **Awaiting user test**: stick = W/A/S/D (and arrows), look = drag anywhere on the right, FIRE/AIM/JUMP/SPRINT/CROUCH/RELOAD/USE/LIGHT bottom-right, MENU top-right. |
| `47027429882` | **M3/M4 attempt 1 (camera fix + presets + ETC2)** | **success (1h56m)** | Built and shipped: `chickenwar-apk-run27`, 2,759,416,793 bytes. The camera-delta fix, control rework, presets and the texture pass all compiled. **But the texture pass did not actually take effect**: the APK shrank by only 16 MB, which is impossible if 20k textures had gone from RGBA32 to ETC2 - `AssetDatabase.StartAssetEditing()` makes batch mode defer `SaveAndReimport()`, so the platform settings never reached the importer. Fixed by saving per asset, adding a `verify=` sample re-read, an audio pass (Vorbis 0.7, CompressedInMemory) and progress lines; the build step now prints `TEXTURES:`/`AUDIO:` as annotations and dumps the project's byte composition per extension, so the next run states plainly where the 9 GB is and whether compression stuck. |
| `47042158337` | **M3/M4 attempt 2** | **success (1h27m)** | The texture pass finally took effect and proves itself: `TEXTURES: scanned=3775 changed=3775 excluded=5 maxSize=2048 elapsed=791.7s verify=ok` - every texture asset got an Android ETC2 override that survived the round trip (the sample re-read is what makes that claim safe). Artifact `chickenwar-apk-run28`, **2,720,229,433 bytes**. Partial composition report: `png 4997M | none 3040M | asset 741M | unity 157M | wav 69M | pcm 25M`. The APK only fell ~40 MB, so the winning lever is not texture format: `report.summary.totalSize` (9.07 GB) counts uncompressed intermediates, and the remaining payload has to be identified from the APK itself. Added in the next revision: `unzip -l` composition annotations (MB per top-level entry plus the ten largest entries), explicit IL2CPP **Release** C++ for the device and GPU skinning - both pure performance wins with no gameplay risk. |
| `47053377942` | **M3/M4 attempt 3** | **success (1h55m)** | `unzip -l` finally names the payload: **`assets 5601 MB`**, `lib 60 MB`, `classes.dex 6 MB`, everything else ~0. APK `chickenwar-apk-run29` = 2,720,228,765 bytes, i.e. *identical* to the previous build (668 bytes apart) even though the texture pass verified 3775 ETC2 overrides - so those images do not travel as imported textures, they travel as image data, and importer settings cannot touch them. The source tree's PNGs alone are 4997 MB, which matches. Conclusion: the only lever that moves the APK is the images on disk. New step runs `tools/android/png_shrink.py` before Unity starts: Lanczos downscale above 2048 px, maximum-deflate re-encode, 16-bit/float images untouched, lightmaps/cookies/terrain splat maps excluded, 20-minute budget, and it reports saved MB plus the ten largest survivors. Also in this build: explicit IL2CPP **Release** C++ and GPU skinning. |
| `47070048077` | **M4 attempt 4** | **success (1h46m)** | `chickenwar-apk-run30` 2,720,472,970 B. PNG rewrite ran: 1292 files scanned, 472 shrunk, **419 MB off disk**, 1205 s - and the APK grew by 244 KB with `assets` still at 5601 MB. Together with the texture pass having no effect either, that proves both project-side passes are aimed at a tree that is not the payload. Added an inventory step (StreamingAssets/Resources/extension sizes before the build) and `apk_breakdown.py` (folder + file sizes parsed out of `unzip -l`) so the next build names the 5.6 GB instead of guessing. **Device test found two real bugs:** (1) the overlay drew over the game's own screens - FIRE sat exactly on DEPLOY, so the deployment screen could not be left; (2) flat IMGUI rectangles with wrapping labels looked nothing like the game's HUD ("RELO AD", "SPRIN T"). |
| `47107942248` | **M3/M4 attempt 4** | **success (1h48m)** | `chickenwar-apk-run32` 2,720,478,055 B. Diagnostics inside the APK (log ring buffer -> `chickenwar-diag.txt`, three-finger overlay, Deploy/Route/Generat/Loadout field probes). The gate hunt came back **negative and informative**: `'Preparing routes'` is not in the decompiled sources nor in any of the 113 managed assemblies (`strings` scan), so the label is data, not code. `NAVMESH: NavMesh=118 NavMeshData=9 NavMeshSurface=0` - the game builds paths itself. |
| `47128752880` | **M3 attempt 5** | **failed (compile)** | `CS0117: 'ScreenOrientation' does not contain a definition for 'SensorLandscape'` - landscape lock would not compile; Unity spells it `AutoRotation` with the landscape flags allowed. Fixed in `52eba61`. |
| `47133240530` | **M3 attempt 6** | **failed after a good build** | Unity logged `BUILD RESULT: Succeeded size=8343020776` and the step then died on `TEXTURE_SUMMARY=$(grep -a -m1 "TEXTURES: scanned" ...)`: the new `TEXTURE_PASS=false` switch means that line is never printed, and GitHub's bash runs with `-e -o pipefail`. The APK existed and was never uploaded. All grep-in-substitution now tolerates no match, and Verify/Upload run under `if: always()` so a finished build is never lost to a log line again. Post-export scan: `NAVMESH DATA: assets=1 scenes_mentioning_navmesh=5` - navigation data **does** exist in the reconstruction, which weakens the missing-NavMesh theory. |
| `47148430094` | **M3 attempt 7 (control)** | **success (58m)** | `chickenwar-apk-run35` 2,775,956,149 B with `TEXTURE_PASS=false` and `PNG_PASS=false`: identical code, AssetRipper's content untouched. This is the deploy A/B - if it deploys, the ETC2 pass broke a data texture; if it stalls, the passes are innocent. Composition changed in the opposite direction to intuition: assets **4840 MB** (vs 5601 MB with the texture pass on) while the APK grew - ETC2 RGBA8 at 2048 with mips can be *larger* than the PNG it replaces, and the compressed data then packs smaller. |
| `47245665704` | **M3 attempt 9** | **success (1h15m)** | `chickenwar-apk-run38` 2,775,974,074 B. **Deployment works.** With `TEXTURE_PASS=false` / `PNG_PASS=false` the game deploys normally, so the stall at 'Preparing routes...' was caused by my own content passes - most likely the PNG downscale, which would corrupt any mask or heightmap the route builder samples. The label itself is still unexplained: the raw byte scan of the whole project finds 'Preparing' only in `netstandard.dll` / `System.Transactions.dll` (`PreparingEnlistment`), so the on-screen string is composed at runtime. |
| `47299333704` | **M3 attempt 11** | **success (1h14m)** | `chickenwar-apk-run42` **2,775,952,238 B** (`mobile-v28`). Both direction bugs and the whole performance instrumentation land together: camera and stick now have four independent signs (the shared flag was why fixing the camera inverted the stick), controls are drawn as generated anti-aliased discs on two thumb arcs inside the safe area instead of boxes in a row, and the log carries a `perf:` line every two seconds with batches, set-pass, triangles, texture memory, GC and the exact settings in force. Two compile failures on the way: bare `Type` (CS0103) and `ProfilerRecorder` guessed into `UnityEngine.Profiling` (CS0234) - the second is now looked up by reflection so a namespace guess can never cost a build again. |

### M3 - touch controls (why there were none, and the fix)

| (M3 work, commit `touch-v11`) | M3 touch controls | **ready to build** | New step 21 stages `tools/touchcontrols/ChickenwarTouchControls.cs` into `Assets/TouchControls/` so it compiles into Unity's own `Assembly-CSharp` (no game assembly is patched). At `AfterSceneLoad` it creates a virtual `Keyboard` and `Mouse` **only if the real ones are missing**, then drives them from the touchscreen: left thumb area = analog stick -> W/A/S/D (+arrow keys), the rest of the screen = drag -> mouse delta (look), bottom-right = FIRE / AIM / JUMP / SPRINT / CROUCH / RELOAD / USE / LIGHT with MENU top-right. Events go in through `InputSystem.QueueStateEvent` (mouse position + buttons, keyboard state), so the game sees ordinary device input. Drawing is IMGUI (`OnGUI`) - no canvas, no EventSystem, no uGUI dependency, and legacy `Input` is never used. Any exception disables the overlay once instead of spamming per frame. |


### M3/M4 mobile pass (pipeline revision `mobile-v13`)

**Camera threw no rotation.** The first overlay moved the virtual mouse *position* and assumed the Input System would derive `Mouse.delta`. It does not - `delta` is a `MouseState` field that the native backend fills in, so a synthesised mouse has to set it. `MouseState` is now queued every frame with `position`, `delta`, `scroll` and the button bits, which is exactly what the game's `BCKeyInput.Look` polls (`delta * 0.075`). Swipe-to-look now runs continuously while the finger is down, is clamped per frame (no jumps), has a small deadzone (no jitter) and an optional invert.

**Controls rework, second pass** (`tools/touchcontrols/ChickenwarTouchControls.cs`, `mobile-v17`): the overlay is now *gated* rather than always-on, and the game's own UI always wins a tap:

- **Menu gate.** Every 0.35 s the layer looks for the game's own buttons (`Resources.FindObjectsOfTypeAll<Button>` filtered to active canvases, labels cached per button) and treats the screen as a menu when it reads one of its words - `DEPLOY`, `MAIN MENU`, `SETTINGS`, `LOADOUT`, `DEPLOYMENT`, `BACK`, `RESUME`. Counting buttons is only a secondary hint and requires an unlocked cursor, so a busy HUD can never hide the controls. No menu, no overlay: the FIRE-on-DEPLOY overlap is structurally impossible now.
- **Tap pass-through.** A touch that lands on any active `Selectable` is handed to the game instead of claimed - the virtual mouse is parked on that point with the left button held, so DEPLOY, the loadout sliders and the language switches work with a finger. The question asked is "is there a button under this finger", not "do we think a menu is open", so a wrong gate costs a wasted tap rather than a stuck screen.
- **Settings inside the game's menu.** The floating gear button is gone. The layer hooks the game's own SETTINGS button and, when its panel appears, appends rows built from the panel's own font: sensitivity, stick size, invert, hide controls, FPS counter, LOW/MED/HIGH. If the panel cannot be identified (a TMP-only menu, or no font), the rows are not created at all rather than created invisibly, and a two-finger hold in the top-left corner opens the plain fallback panel.
- **Looks like the game, not like a prototype.** Buttons are dark translucent rectangles with 1 px borders and dim uppercase labels that sit back until held; labels are short (`RLD`, `CRC`, `SPR`, `LGT`) with `wordWrap = false`, so nothing wraps into "RELO AD" again. The FPS counter is off by default and lives in the bottom-left corner when enabled. Buttons are laid out in two arcs at the bottom-right sized from `min(width, height)` so they adapt to aspect ratio.

**Controls rework** (`tools/touchcontrols/ChickenwarTouchControls.cs`):
* every finger gets a stable role the moment it lands - move, look or button - so stick and camera never fight and a button press can never rotate the camera;
* gameplay buttons are *holds* re-applied each frame, panel buttons are *taps* applied once (a stuck-key bug in the previous version kept `Space`/`C`/`R` pressed forever);
* left stick with a fixed origin (stable diagonals) plus arrow keys, right side drag for look, FIRE/AIM/JUMP/SPRINT/CROUCH/RELOAD/USE/LIGHT, all sized from `min(width,height)` so any aspect ratio works;
* settings panel (gear): look sensitivity, stick size, invert Y, graphics preset, hide controls - persisted in `PlayerPrefs`;
* an FPS readout, and the whole layer stays dormant when a real keyboard and mouse are present, so PC controls are preserved;
* no per-frame allocations in the hot path (cached sets/lists), because IL2CPP's Boehm GC turns garbage into visible hitches.

**Performance**: `vSyncCount = 0`, 60 fps target, MSAA off, realtime reflection probes off, soft particles off, LOD bias 1, `Screen.sleepTimeout = NeverSleep`. Three presets - Low (70 % render scale, no shadows, half-res textures), Medium (85 %, hard shadows @30 m), High (native, soft shadows @45 m) - switchable in game and remembered.

**Textures** (`tools/android/TextureOptimizer.cs`, staged into `Assets/Editor`): rewrites Android import settings once before the build - ETC2 RGBA8, 2048 px cap, mipmaps for 3D textures only - while excluding lightmaps, cookies, terrain splat/control maps and Editor assets. A 30-minute budget terminates the pass early and leaves the rest untouched, so the build always wins. Expected effect: APK far below 2.78 GB and much lower texture bandwidth. Rollback is a single env change (`TEXTURE_MAX_SIZE`, `TEXTURE_BUDGET_SECONDS`).

### Caching (added 2026-12-02, pipeline revision `cache-v8`)

Measured from run `46853077994` (step timings via the Actions API): the reconstruction half of the job is cheap - `Install Unity and Android support` 2.2 min thanks to `cache-installation: true` (Unity 6 editor *and* its Android module, i.e. the SDK/NDK/OpenJDK under `PlaybackEngines/AndroidPlayer`, are already cached), `AssetRipper export` 3.6 min, archive fetch 0.5 min, everything else seconds - while `Build Android APK on host` dominates at 59.6 min.

What is now cached:

| Cache | Paths | Key |
| --- | --- | --- |
| Toolchain (`actions/cache@v4`) | `~/.gradle/caches`, `~/.gradle/wrapper`, `~/.nuget/packages`, `~/.cache/unity3d` | `toolchain-<os>-<unity-version>-v1-<run_id>`, restored by prefix |
| AssetRipper archive | `~/.cache/assetripper` | `assetripper-linux-x64-2.0.0` |
| Unity project (`actions/cache/restore` + `save`) | `game/Library/ShaderCache`, `game/Library/PlayerScriptAssemblies` | `unity-project-<os>-<unity-version>-<arch>-v1-<run_id>`, restored by prefix, saved even on failure |

Deliberately **not** cached: credentials and Unity licence files (never), the 9 GB exported asset tree and `Library/Bee` IL2CPP artefacts (together they exceed the 10 GB per-repository cache budget and would evict the Unity installation, which is the most valuable entry), APKs, and any incomplete output.


### Strategy change after `46680745755`: game code as DLL, not decompiled C#

Unity resolves a `MonoBehaviour` in a precompiled assembly by
`{fileID: MD4(namespace + class), guid: MD5(assembly file name)}`
(source-verified in `AssetRipper.Export.UnityProjects/Scripts/ScriptHashing.cs`:
`CalculateScriptFileID` ignores the assembly, `CalculateAssemblyGuid` hashes the file name).
AssetRipper's `ScriptExportMode.DllExportWithoutRenaming` therefore writes the
**original `Assembly-CSharp*.dll` into `Assets/Plugins`** and keeps every scene/prefab
reference valid — no decompilation, no compile errors, and IL2CPP converts the managed
game code for ARM64 exactly like the shipped Windows build does.

- `AssetRipper.Settings.json` (next to the AssetRipper binary) sets `ScriptExportMode: 3`.
- Unity reserves the predefined assembly name `Assembly-CSharp`, so `tools/AsmRename`
  (Mono.Cecil) renames the identity to `AssemblyCSharp`, rewrites `AssemblyReferences`,
  and renames the DLL + `.dll.meta` **keeping the GUID** so no script reference is lost.
- The M0 gate now fails fast if the log does not say
  `ScriptExportMode: DllExportWithoutRenaming`.
- Known trade-off for M3: with the game code compiled we cannot patch its C# in place;
  touch controls will have to be an added runtime overlay that feeds synthetic input.

### Milestones
- [x] **M0** — reconstruction + disk/inventory verified (DRY_RUN "true") — run `46677104166`
- [x] **M1** — compiles and produces an ARM64 APK — run `46902597431` (2.78 GB artifact)
- [x] **M2** — Android compatibility fixes: obfuscated metadata (AsmFix), GLES3-only shaders, zip64 payload, fd limit, bundle version
- [~] **M3** — touch controls: virtual Keyboard/Mouse + on-screen stick/buttons, built in run `47006507724`, awaiting device test
- [x] **M4 (partly)** — APK verified by the user on a Snapdragon 8 Gen 3: installs, launches, renders; size 2.78 GB (texture compression is a later optimisation)

## GitHub credential incident (2026-12-01, resolved)

`git push` and authenticated `gh` calls failed from ~23:34 UTC with
`fatal: could not read Username for 'https://github.com'` / `Requires authentication`
(the sandbox token had become a 24-character placeholder). The user reconnected GitHub in
Arena; pushes work again.

Side effect worth knowing: the sandbox was re-cloned during the outage, so the local `.git`
had only `Initial commit`. The working tree survived intact and the branch was re-attached
to the pushed tip `13b20a0` with `git reset --mixed`, keeping the newest files. No work was
lost and no history was rewritten.

## Pending / Next Steps
- [~] Reconstruct Unity `6000.0.67f1` project structure inside the runner (never committed, never published).
- [ ] Implement touchscreen controls / Android input adaptation for `Unity.InputSystem`.
- [ ] Configure GitHub repository secrets (`UNITY_LICENSE` or `UNITY_EMAIL` & `UNITY_PASSWORD`) for automated Unity Android builds.
- [ ] Run `Unity Android APK Build` workflow and verify debug APK artifact.
