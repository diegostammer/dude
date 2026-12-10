#!/usr/bin/env bash
# Runs the MySQL driver tests against every supported MySQL and MariaDB version, one container at a time.
#   scripts/mysql-matrix.sh [image ...]      (default: all images below)
# Results go to artifacts/mysql-matrix.md (failure details to artifacts/mysql-matrix/<image>.log); the script fails if
# any image fails. Skipped tests (a feature the version lacks) do not count as failures.
set -euo pipefail
cd "$(dirname "$0")/.."
export MSBUILDDISABLENODEREUSE=1 DOTNET_gcServer=0
IMAGES=("$@")
[[ ${#IMAGES[@]} -gt 0 ]] || IMAGES=(mysql:5.5 mysql:5.6 mysql:5.7 mysql:8.0 mysql:8.4 mysql:9 mariadb:5.5 mariadb:10.3 mariadb:10.6 mariadb:10.11 mariadb:11)
dotnet build tests/Dude.Drivers.MySql.Tests -m:2 -v q -nologo > /dev/null
mkdir -p artifacts/mysql-matrix
report=artifacts/mysql-matrix.md
{ echo "| Image | Server | Passed | Skipped | Failed | Result |"; echo "|---|---|---|---|---|---|"; } > "$report"
failed=0
for image in "${IMAGES[@]}"; do
  echo "==> $image"
  docker image inspect "$image" > /dev/null 2>&1 || docker pull -q "$image" > /dev/null
  log=$(DUDE_TEST_MYSQL_IMAGE="$image" timeout 1800 dotnet test --project tests/Dude.Drivers.MySql.Tests --no-build 2>&1 || true)
  docker ps -aq --filter name=dude-test-my | xargs -r docker rm -f > /dev/null  # a timed-out run leaves its container
  echo "$log" > "artifacts/mysql-matrix/${image//[:\/]/-}.log"
  count() { grep -oE "$1: [0-9]+" <<< "$log" | tail -1 | grep -oE "[0-9]+" || echo 0; }
  total=$(count total); ok=$(count succeeded); skipped=$(count skipped); bad=$(count failed)
  server=$(docker image inspect "$image" --format '{{range .Config.Env}}{{println .}}{{end}}' | grep -E '^(MYSQL|MARIADB)_VERSION=' | head -1 | cut -d= -f2 || true)
  if [[ "$total" -gt 0 && "$bad" == 0 ]]; then result=pass; else result=FAIL; failed=1; grep -E "^failed" <<< "$log" || true; fi
  echo "| $image | ${server:-?} | $ok/$total | $skipped | $bad | $result |" >> "$report"
done
cat "$report"
exit $failed
