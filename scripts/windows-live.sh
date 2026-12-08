#!/usr/bin/env bash
# Runs the live tests that need SQL Server on Windows (DUDE_TEST_MSSQL_WINDOWS) against a Windows VM in VirtualBox,
# from WSL: the server-side tests from here over TCP, and the tests that must run on Windows itself (registry aliases,
# WMI, administrative shares, shared memory, Windows-only UI) inside the VM through VirtualBox guest control.
#   DUDE_WINDOWS_ENV=/path/to/file.env scripts/windows-live.sh [--wsl-only | --vm-only]
# The env file (kept outside the repository) sets:
#   SA_PASSWORD   the sa password of the VM's default instance (mixed authentication)
#   VM_NAME       the VirtualBox VM            VM_PASSWORD  its administrator's password
#   VM_ADMIN      optional, default Administrator: the account the tests run as in the VM (Windows authentication;
#                 BUILTIN\Administrators is sysadmin on the server)
#   WINDOWS_PORT  optional, default 14333: the host port forwarded to the VM's 1433
#   WINDOWS_TARGET_PORT  optional, default 14335: the host port forwarded to the VM's second, named instance (the
#                 multiserver target; same sa password); its tests skip when nothing answers there
# The host is the WSL default gateway (the Windows host), unless WINDOWS_HOST is set. The script skips, exiting 0 with
# a message, when the env file or the server is missing, and skips the VM part when the VM is not running. Logs, with
# the passwords masked, go to artifacts/windows-live/, and the WSL runs' test results to artifacts/windows-live/trx/,
# which the feature gate of scripts/ci-local.sh reads besides coverage/trx (the features only these tests show). See
# docs/building.md ("Live tests on Windows").
set -euo pipefail
cd "$(dirname "$0")/.."
export MSBUILDDISABLENODEREUSE=1 DOTNET_gcServer=0
MODE=both
for argument in "$@"; do
  case "$argument" in
    --wsl-only) MODE=wsl ;;
    --vm-only) MODE=vm ;;
    *) echo "unknown option $argument" >&2; exit 2 ;;
  esac
done
skip() { echo "windows-live: skipped: $*"; exit 0; }

[[ -n "${DUDE_WINDOWS_ENV:-}" ]] || skip "set DUDE_WINDOWS_ENV to the env file of the Windows test server."
[[ -f "$DUDE_WINDOWS_ENV" ]] || skip "no env file at $DUDE_WINDOWS_ENV."
# shellcheck disable=SC1090
. "$DUDE_WINDOWS_ENV"
[[ -n "${SA_PASSWORD:-}" ]] || skip "$DUDE_WINDOWS_ENV sets no SA_PASSWORD."
HOST=${WINDOWS_HOST:-$(ip route | awk '/^default/ {print $3; exit}')}
PORT=${WINDOWS_PORT:-14333}
timeout 5 bash -c "echo > /dev/tcp/$HOST/$PORT" 2> /dev/null || skip "no SQL Server answers at $HOST:$PORT (is the VM running?)."

TARGET_PORT=${WINDOWS_TARGET_PORT:-14335}

LOGS=artifacts/windows-live
TRX=$LOGS/trx
mkdir -p "$LOGS"
mask() { sed -e "s/$(printf '%s' "$SA_PASSWORD" | sed 's/[][\.*^$/]/\\&/g')/***/g" \
  ${VM_PASSWORD:+-e "s/$(printf '%s' "$VM_PASSWORD" | sed 's/[][\.*^$/]/\\&/g')/***/g"}; }
results=()
failed=0
# Records a run from its log: the totals of the test platform's summary, and pass/FAIL.
record() {
  local name=$1 log=$2 code=$3 total ok skipped bad
  count() { grep -oiE "$1: *[0-9]+" "$log" | tail -1 | grep -oE "[0-9]+" || echo 0; }
  # The test platform's summary (dotnet test) or xunit's own (the test assembly run by itself, in the VM).
  total=$(count total); ok=$(count succeeded); skipped=$(count skipped); bad=$(( $(count failed) + $(count errors) ))
  grep -qi "succeeded:" "$log" || ok=$(( total - skipped - bad ))
  if [[ "$code" == 0 && "$total" -gt 0 ]]; then results+=("pass  $name: $ok/$total passed, $skipped skipped")
  else results+=("FAIL  $name: $ok/$total passed, $skipped skipped, $bad failed (exit $code, see $log)"); failed=1; fi
}

