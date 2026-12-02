# Building DUDE from source

DUDE is free software (GPL-3.0-or-later). Every release also publishes a source tarball
(`dude-<version>-src.tar.gz`, made with `git archive`), which builds the same way as a clone.

## Requirements

- .NET SDK 10 (see `global.json`); nothing else for a plain build.
- Linux, to run the app: the X11 libraries `libx11-6 libice6 libsm6 libfontconfig1` and ICU.
- Packaging only: Python 3; `scripts/tools.sh` downloads nfpm and appimagetool into `.tools/`.

## Build, test and run

```sh
dotnet build Dude.slnx
scripts/coverage.sh                 # all tests, coverage report and the 100% gate for the core libraries
dotnet run --project src/Dude.Desktop
dotnet run --project src/Dude.Desktop -- --screenshot shot.png   # render the window to a PNG and exit
```

## Packages

```sh
packaging/build.sh linux-x64        # .tar.gz, .deb, .rpm, Arch .pkg.tar.zst, AppImage
packaging/build.sh linux-arm64
packaging/build.sh win-x64          # .zip and -portable.zip (win-x86, win-arm64 too)
packaging/build.sh osx-arm64        # DUDE.app in a .zip, and a .dmg when run on macOS (osx-x64 too)
packaging/build.sh linux-x64 --channel preview   # installs side by side with the stable channel
```

The Windows installer (Velopack), the Flatpak and the Arch package check are built in CI
(`.github/workflows/ci.yml`). `scripts/release-manifests.py <version>` fills the winget, Scoop,
Chocolatey, Homebrew and AUR manifests with the release checksums.

## Local CI

`scripts/ci-local.sh` runs everything that can run on a Linux machine: format check, build with
analysers, all tests with the coverage gate, the feature traceability gate, Linux packaging and
package checks, and a real launch that saves a screenshot.
