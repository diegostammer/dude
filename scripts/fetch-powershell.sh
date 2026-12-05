#!/usr/bin/env bash
# Downloads what the PowerShell editor's tests run against into .tools/ of the main checkout (git-ignored, shared by
# every worktree), verifying checksums:
#   .tools/pses        PowerShell Editor Services (MIT), the release zip unpacked
#   .tools/powershell  PowerShell 7 (MIT), Linux x64 only and only when no pwsh is on the PATH
# The tests find them there; DUDE_PSES and DUDE_PWSH override (see docs/building.md). DUDE itself bundles neither:
# users install PowerShell 7 and PSES and set them in Settings, Terminal.
#   scripts/fetch-powershell.sh
set -euo pipefail
cd "$(dirname "$0")/.."
# A worktree shares the main checkout's .tools.
main=$(cd "$(git rev-parse --git-common-dir)/.." && pwd)
TOOLS="$main/.tools"
mkdir -p "$TOOLS"

PSES_VERSION=4.7.0
PSES_SHA256=5084f0326cc88539e9d880b08f6c52ce5be4672bb8ecee8921e35f8895a6b9d7
PWSH_VERSION=7.7.0
PWSH_SHA256=c89d9c682d2c403dfe726f3df948e359675235a5bd6fab535776de69729ca0cb

# Checks a download against its pinned SHA-256 (sha256sum on Linux and Git Bash, shasum on macOS).
verify() {
  local sum
  if command -v sha256sum >/dev/null; then sum=$(sha256sum "$1"); else sum=$(shasum -a 256 "$1"); fi
  [[ "${sum%% *}" == "$2" ]] || { echo "checksum mismatch for $1" >&2; exit 1; }
}

unpack_zip() {
  if command -v unzip >/dev/null; then unzip -q "$1" -d "$2"
  else "$(command -v python3 || command -v python)" -I -m zipfile -e "$1" "$2"
  fi
}

if [[ "$(cat "$TOOLS/pses/DUDE_VERSION" 2>/dev/null)" != "$PSES_VERSION" ]]; then
  tmp=$(mktemp -d)
  curl -fsSL -o "$tmp/pses.zip" "https://github.com/PowerShell/PowerShellEditorServices/releases/download/v${PSES_VERSION}/PowerShellEditorServices.zip"
  verify "$tmp/pses.zip" "$PSES_SHA256"
  rm -rf "$TOOLS/pses" && mkdir -p "$TOOLS/pses"
  unpack_zip "$tmp/pses.zip" "$TOOLS/pses"
  echo "$PSES_VERSION" > "$TOOLS/pses/DUDE_VERSION"
  rm -rf "$tmp"
fi

if ! command -v pwsh >/dev/null && [[ "$(uname -s)-$(uname -m)" == Linux-x86_64 ]] \
   && [[ "$(cat "$TOOLS/powershell/DUDE_VERSION" 2>/dev/null)" != "$PWSH_VERSION" ]]; then
  tmp=$(mktemp -d)
  curl -fsSL -o "$tmp/pwsh.tar.gz" "https://github.com/PowerShell/PowerShell/releases/download/v${PWSH_VERSION}/powershell-${PWSH_VERSION}-linux-x64.tar.gz"
  verify "$tmp/pwsh.tar.gz" "$PWSH_SHA256"
  rm -rf "$TOOLS/powershell" && mkdir -p "$TOOLS/powershell"
  tar -xzf "$tmp/pwsh.tar.gz" -C "$TOOLS/powershell"
  chmod +x "$TOOLS/powershell/pwsh"
  echo "$PWSH_VERSION" > "$TOOLS/powershell/DUDE_VERSION"
  rm -rf "$tmp"
fi

pwsh_path=$(command -v pwsh || echo "$TOOLS/powershell/pwsh")
[[ -x "$pwsh_path" || -f "$pwsh_path" ]] || { echo "no PowerShell 7: install it (https://learn.microsoft.com/powershell/scripting/install/installing-powershell)" >&2; exit 1; }
echo "PowerShell 7: $pwsh_path"
echo "PowerShell Editor Services: $TOOLS/pses"
