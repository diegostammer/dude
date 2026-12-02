#!/usr/bin/env bash
# Downloads the packaging tools into .tools/bin (git-ignored), verifying checksums where the project
# publishes them. Used by packaging/build.sh locally and in CI.
#   scripts/tools.sh            # nfpm + appimagetool for this machine's architecture
set -euo pipefail
cd "$(dirname "$0")/.."
BIN="$PWD/.tools/bin"
mkdir -p "$BIN"
ARCH=$(uname -m)                       # x86_64 | aarch64
GOARCH=$([[ $ARCH == aarch64 ]] && echo arm64 || echo x86_64)

NFPM_VERSION=2.49.0
if ! "$BIN/nfpm" --version 2>/dev/null | grep -q "$NFPM_VERSION"; then
  tmp=$(mktemp -d)
  base="https://github.com/goreleaser/nfpm/releases/download/v${NFPM_VERSION}"
  file="nfpm_${NFPM_VERSION}_Linux_${GOARCH}.tar.gz"
  curl -fsSL -o "$tmp/$file" "$base/$file"
  curl -fsSL -o "$tmp/checksums.txt" "$base/checksums.txt"
  (cd "$tmp" && grep " $file\$" checksums.txt | sha256sum -c -)
  tar -xzf "$tmp/$file" -C "$tmp" nfpm
  install -m 0755 "$tmp/nfpm" "$BIN/nfpm"
  rm -rf "$tmp"
fi

if [[ ! -x "$BIN/appimagetool" ]]; then
  # appimagetool only publishes a rolling "continuous" release; its hash is printed for the build log.
  curl -fsSL -o "$BIN/appimagetool" "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-${ARCH}.AppImage"
  chmod +x "$BIN/appimagetool"
  sha256sum "$BIN/appimagetool"
fi

"$BIN/nfpm" --version | head -1
echo "tools ready in $BIN"
