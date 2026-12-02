#!/usr/bin/env python3
"""Fills the package-manager manifests with a release's version and SHA-256 checksums.

    python3 scripts/release-manifests.py <version> [packages-dir] [out-dir]

Reads the release files in packages-dir (default artifacts/packages) and writes ready-to-submit
manifests for winget, Scoop, Chocolatey, Homebrew and the AUR into out-dir (default
artifacts/manifests). Placeholders: @VERSION@ and @SHA256_<key>@, where <key> is the part of the
file name after the version (win-x64, win-x64-portable, osx-arm64-dmg, ...).
"""
import hashlib
import re
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TEMPLATES = [
    "packaging/windows/winget/io.github.diegostammer.Dude.yaml",
    "packaging/windows/scoop/dude.json",
    "packaging/windows/chocolatey/dude.nuspec",
    "packaging/windows/chocolatey/tools/chocolateyinstall.ps1",
    "packaging/homebrew/dude.rb",
]


def checksums(version: str, folder: Path) -> dict:
    sums = {}
    for path in sorted(folder.glob(f"dude-{version}-*")):
        key = path.name[len(f"dude-{version}-"):]
        key = re.sub(r"\.zip$", "", key)
        key = re.sub(r"\.(dmg|tar\.gz|AppImage)$", lambda m: "-" + m.group(1).replace(".", "-"), key)
        sums[key] = hashlib.sha256(path.read_bytes()).hexdigest()
    return sums


def fill(text: str, version: str, sums: dict) -> str:
    text = text.replace("@VERSION@", version)
    return re.sub(r"@SHA256_([\w.-]+)@", lambda m: sums.get(m.group(1), "MISSING-" + m.group(1)), text)


def main() -> None:
    version = sys.argv[1]
    packages = Path(sys.argv[2]) if len(sys.argv) > 2 else ROOT / "artifacts" / "packages"
    out = Path(sys.argv[3]) if len(sys.argv) > 3 else ROOT / "artifacts" / "manifests"
    sums = checksums(version, packages)
    if out.exists():
        shutil.rmtree(out)
    for template in TEMPLATES:
        target = out / Path(template).relative_to("packaging")
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(fill((ROOT / template).read_text(), version, sums))
    pkgbuild = (ROOT / "packaging/aur/PKGBUILD").read_text()
    pkgbuild = re.sub(r"^pkgver=.*$", f"pkgver={version}", pkgbuild, flags=re.M)
    for arch, rid in (("x86_64", "linux-x64"), ("aarch64", "linux-arm64")):
        pkgbuild = pkgbuild.replace(f"sha256sums_{arch}=('SKIP')", f"sha256sums_{arch}=('{sums.get(rid + '-tar-gz', 'SKIP')}')")
    (out / "aur").mkdir(parents=True, exist_ok=True)
    (out / "aur" / "PKGBUILD").write_text(pkgbuild)
    (out / "SHA256SUMS").write_text("".join(f"{v}  dude-{version}-{k}\n" for k, v in sums.items()))
    missing = sorted({m for t in out.rglob("*") if t.is_file() for m in re.findall(r"MISSING-[\w.-]+", t.read_text())})
    print(f"manifests for {version} written to {out}" + (f"; not built here: {', '.join(missing)}" if missing else ""))


if __name__ == "__main__":
    main()
