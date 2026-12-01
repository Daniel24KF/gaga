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

## Pending / Next Steps
- [ ] Reconstruct Unity `6000.0.67f1` project structure (keeping proprietary assets private, outside the public GitHub repo).
- [ ] Implement touchscreen controls / Android input adaptation for `Unity.InputSystem`.
- [ ] Configure GitHub repository secrets (`UNITY_LICENSE` or `UNITY_EMAIL` & `UNITY_PASSWORD`) for automated Unity Android builds.
- [ ] Run `Unity Android APK Build` workflow and verify debug APK artifact.
