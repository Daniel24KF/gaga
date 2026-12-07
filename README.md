# gaga — CHICKENWAR Android Port

Automated CI/CD pipeline for the CHICKENWAR Android port using free GitHub-hosted standard runners (`ubuntu-latest`).

## GitHub Actions Workflows

1. **CI Validation & Project Inspection** (`.github/workflows/ci-validation.yml`)
   - Triggers on push (ignoring `PROGRESS.md`), pull requests, manual dispatch, and weekly schedule.
   - Validates Bash scripts (`bash -n`, `shellcheck`), Python scripts (`py_compile`), project structure (`scripts/inspect_project.py`), dependencies (`scripts/check_dependencies.sh`), and Android build configuration (`scripts/validate_android_config.py`).
   - Uploads validation logs as workflow artifacts.

2. **Unity Android APK Build** (`.github/workflows/unity-android-build.yml`)
   - Triggers on push to `Assets/**`, `Packages/**`, `ProjectSettings/**`, or via manual `workflow_dispatch`.
   - Checks that `ProjectSettings/ProjectVersion.txt` and Unity license secrets (`UNITY_LICENSE` or `UNITY_EMAIL` / `UNITY_PASSWORD`) are present before attempting a build.
   - Caches Unity `Library/` to speed up builds, compiles a debug APK, verifies the `.apk` file exists, and uploads both the APK and build logs as artifacts.

## Retrieving Built APKs

1. Open the **Actions** tab in the GitHub repository.
2. Select a completed **Unity Android APK Build** workflow run.
3. Scroll to **Artifacts** at the bottom of the run summary.
4. Download `chickenwar-android-<build_type>-<date>-run<number>`.
