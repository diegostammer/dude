#!/usr/bin/env python3
"""End-to-end coverage: has every control, command and setting a user can operate been operated by an E2E test?

    python3 scripts/e2e_coverage.py [--enforce]

Inventory:
  - every interactive control in src/Dude.App/**/*.axaml, keyed "control:<View>/<Kind>/<accessible name>"
    (names from AutomationProperties.Name, x:Name, Content or Header; "{l:Tr Key}" resolved with en.json;
    a bound name such as "{Binding Title}" becomes "*" and is covered by operating any such control in that view);
  - every registered command and every settings path, from artifacts/e2e/inventory.json (written by
    UiInventoryTests).
Record: artifacts/e2e/interactions/*.txt, written by tests that operate the window through tests/Dude.App.Tests/User.cs.
Exceptions live in scripts/e2e_exclusions.txt ("<key>  # reason").
"""
import json
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src" / "Dude.App"
E2E = ROOT / "artifacts" / "e2e"
KINDS = {"MenuItem", "ComboBox", "AutoCompleteBox", "NumericUpDown", "ListBox", "TreeView", "DataGrid", "TextEditor",
         "Slider", "Expander", "TabItem", "CheckBox", "RadioButton", "ToggleButton", "Button", "TextBox"}
SKIP_PARENTS = {"Style", "ControlTheme", "Setter", "Style.Resources"}
X = "{http://schemas.microsoft.com/winfx/2006/xaml}"

english = json.loads((APP / "Localization" / "en.json").read_text())


def local(tag: str) -> str:
    return tag.split("}", 1)[-1].split(":")[-1]


def text_of(value: str | None) -> str | None:
    if value is None:
        return None
    match = re.fullmatch(r"\{l:Tr\s+([^}\s]+)\s*\}", value.strip())
    if match:
        return english.get(match.group(1), match.group(1))
    if value.strip().startswith("{"):
        return "*"  # bound at run time
    return value


def name_of(element: ET.Element) -> str:
    for attribute in ("AutomationProperties.Name", f"{X}Name", "Name", "Content", "Header"):
        value = text_of(element.get(attribute))
        if value:
            return value
    return "*"


def scan_views() -> set[str]:
    keys = set()
    for path in sorted(APP.rglob("*.axaml")):
        tree = ET.parse(path)
        root = tree.getroot()
        view = (root.get(f"{X}Class") or path.stem).split(".")[-1]
        parents = {child: parent for parent in root.iter() for child in parent}

        def in_style(element: ET.Element) -> bool:
            node = parents.get(element)
            while node is not None:
                if local(node.tag) in SKIP_PARENTS or local(node.tag).endswith(".Styles"):
                    return True
                node = parents.get(node)
            return False

        for element in root.iter():
            kind = local(element.tag)
            if kind in KINDS and not in_style(element):
                keys.add(f"control:{view}/{kind}/{name_of(element)}")
    return keys


def main() -> int:
    enforce = "--enforce" in sys.argv
    inventory_file = E2E / "inventory.json"
    if not inventory_file.exists():
        print("artifacts/e2e/inventory.json is missing: run Dude.App.Tests first (UiInventoryTests).")
        return 1
    runtime = json.loads(inventory_file.read_text())
    wanted = scan_views()
    wanted |= {"command:" + c for c in runtime["commands"]}
    wanted |= {"setting:" + s for s in runtime["settings"]}

    exclusions = {}
    exclusions_file = ROOT / "scripts" / "e2e_exclusions.txt"
    if exclusions_file.exists():
        for line in exclusions_file.read_text().splitlines():
            key, _, reason = line.partition("#")
            if key.strip():
                exclusions[key.strip()] = reason.strip()

    seen = set()
    for record in (E2E / "interactions").glob("*.txt") if (E2E / "interactions").exists() else []:
        seen |= set(record.read_text().splitlines())

    static_names = defaultdict(set)
    for key in wanted:
        if key.startswith("control:") and not key.endswith("/*"):
            prefix, _, name = key.rpartition("/")
            static_names[prefix].add(name)

    def covered(key: str) -> bool:
        if key in seen or key in exclusions:
            return True
        if key.startswith("control:") and key.endswith("/*"):
            prefix = key[:-2]
            return any(s.startswith(prefix + "/") and s.rpartition("/")[2] not in static_names[prefix] for s in seen)
        return False

    missing = sorted(k for k in wanted if not covered(k))
    by_group = defaultdict(list)
    for key in missing:
        kind, _, rest = key.partition(":")
        group = rest.split("/")[0] if kind == "control" else kind
        by_group[group].append(rest if kind != "control" else rest.split("/", 1)[1])

    total = len(wanted)
    lines = [f"# End-to-end coverage: {total - len(missing)}/{total} operated by a user-level test", ""]
    for kind in ("control", "command", "setting"):
        all_of = [k for k in wanted if k.startswith(kind + ":")]
        done = [k for k in all_of if covered(k)]
        lines.append(f"- {kind}s: {len(done)}/{len(all_of)}")
    lines.append("")
    for group in sorted(by_group):
        lines.append(f"## {group} ({len(by_group[group])} missing)")
        lines += [f"- {item}" for item in by_group[group]]
        lines.append("")
    report = "\n".join(lines)
    (E2E / "report.md").write_text(report)
    print("\n".join(lines[:6]))
    print(f"Full list: {E2E / 'report.md'}")
    if enforce and missing:
        print(f"E2E coverage gate failed: {len(missing)} controls, commands or settings have no user-level test.")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
