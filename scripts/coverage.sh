#!/usr/bin/env bash
# Runs every test project with code coverage, merges the reports and enforces the coverage gate:
# 100% line and branch coverage for the gated assemblies (Dude.Sdk, Dude.Core, Dude.Sql, Dude.Tools).
#   scripts/coverage.sh [--no-gate | --all] [project-filter]
# DUDE_TEST_BATCHES=N runs Dude.App.Tests as N test processes (contiguous runs of the sorted classes, cut between areas) to keep memory low.
# --all gates every assembly under src/ that the tests load (App, drivers, plugins, desktop too) and prints each one's
# numbers; it is not yet part of scripts/ci-local.sh.
set -euo pipefail
cd "$(dirname "$0")/.."
GATE=1
ALL=0
if [[ "${1:-}" == "--no-gate" ]]; then GATE=0; shift; fi
if [[ "${1:-}" == "--all" ]]; then ALL=1; shift; fi
FILTER="${1:-}"
OUT=coverage
# A failing test run does not stop the others: every project and batch runs, so one run shows every failure and the
# whole coverage; the script fails at the end.
FAILED=()
rm -rf "$OUT" && mkdir -p "$OUT/raw"
dotnet tool restore >/dev/null

for project in tests/*.Tests/; do
  name=$(basename "$project")
  [[ -f "$project/$name.csproj" ]] || continue
  [[ -n "$FILTER" && "$name" != *"$FILTER"* ]] && continue
  echo "==> $name"
  # Test projects that ship their own ICU (SqlClient refuses invariant globalization) run with globalization on, even
  # where the machine sets DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1; the dotnet CLI itself keeps the machine's setting.
  envargs=()
  grep -q "Microsoft.ICU.ICU4C.Runtime" "$project/$name.csproj" && envargs=(-e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0)
  batches=${DUDE_TEST_BATCHES:-1}
  [[ $name == Dude.App.Tests ]] || batches=1
  if [[ $batches -le 1 ]]; then
    dotnet test --project "$project" "${envargs[@]}" --coverage --coverage-output-format cobertura \
      --coverage-settings coverage.config --coverage-output "$PWD/$OUT/raw/$name.cobertura.xml" \
      --report-trx --report-trx-filename "$name.trx" --results-directory "$PWD/$OUT/trx" --no-progress || FAILED+=("$name")
    continue
  fi
  # A large UI suite runs as several test processes, each with a share of the classes, so the peak memory stays low;
  # their coverage reports are merged below like any other project's, and every class is run exactly once.
  dotnet build "$project" -m:2 -v q -nologo > /dev/null
  exe="$project/bin/Debug/net10.0/$name"
  mapfile -t classes < <("$exe" -list classes 2>/dev/null | grep -E '^Dude\.' | sort)
  [[ ${#classes[@]} -gt 0 ]] || { echo "No test classes found in $name"; exit 1; }
  # Each batch holds whole areas (the first word of the class name: Explorer…, QueryConsole…, MySql… with MariaDb…),
  # balanced by class count, so an area's UI and unit test classes share a process. Cobertura has no identity for a
  # line's branches: two halves of a line covered in different processes would merge as half covered.
  mapfile -t plan < <(python3 - "$batches" "${classes[@]}" <<'PY'
import re, sys
count, classes = int(sys.argv[1]), sys.argv[2:]
aliases = {"Maria": "My"}  # MariaDB's tests run the MySQL code
def area(c):
    word = re.findall(r"[A-Z][a-z0-9]*", c.rsplit(".", 1)[-1])[0]
    return aliases.get(word, word)
areas = {}
for c in classes:
    areas.setdefault(area(c), []).append(c)
sizes = [0] * count
for group in sorted(areas.values(), key=len, reverse=True):  # largest areas first, each to the smallest batch so far
    batch = sizes.index(min(sizes))
    sizes[batch] += len(group)
    for c in group:
        print(batch, c)
PY
)
  for ((b = 0; b < batches; b++)); do
    args=()
    listed=()
    for line in "${plan[@]}"; do if [[ ${line%% *} == "$b" ]]; then args+=(--filter-class "${line#* }"); listed+=(-class "${line#* }"); fi; done
    [[ ${#args[@]} -gt 0 ]] || continue
    expected=$("$exe" -list tests "${listed[@]}" 2>/dev/null | grep -c '^Dude\.' || true)
    echo "  batch $((b + 1))/$batches: $(( ${#args[@]} / 2 )) classes, $expected tests"
    # The test platform has (rarely) ended a batch with one test neither run nor reported, which leaves the lines only
    # it covers uncovered: a batch whose results fall short of its tests runs once more.
    for attempt in 1 2; do
      ok=1
      # The classes of a batch run one after another: run side by side under coverage, one test's result was lost
      # (a different one each time) and another failed that passes alone; in turn it costs about a tenth more time.
      dotnet test --project "$project" --no-build "${envargs[@]}" "${args[@]}" --parallel none --coverage --coverage-output-format cobertura \
        --coverage-settings coverage.config --coverage-output "$PWD/$OUT/raw/$name-$b.cobertura.xml" \
        --report-trx --report-trx-filename "$name-$b.trx" --results-directory "$PWD/$OUT/trx" --no-progress || ok=0
      reported=$(grep -o '<Counters total="[0-9]*"' "$OUT/trx/$name-$b.trx" 2>/dev/null | grep -o '[0-9]*' || echo 0)
      [[ $reported -lt $expected && $attempt == 1 ]] || break
      echo "  batch $((b + 1)): $reported of $expected tests reported; running it again"
    done
    [[ $ok == 1 && $reported -ge $expected ]] || FAILED+=("$name batch $((b + 1))")
  done
done

dotnet tool run reportgenerator -reports:"$OUT/raw/*.cobertura.xml" -targetdir:"$OUT" \
  -reporttypes:"Html;TextSummary;Cobertura;JsonSummary" -verbosity:Warning >/dev/null
head -14 "$OUT/Summary.txt"
if [[ ${#FAILED[@]} -gt 0 ]]; then
  echo "Test runs with failures: ${FAILED[*]}"
fi

if [[ $GATE == 1 ]]; then
  python3 - "$OUT/Summary.json" "$ALL" <<'PY'
import json, re, sys
data = json.load(open(sys.argv[1]))
gated = re.compile(r"^Dude(\..+)?$") if sys.argv[2] == "1" else re.compile(r"^Dude\.(Sdk|Core|Sql|Tools)$")
failed = False
for asm in data.get("coverage", {}).get("assemblies", []):
    if not gated.match(asm["name"]):
        continue
    line, branch = asm["coverage"], asm.get("branchcoverage") or 100
    print(f"{asm['name']}: line={line}% branch={branch}%")
    if line < 100 or branch < 100:
        failed = True
if failed:
    print("Coverage gate failed: 100% line and branch coverage is required for "
          + ("every assembly under src/." if sys.argv[2] == "1" else "Dude.Sdk/Core/Sql/Tools."))
    sys.exit(1)
print("Coverage gate passed.")
PY
fi
[[ ${#FAILED[@]} -eq 0 ]] || exit 1
