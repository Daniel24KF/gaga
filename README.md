# gaga — CHICKENWAR Android port

This branch contains the existing CHICKENWAR reconstruction and Android APK build
pipeline, together with the optimizer and the current optimization report.

The `.github/workflows/phase3-apk.yml` workflow reconstructs the project from the
Windows game archive stored in Drive and builds an Android APK with Unity. It needs
the existing Drive and Unity credentials configured as GitHub Actions secrets.
The project itself is generated during the build; the decompiled source is not the
source compiled into the APK. The companion CI workflow checks the repository tools.

See [OPTIMIZATION_REPORT.md](OPTIMIZATION_REPORT.md) for scan coverage, known
limitations, and build and device-test status. GitHub Actions artifacts in this public
repository are publicly downloadable while retained.
