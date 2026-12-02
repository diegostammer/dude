#!/usr/bin/env python3
"""Downloads the Noto Sans fonts DUDE bundles for scripts that many systems lack fonts for.

Fonts: SIL Open Font License 1.1 (third_party/noto/OFL.txt). Pinned to one commit of
notofonts/notofonts.github.io; hashes go to third_party/noto/SHA256SUMS.
CJK fonts are not bundled (15+ MB each): the operating system's fonts are used.
    python3 -I scripts/fonts/import_noto.py
"""
import hashlib
import urllib.request
from pathlib import Path

COMMIT = "4272183ef30d39ced259afe9a8bc647ede14ceaf"
FAMILIES = ["NotoSansDevanagari", "NotoSansBengali", "NotoSansTamil", "NotoSansTelugu",
            "NotoSansArabic", "NotoSansGeorgian", "NotoSansArmenian"]
ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "src" / "Dude.App" / "Assets" / "Fonts"
LICENCE = ROOT / "third_party" / "noto"


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    LICENCE.mkdir(parents=True, exist_ok=True)
    sums = []
    for family in FAMILIES:
        url = f"https://raw.githubusercontent.com/notofonts/notofonts.github.io/{COMMIT}/fonts/{family}/hinted/ttf/{family}-Regular.ttf"
        data = urllib.request.urlopen(url, timeout=60).read()
        if data[:4] not in (b"\x00\x01\x00\x00", b"true", b"OTTO"):
            raise SystemExit(f"{family}: not a font file")
        (OUT / f"{family}-Regular.ttf").write_bytes(data)
        sums.append(f"{hashlib.sha256(data).hexdigest()}  {family}-Regular.ttf")
    ofl = urllib.request.urlopen("https://raw.githubusercontent.com/notofonts/devanagari/main/OFL.txt", timeout=60).read()
    (LICENCE / "OFL.txt").write_bytes(ofl)
    (LICENCE / "SHA256SUMS").write_text("\n".join(sums) + "\n")
    print(f"{len(FAMILIES)} fonts written to {OUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
