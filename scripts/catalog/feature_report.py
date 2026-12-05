#!/usr/bin/env python3
"""Feature-catalog traceability report.

Links passing tests (TRX results) to catalog features through the [Feature("ID", ...)] attributes in the
test sources, then reports, per milestone, which catalog features have at least one passing test.

Usage: scripts/catalog/feature_report.py [--milestone M1] [--enforce] [--trx-dir coverage/trx] [--markdown FILE]
  --enforce   exit 1 when a feature of the milestone (status planned/equivalent) has no passing test
"""
from __future__ import annotations

import argparse
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[2]
FEATURE_ATTR = re.compile(r'\[Feature\(([^)]*)\)\]')
METHOD = re.compile(r'^\s*(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?[\w<>\[\],? ]+\s+(\w+)\s*\(')


def features_by_test() -> dict[str, set[str]]:
    """Maps 'Namespace.Class.Method' to the feature IDs tagged on it."""
    result: dict[str, set[str]] = defaultdict(set)
    for path in (ROOT / "tests").rglob("*.cs"):
        text = path.read_text(encoding="utf-8")
        namespace = (re.search(r'^namespace\s+([\w.]+)', text, re.M) or [None, ""])[1]
        current_class = None
        pending: set[str] = set()
        # An attribute may wrap onto several lines: join it into one before reading.
        lines, buffer = [], ""
        for raw in text.splitlines():
            buffer = buffer + " " + raw.strip() if buffer else raw
            if "[Feature(" in buffer and ")]" not in buffer[buffer.index("[Feature("):]:
                continue
            lines.append(buffer)
            buffer = ""
        for line in lines:
            cls = re.match(r'^\s*(?:public|internal)\s+(?:sealed\s+|static\s+)*class\s+(\w+)', line)
            if cls:
                current_class = cls.group(1)
                pending.clear()
                continue
            for attr in FEATURE_ATTR.findall(line):
                pending.update(re.findall(r'"([A-Z]+-\d{4})"', attr))
            method = METHOD.match(line)
            if method and pending and current_class:
                result[f"{namespace}.{current_class}.{method.group(1)}"] |= pending
                pending = set()
    return result


def passing_tests(trx_dir: Path) -> set[str]:
    passed: set[str] = set()
    failed: set[str] = set()
    for trx in trx_dir.glob("*.trx"):
        for node in ET.parse(trx).iter():
            if node.tag.endswith("UnitTestResult"):
                name = node.get("testName", "").split("(")[0]
                (passed if node.get("outcome") == "Passed" else failed).add(name)
    return passed - failed


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--milestone")
    ap.add_argument("--enforce", action="store_true")
    ap.add_argument("--trx-dir", default=str(ROOT / "coverage" / "trx"))
    ap.add_argument("--markdown")
    args = ap.parse_args()

    catalog = yaml.safe_load((ROOT / "docs/features/catalog.yaml").read_text(encoding="utf-8"))
    tagged = features_by_test()
    passed = passing_tests(Path(args.trx_dir))
    covered: dict[str, list[str]] = defaultdict(list)
    for test, ids in tagged.items():
        if test in passed:
            for fid in ids:
                covered[fid].append(test)

    known = {e["id"] for e in catalog}
    unknown = sorted({fid for ids in tagged.values() for fid in ids} - known)
    in_scope = [e for e in catalog if e["status"] in ("planned", "equivalent", "done", "in-progress")]
    milestones = sorted({e["milestone"] for e in in_scope if e["milestone"]},
                        key=lambda m: (len(m), m))
    lines = ["# Feature traceability", "",
             f"{len(covered)} catalog features have at least one passing test "
             f"({len(passed)} passing tests, {sum(len(v) for v in tagged.values())} feature tags).", "",
             "| Milestone | Features | With passing test | % |", "|---|---|---|---|"]
    for m in milestones:
        rows = [e for e in in_scope if e["milestone"] == m]
        done = [e for e in rows if covered.get(e["id"])]
        lines.append(f"| {m} | {len(rows)} | {len(done)} | {100 * len(done) // max(1, len(rows))}% |")
    missing: list[dict] = []
    if args.milestone:
        rows = [e for e in in_scope if e["milestone"] == args.milestone]
        missing = [e for e in rows if not covered.get(e["id"])]
        lines += ["", f"## {args.milestone}: features without a passing test ({len(missing)})", ""]
        lines += [f"- {e['id']} {e['title']}" for e in missing] or ["None."]
    if unknown:
        lines += ["", "## Unknown feature IDs in tests", ""] + [f"- {fid}" for fid in unknown]
    report = "\n".join(lines) + "\n"
    print(report)
    if args.markdown:
        Path(args.markdown).write_text(report, encoding="utf-8")
    if unknown:
        return 1
    return 1 if args.enforce and missing else 0


if __name__ == "__main__":
    sys.exit(main())
