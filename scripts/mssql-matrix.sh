#!/usr/bin/env bash
# Runs the SQL Server driver tests against every supported SQL Server version, one container at a time.
#   scripts/mssql-matrix.sh [image ...]      (default: all images below)
# Results go to artifacts/mssql-matrix.md (failure details to artifacts/mssql-matrix/<image>.log); the script fails if
# any image fails. Skipped tests (a feature the version lacks) do not count as failures. Each container is capped at
# 1.5 GB (MSSQL_MEMORY_LIMIT_MB in the fixture); the images are large (1.5-2.5 GB each); ci-local.sh runs 2017 and 2025, or every image with --full-matrix.
set -euo pipefail
cd "$(dirname "$0")/.."
export MSBUILDDISABLENODEREUSE=1 DOTNET_gcServer=0
unset DUDE_TEST_MSSQL_SERVER DUDE_TEST_MSSQL_CERT DUDE_TEST_MSSQL_PASSWORD  # the fixture starts its own container
IMAGES=("$@")
[[ ${#IMAGES[@]} -gt 0 ]] || IMAGES=(mcr.microsoft.com/mssql/server:2017-latest mcr.microsoft.com/mssql/server:2019-latest
  mcr.microsoft.com/mssql/server:2022-latest mcr.microsoft.com/mssql/server:2025-latest)
dotnet build tests/Dude.Drivers.SqlServer.Tests -m:2 -v q -nologo > /dev/null
mkdir -p artifacts/mssql-matrix
report=artifacts/mssql-matrix.md
{ echo "| Image | Server | Passed | Skipped | Failed | Result |"; echo "|---|---|---|---|---|---|"; } > "$report"
failed=0
for image in "${IMAGES[@]}"; do
  echo "==> $image"
  docker image inspect "$image" > /dev/null 2>&1 || docker pull -q "$image" > /dev/null
  # SqlClient refuses invariant globalization: the tests ship ICU and switch it back on.
  log=$(DUDE_TEST_MSSQL_IMAGE="$image" timeout 2400 dotnet test --project tests/Dude.Drivers.SqlServer.Tests --no-build \
    -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0 2>&1 || true)
  docker ps -aq --filter name=dude-test-ms- | while read -r id; do  # a timed-out run leaves its container
    name=$(docker inspect --format '{{.Name}}' "$id"); [[ "$name" =~ ^/dude-test-ms-[0-9a-f]+$ ]] && docker rm -f "$id" > /dev/null || true
  done
  echo "$log" > "artifacts/mssql-matrix/${image//[:\/]/-}.log"
  count() { grep -oE "$1: [0-9]+" <<< "$log" | tail -1 | grep -oE "[0-9]+" || echo 0; }
  total=$(count total); ok=$(count succeeded); skipped=$(count skipped); bad=$(count failed)
  server=$(grep -oE "SQL Server [0-9]+\.[0-9.]+" <<< "$log" | head -1 || true)
  if [[ "$total" -gt 0 && "$bad" == 0 ]]; then result=pass; else result=FAIL; failed=1; grep -E "^failed" <<< "$log" || true; fi
  echo "| $image | ${server:-${image##*:}} | $ok/$total | $skipped | $bad | $result |" >> "$report"
done
cat "$report"
exit $failed
