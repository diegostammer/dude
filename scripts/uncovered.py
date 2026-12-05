#!/usr/bin/env python3
"""Lists uncovered lines and partially covered branches from a Cobertura report.
   scripts/uncovered.py [coverage/Cobertura.xml]"""
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict

report = sys.argv[1] if len(sys.argv) > 1 else "coverage/Cobertura.xml"
issues = defaultdict(list)
for cls in ET.parse(report).iter("class"):
    for line in cls.iter("line"):
        n, hits = int(line.get("number")), int(line.get("hits"))
        cond = line.get("condition-coverage", "")
        if hits == 0:
            issues[cls.get("filename")].append(f"{n}: not run")
        elif (line.get("branch") or "").lower() == "true" and cond and not cond.startswith("100%"):
            issues[cls.get("filename")].append(f"{n}: branches {cond}")
for file in sorted(issues):
    lines = sorted(set(issues[file]), key=lambda s: int(s.split(":")[0]))
    print(f"{file}\n  " + "\n  ".join(lines))
