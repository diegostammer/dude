#!/usr/bin/env bash
# Runs the PostgreSQL driver tests against every supported server version, one container at a time.
#   scripts/pg-matrix.sh [version ...]      (default: all versions below)
# Results go to artifacts/pg-matrix.md; the script fails if any version fails. 9.1 is the oldest version with an image.
set -euo pipefail
cd "$(dirname "$0")/.."
VERSIONS=("$@")
[[ ${#VERSIONS[@]} -gt 0 ]] || VERSIONS=(9.1 9.2 9.3 9.4 9.5 9.6 10 11 12 13 14 15 16 17 18)
dotnet build tests/Dude.Drivers.PostgreSql.Tests -v q -nologo > /dev/null
mkdir -p artifacts
report=artifacts/pg-matrix.md
{ echo "| PostgreSQL | Tests | Result |"; echo "|---|---|---|"; } > "$report"
failed=0
for v in "${VERSIONS[@]}"; do
  # Alpine images start at 9.6; older versions only have Debian-based tags (8.4 and 9.0 are no longer published).
  image="postgres:$v-alpine"
  docker image inspect "$image" > /dev/null 2>&1 || docker pull -q "$image" > /dev/null 2>&1 || image="postgres:$v"
  echo "==> $image"
  log=$(DUDE_TEST_PG_IMAGE="$image" timeout 1200 dotnet test --project tests/Dude.Drivers.PostgreSql.Tests --no-build 2>&1 || true)
  docker ps -q --filter name=dude-test-pg | xargs -r docker rm -f > /dev/null  # a timed-out run leaves its container
  total=$(grep -oE "total: [0-9]+" <<< "$log" | tail -1 | grep -oE "[0-9]+" || echo 0)
  ok=$(grep -oE "succeeded: [0-9]+" <<< "$log" | tail -1 | grep -oE "[0-9]+" || echo 0)
  if [[ "$total" -gt 0 && "$total" == "$ok" ]]; then result=pass; else result=FAIL; failed=1; grep -E "^failed" <<< "$log" || true; fi
  echo "| $v | $ok/$total | $result |" >> "$report"
done
cat "$report"
exit $failed
