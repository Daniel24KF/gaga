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

## Pending / Next Steps
- [ ] Add Unity project files (`Assets/`, `Packages/`, `ProjectSettings/ProjectVersion.txt`) for CHICKENWAR Android port.
- [ ] Configure GitHub repository secrets (`UNITY_LICENSE` or `UNITY_EMAIL` & `UNITY_PASSWORD`) for automated Unity Android builds.
- [ ] Run `Unity Android APK Build` workflow and verify debug APK artifact.
