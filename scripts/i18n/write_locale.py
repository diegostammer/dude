#!/usr/bin/env python3
"""Writes translation tables from a simple "key=value" text format and checks them against English.

    python3 -I scripts/i18n/write_locale.py < batch.txt

The input holds one or more blocks; each starts with "@@ <code>" and lists one "key=value" per line.
Keys that stay English everywhere (brand names) may be left out. Every table must have exactly the
English keys and the same {0}-style placeholders; menu titles keep one "_" access-key marker.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
LOC = ROOT / "src" / "Dude.App" / "Localization"
KEEP_ENGLISH = {"Welcome.Tagline"}
PLACEHOLDER = re.compile(r"\{\d+\}")


def check(code: str, table: dict, english: dict) -> list:
    errors = []
    missing = set(english) - set(table)
    extra = set(table) - set(english)
    if missing:
        errors.append(f"{code}: missing {sorted(missing)}")
    if extra:
        errors.append(f"{code}: unknown {sorted(extra)}")
    for key, text in table.items():
        if key in english and sorted(PLACEHOLDER.findall(text)) != sorted(PLACEHOLDER.findall(english[key])):
            errors.append(f"{code}: placeholders differ in {key}")
        if not text.strip():
            errors.append(f"{code}: empty {key}")
        if key.startswith("Menu.") and text.count("_") != 1:
            errors.append(f"{code}: {key} needs exactly one _ access key")
    return errors


def main() -> None:
    english = json.loads((LOC / "en.json").read_text())
    blocks, code = {}, None
    for line in sys.stdin.read().splitlines():
        if line.startswith("@@ "):
            code = line[3:].strip()
            blocks[code] = {}
        elif line.strip() and code:
            key, _, value = line.partition("=")
            blocks[code][key.strip()] = value.strip()
    failed = False
    for code, table in blocks.items():
        for key in KEEP_ENGLISH:
            table.setdefault(key, english[key])
        errors = check(code, table, english)
        if errors:
            failed = True
            print("\n".join(errors))
            continue
        path = LOC / f"{code}.json"
        path.write_text(json.dumps(dict(sorted(table.items())), ensure_ascii=False, indent=2) + "\n")
        print(f"{code}: {len(table)} strings")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
