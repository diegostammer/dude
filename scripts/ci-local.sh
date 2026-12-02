#!/usr/bin/env bash
# Local CI: everything that can run on a Linux workstation, in the same order as .github/workflows/ci.yml.
# The gate for every milestone PR. Heavy steps run one at a time (see the WSL resource limits).
#   scripts/ci-local.sh [--skip-packages]
set -euo pipefail
cd "$(dirname "$0")/.."
SKIP_PACKAGES=0
[[ "${1:-}" == "--skip-packages" ]] && SKIP_PACKAGES=1
step() { printf '\n\033[1m==> %s\033[0m\n' "$*"; }
results=()
record() { results+=("$1|$2"); }

step "Format check"
dotnet format Dude.slnx --verify-no-changes --severity warn
record "Format" pass

step "Build (analysers, warnings are errors)"
dotnet build Dude.slnx -v q -nologo
record "Build" pass

step "Tests with coverage (100% gate on the core libraries)"
scripts/coverage.sh
record "Tests + coverage gate" pass

step "Translations: Serbian Latin is in sync with Serbian Cyrillic"
python3 -I scripts/i18n/sr_latn.py >/dev/null
git diff --quiet -- src/Dude.App/Localization/sr-Latn.json
record "sr-Latn in sync" pass

if [[ $SKIP_PACKAGES == 0 ]]; then
  step "Linux packages (x64 and arm64)"
  packaging/build.sh linux-x64
  packaging/build.sh linux-arm64
record "Packages linux-x64, linux-arm64" pass
  step "Windows packages (cross-published)"
  packaging/build.sh win-x64
record "Packages win-x64" pass

  step "Package checks"
  dotnet test --project tests/Dude.Packaging.Tests --report-trx --report-trx-filename Dude.Packaging.Tests.trx \
    --results-directory "$PWD/coverage/trx"
record "Package checks" pass

  step "Real launch from the AppImage with a screenshot"
  lib="$PWD/.tools/x11libs/usr/lib/x86_64-linux-gnu"
  [[ -d "$lib" ]] && export LD_LIBRARY_PATH="$lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
  home=$(mktemp -d)
  APPIMAGE_EXTRACT_AND_RUN=1 timeout 120 artifacts/packages/dude-*-x86_64.AppImage --config-dir "$home" --screenshot artifacts/screenshot-linux-x64.png
  rm -rf "$home"
  test -s artifacts/screenshot-linux-x64.png
record "Launch + screenshot (AppImage)" pass
fi

step "Feature traceability gate (M1)"
python3 scripts/catalog/feature_report.py --milestone M1 --enforce
record "Feature gate M1" pass

printf '\n| Check | Result |\n|---|---|\n'
for r in "${results[@]}"; do printf '| %s | %s |\n' "${r%%|*}" "${r##*|}"; done
