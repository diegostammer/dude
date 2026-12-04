#!/usr/bin/env bash
# Runs every test project with code coverage, merges the reports and enforces the coverage gate:
# 100% line and branch coverage for the gated assemblies (Dude.Sdk, Dude.Core, Dude.Sql, Dude.Tools).
#   scripts/coverage.sh [--no-gate | --all] [project-filter]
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
rm -rf "$OUT" && mkdir -p "$OUT/raw"
dotnet tool restore >/dev/null

for project in tests/*.Tests/; do
  name=$(basename "$project")
  [[ -f "$project/$name.csproj" ]] || continue
  [[ -n "$FILTER" && "$name" != *"$FILTER"* ]] && continue
  echo "==> $name"
  dotnet test --project "$project" --coverage --coverage-output-format cobertura \
    --coverage-settings coverage.config --coverage-output "$PWD/$OUT/raw/$name.cobertura.xml" \
    --report-trx --report-trx-filename "$name.trx" --results-directory "$PWD/$OUT/trx" --no-progress
done

dotnet tool run reportgenerator -reports:"$OUT/raw/*.cobertura.xml" -targetdir:"$OUT" \
  -reporttypes:"Html;TextSummary;Cobertura;JsonSummary" -verbosity:Warning >/dev/null
head -14 "$OUT/Summary.txt"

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
