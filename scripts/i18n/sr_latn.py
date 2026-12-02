#!/usr/bin/env python3
"""Generates Serbian in Latin script (sr-Latn.json) from the Cyrillic table (sr-Cyrl.json).

Serbian is written in both scripts with a one-to-one letter mapping, so the Latin table is derived
rather than translated twice. Run after changing sr-Cyrl.json:  python3 -I scripts/i18n/sr_latn.py
"""
import json
from pathlib import Path

LOC = Path(__file__).resolve().parents[2] / "src" / "Dude.App" / "Localization"
LETTERS = {
    "А": "A", "Б": "B", "В": "V", "Г": "G", "Д": "D", "Ђ": "Đ", "Е": "E", "Ж": "Ž", "З": "Z", "И": "I",
    "Ј": "J", "К": "K", "Л": "L", "Љ": "Lj", "М": "M", "Н": "N", "Њ": "Nj", "О": "O", "П": "P", "Р": "R",
    "С": "S", "Т": "T", "Ћ": "Ć", "У": "U", "Ф": "F", "Х": "H", "Ц": "C", "Ч": "Č", "Џ": "Dž", "Ш": "Š",
}
LETTERS.update({k.lower(): v.lower() for k, v in list(LETTERS.items())})


def transliterate(text: str) -> str:
    return "".join(LETTERS.get(ch, ch) for ch in text)


def main() -> None:
    source = json.loads((LOC / "sr-Cyrl.json").read_text())
    table = {key: transliterate(value) for key, value in source.items()}
    table["Language.Name"] = "Srpski (latinica)"
    table["Language.EnglishName"] = "Serbian (Latin)"
    (LOC / "sr-Latn.json").write_text(json.dumps(dict(sorted(table.items())), ensure_ascii=False, indent=2) + "\n")
    print(f"sr-Latn: {len(table)} strings")


if __name__ == "__main__":
    main()
