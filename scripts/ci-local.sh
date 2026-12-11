#!/usr/bin/env bash
# Local CI: everything that can run on a Linux workstation, in the same order as .github/workflows/ci.yml.
# The gate for every milestone PR. Heavy steps run one at a time (see the WSL resource limits).
#   scripts/ci-local.sh [--skip-packages] [--full-matrix]
# Database tests need a running Docker engine. The PostgreSQL, MySQL/MariaDB and SQL Server version matrices run a few
# versions by default (oldest, newest, some in between); --full-matrix runs every version (GitHub runs them all in parallel).
set -euo pipefail
cd "$(dirname "$0")/.."
SKIP_PACKAGES=0
FULL_MATRIX=0
for argument in "$@"; do
  case "$argument" in
    --skip-packages) SKIP_PACKAGES=1 ;;
    --full-matrix) FULL_MATRIX=1 ;;
    *) echo "unknown option $argument" >&2; exit 2 ;;
  esac
done
step() { printf '\n\033[1m==> %s\033[0m\n' "$*"; }
results=()
record() { results+=("$1|$2"); }

step "Format check"
dotnet format Dude.slnx --verify-no-changes --severity warn
record "Format" pass

step "Build (analysers, warnings are errors)"
dotnet build Dude.slnx -v q -nologo
record "Build" pass

step "PowerShell 7 and PowerShell Editor Services for the PowerShell editor tests"
scripts/fetch-powershell.sh
record "PowerShell test tools" pass

step "Tests with coverage (100% line and branch gate on every assembly)"
rm -rf artifacts/e2e   # the end-to-end coverage record is rebuilt by this run
export MSBUILDDISABLENODEREUSE=1 DOTNET_gcServer=0   # keep memory low on 16 GB machines
DUDE_TEST_BATCHES=${DUDE_TEST_BATCHES:-4} scripts/coverage.sh --all
record "Tests + coverage gate (all assemblies)" pass

step "End-to-end coverage (every control, command and setting operated by a user-level test)"
python3 scripts/e2e_coverage.py --enforce
record "E2E coverage gate" pass

step "PostgreSQL version matrix"
if [[ $FULL_MATRIX == 1 ]]; then scripts/pg-matrix.sh; else scripts/pg-matrix.sh 9.1 13 18; fi
record "PostgreSQL matrix ($([[ $FULL_MATRIX == 1 ]] && echo '9.1-18, all' || echo '9.1, 13, 18'))" pass
if [[ $FULL_MATRIX == 1 ]]; then scripts/mysql-matrix.sh; else scripts/mysql-matrix.sh mysql:5.5 mysql:8.4 mariadb:5.5 mariadb:11; fi
record "MySQL/MariaDB matrix ($([[ $FULL_MATRIX == 1 ]] && echo 'MySQL 5.5-9, MariaDB 5.5-11, all' || echo 'MySQL 5.5, 8.4, MariaDB 5.5, 11'))" pass
if [[ $FULL_MATRIX == 1 ]]; then scripts/mssql-matrix.sh; else scripts/mssql-matrix.sh mcr.microsoft.com/mssql/server:2017-latest mcr.microsoft.com/mssql/server:2025-latest; fi
record "SQL Server matrix ($([[ $FULL_MATRIX == 1 ]] && echo '2017, 2019, 2022, 2025' || echo '2017, 2025'))" pass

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

step "Feature traceability gate (M1-M4)"
# The results of this run, plus those of the last scripts/windows-live.sh run (the features only SQL Server on Windows
# shows: run it before this script when they changed).
trx=(--trx-dir coverage/trx)
[[ -d artifacts/windows-live/trx ]] && trx+=(--trx-dir artifacts/windows-live/trx)
python3 scripts/catalog/feature_report.py --milestone M1 --enforce "${trx[@]}"
python3 scripts/catalog/feature_report.py --milestone M2 --enforce "${trx[@]}"
python3 scripts/catalog/feature_report.py --milestone M3 --enforce "${trx[@]}"
python3 scripts/catalog/feature_report.py --milestone M4 --enforce "${trx[@]}"
record "Feature gates M1 + M2 + M3 + M4" pass

printf '\n| Check | Result |\n|---|---|\n'
for r in "${results[@]}"; do printf '| %s | %s |\n' "${r%%|*}" "${r##*|}"; done
