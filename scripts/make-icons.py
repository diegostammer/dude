#!/usr/bin/env python3
"""Builds the installer icons from the PNGs rendered by the IconTests UI test.

    dotnet run --project tests/Dude.App.Tests -- -class Dude.App.Tests.IconTests
    python3 scripts/make-icons.py

Writes packaging/icons/dude.ico (Windows), dude.icns (macOS), dude-SIZE.png (Linux hicolor sizes)
and src/Dude.App/Assets/dude.png (the window icon). Both container formats simply embed PNG images.
"""
import shutil
import struct
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "artifacts" / "icons"
OUT = ROOT / "packaging" / "icons"
ICO_SIZES = [16, 24, 32, 48, 64, 128, 256]
ICNS_TYPES = {16: b"icp4", 32: b"icp5", 64: b"icp6", 128: b"ic07", 256: b"ic08", 512: b"ic09", 1024: b"ic10"}
LINUX_SIZES = [16, 24, 32, 48, 64, 128, 256, 512]


def png(size: int) -> bytes:
    path = SRC / f"dude-{size}.png"
    if not path.exists():
        sys.exit(f"missing {path}; run the IconTests UI test first")
    return path.read_bytes()


def build_ico() -> bytes:
    images = [png(s) for s in ICO_SIZES]
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = len(header) + 16 * len(images)
    entries, data = b"", b""
    for size, image in zip(ICO_SIZES, images):
        dim = 0 if size >= 256 else size  # 0 means 256 in the ICO directory
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(image), offset + len(data))
        data += image
    return header + entries + data


def build_icns() -> bytes:
    body = b"".join(kind + struct.pack(">I", len(png(size)) + 8) + png(size) for size, kind in ICNS_TYPES.items())
    return b"icns" + struct.pack(">I", len(body) + 8) + body


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "dude.ico").write_bytes(build_ico())
    (OUT / "dude.icns").write_bytes(build_icns())
    for size in LINUX_SIZES:
        shutil.copyfile(SRC / f"dude-{size}.png", OUT / f"dude-{size}.png")
    assets = ROOT / "src" / "Dude.App" / "Assets"
    assets.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(SRC / "dude-256.png", assets / "dude.png")
    print(f"icons written to {OUT.relative_to(ROOT)} and {assets.relative_to(ROOT)}/dude.png")


if __name__ == "__main__":
    main()