echo "==> build the test projects"
for project in Dude.Tools.Tests Dude.Drivers.SqlServer.Tests Dude.App.Tests; do
  dotnet build "tests/$project" -m:2 -v q -nologo > /dev/null
done
dotnet build-server shutdown > /dev/null 2>&1 || true

# The server-side tests, from here over TCP with the sa login. The Windows-client parts of these classes skip here
# and run in the VM below.
if [[ "$MODE" != vm ]]; then
  export DUDE_TEST_MSSQL_WINDOWS="Server=tcp:$HOST,$PORT;User ID=sa;Password=$SA_PASSWORD;TrustServerCertificate=true"
  if timeout 5 bash -c "echo > /dev/tcp/$HOST/$TARGET_PORT" 2> /dev/null; then
    export DUDE_TEST_MSSQL_WINDOWS_TARGET="Server=tcp:$HOST,$TARGET_PORT;User ID=sa;Password=$SA_PASSWORD;TrustServerCertificate=true"
  else
    echo "windows-live: no named instance answers at $HOST:$TARGET_PORT: the multiserver tests skip."
  fi
  # This run's results only: the gate must not count a pass of an earlier run.
  rm -rf "$TRX" && mkdir -p "$TRX"
  for run in "Dude.Tools.Tests Dude.Tools.Tests.MicrosoftLiveTests" "Dude.App.Tests Dude.App.Tests.WindowsLiveTests" \
             "Dude.App.Tests Dude.App.Tests.WindowsAgentUiTests" "Dude.App.Tests Dude.App.Tests.WindowsFullTextUiTests" \
             "Dude.App.Tests Dude.App.Tests.WindowsMultiserverUiTests" "Dude.App.Tests Dude.App.Tests.WindowsEncryptionUiTests" \
             "Dude.Drivers.SqlServer.Tests Dude.Drivers.SqlServer.Tests.WindowsServerTests"; do
    project=${run%% *}; class=${run#* }; log="$LOGS/wsl-${class##*.}.log"
    echo "==> WSL: $class"
    code=0
    timeout 2400 dotnet test --project "tests/$project" --no-build -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0 \
      --filter-class "$class" --output detailed --report-trx --report-trx-filename "${class##*.}.trx" --results-directory "$PWD/$TRX" \
      > "$log.raw" 2>&1 || code=$?
    mask < "$log.raw" > "$log"; rm -f "$log.raw"
    grep -E "^(failed|skipped) " -A1 "$log" | grep -vE "^--$" || true
    record "WSL $class" "$log" "$code"
  done
  unset DUDE_TEST_MSSQL_WINDOWS DUDE_TEST_MSSQL_WINDOWS_TARGET
fi

# The Windows-client tests, inside the VM: the built test folders are copied in and run there with the .NET SDK
# (installed on first use), against the VM's own instance.
VBOX=${VBOXMANAGE:-"/mnt/c/Program Files/Oracle/VirtualBox/VBoxManage.exe"}
if [[ "$MODE" != wsl ]]; then
  if [[ -z "${VM_NAME:-}" || -z "${VM_PASSWORD:-}" || ! -x "$VBOX" ]]; then
    results+=("skip  VM: VM_NAME, VM_PASSWORD or VBoxManage.exe missing")
  elif ! "$VBOX" list runningvms 2> /dev/null | grep -q "\"$VM_NAME\""; then
    results+=("skip  VM: $VM_NAME is not running")
  else
    VM_ADMIN=${VM_ADMIN:-Administrator}
    # Runs a PowerShell script (stdin) in the VM as its administrator; extra NAME=VALUE arguments become its environment.
    vm() {
      local seconds=$1; shift
      local env=() script
      for pair in "$@"; do env+=(--putenv "$pair"); done
      script=$(iconv -f UTF-8 -t UTF-16LE | base64 -w0)
      timeout "$((seconds + 30))" "$VBOX" guestcontrol "$VM_NAME" run --username "$VM_ADMIN" --password "$VM_PASSWORD" \
        --timeout "$((seconds * 1000))" --wait-stdout --wait-stderr "${env[@]}" \
        --exe 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' -- powershell.exe -NoProfile -NonInteractive \
        -EncodedCommand "$script" 2>&1 | tr -d '\r' | { grep -vE '^#< CLIXML|<Objs|^<Obj ' || true; }
    }
    echo "==> VM: the .NET SDK"
    vm 1800 <<'EOF'
$ProgressPreference = 'SilentlyContinue'
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
if (-not ((Test-Path $dotnet) -and (& $dotnet --list-sdks | Select-String '^10\.'))) {
  [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
  New-Item -ItemType Directory -Force C:\dude-setup | Out-Null
  Invoke-WebRequest -UseBasicParsing https://dot.net/v1/dotnet-install.ps1 -OutFile C:\dude-setup\dotnet-install.ps1
  & C:\dude-setup\dotnet-install.ps1 -Channel 10.0 -InstallDir 'C:\Program Files\dotnet' -NoPath *> $null
}
& $dotnet --list-sdks
EOF
    echo "==> VM: copy the built tests in"
    archive=$(realpath "$LOGS")/tests.tar.gz
    # The test folders as the repository lays them out (the tests find artifacts/ beside Dude.slnx), without the
    # native libraries of other operating systems.
    tar -czf "$archive" --exclude='runtimes/[!w]*' --exclude='runtimes/win-arm*' --exclude='runtimes/win-x86' Dude.slnx tests/Dude.App.Tests/bin/Debug/net10.0 \
      tests/Dude.Drivers.SqlServer.Tests/bin/Debug/net10.0 tests/Dude.Tools.Tests/bin/Debug/net10.0
    vm 120 <<'EOF' > /dev/null
Remove-Item -Recurse -Force C:\dude-live -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force C:\dude-live | Out-Null
EOF
    "$VBOX" guestcontrol "$VM_NAME" copyto --username "$VM_ADMIN" --password "$VM_PASSWORD" --target-directory 'C:\dude-live\' \
      "$(wslpath -w "$archive")"
    rm -f "$archive"
    vm 900 <<'EOF'
Set-Location C:\dude-live; tar -xzf tests.tar.gz; Remove-Item tests.tar.gz; 'unpacked'
EOF
    # Each run: its project, its filter, and the connection string (Windows authentication as the VM's administrator:
    # the SSIS catalog refuses SQL logins; shared memory for the driver's own test).
    local_tcp="Server=localhost;Integrated Security=true;TrustServerCertificate=true"
    # The test assemblies run by themselves take xunit's own options (-class, -method).
    for run in "Dude.App.Tests|-class Dude.App.Tests.WindowsLiveTests -class Dude.App.Tests.SqlServerWindowsUiTests|$local_tcp" \
               "Dude.Drivers.SqlServer.Tests|-class Dude.Drivers.SqlServer.Tests.WindowsServerTests|Server=lpc:.;Integrated Security=true;TrustServerCertificate=true" \
               "Dude.Tools.Tests|-method Dude.Tools.Tests.MicrosoftLiveTests.The_ssis_catalog_takes_folders_environments_and_typed_variables|$local_tcp"; do
      IFS='|' read -r project filter connection <<< "$run"
      log="$LOGS/vm-$project.log"
      echo "==> VM: $project $filter"
      vm 3600 "DUDE_TEST_MSSQL_WINDOWS=$connection" "DUDE_TEST_MSSQL_SERVER=localhost,1433" "DUDE_TEST_MSSQL_PASSWORD=$SA_PASSWORD" \
        "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0" "LIVE_PROJECT=$project" "LIVE_FILTER=$filter" <<'EOF' > "$log.raw" || true
$bin = "C:\dude-live\tests\$env:LIVE_PROJECT\bin\Debug\net10.0"
Set-Location $bin
& 'C:\Program Files\dotnet\dotnet.exe' "$env:LIVE_PROJECT.dll" ($env:LIVE_FILTER -split ' ') -noColor -noLogo 2>&1 | ForEach-Object { "$_" }
"exit=$LASTEXITCODE"
EOF
      mask < "$log.raw" > "$log"; rm -f "$log.raw"
      grep -E "^\s*\[(FAIL|SKIP)\] " -A1 "$log" | grep -vE "^--$" || true
      code=$(grep -oE "^exit=[0-9]+" "$log" | tail -1 | cut -d= -f2); code=${code:-1}
      record "VM $project" "$log" "$code"
    done
  fi
fi

echo
printf '%s\n' "${results[@]}"
exit $failed
