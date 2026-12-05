#!/usr/bin/env python3
"""Adds (or rewords) strings in every translation table.

    python3 -I scripts/i18n/add_keys.py < batch.tsv

The first line is "@keys key1,key2,…". Each further line is "<code>\\t<value1>\\t<value2>…" with one value per key,
in order. The "en" line, when present, must come first: it defines the keys. Tables are checked like
write_locale.py checks them (same keys as English, same {0} placeholders, no empty strings).
"""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from write_locale import LOC, check  # noqa: E402


def main() -> None:
    lines = [l.rstrip("\n") for l in sys.stdin if l.strip()]
    if not lines or not lines[0].startswith("@keys "):
        sys.exit("The first line must be '@keys key1,key2,…'.")
    keys = [k.strip() for k in lines[0][6:].split(",")]
    failed = False
    for line in lines[1:]:
        code, *values = line.split("\t")
        if len(values) != len(keys):
            print(f"{code}: {len(values)} values for {len(keys)} keys")
            failed = True
            continue
        path = LOC / f"{code}.json"
        table = json.loads(path.read_text())
        table.update({k: v.strip() for k, v in zip(keys, values)})
        english = json.loads((LOC / "en.json").read_text()) if code != "en" else table
        errors = check(code, table, english)
        if errors:
            print("\n".join(errors))
            failed = True
            continue
        path.write_text(json.dumps(dict(sorted(table.items())), ensure_ascii=False, indent=2) + "\n")
        print(f"{code}: {len(table)} strings")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
