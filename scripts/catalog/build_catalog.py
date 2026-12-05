#!/usr/bin/env python3
"""Builds the DUDE feature catalog from the per-tool research inventories.

Input : docs/features/research/*.yaml  (one list of {tool, category, feature, description, engines, source_url})
Output: docs/features/catalog.yaml     (de-duplicated features with IDs, sources, milestone, status)
        docs/features/matrix.md        (feature x tool matrix, DataGrip column first)
        docs/features/exceptions.md    (candidates that need the owner's out-of-scope / equivalent decision)

Re-running keeps IDs stable: an existing catalog's id is reused when the same feature
(by normalised key) is still present; new features get the next free number.

Usage: scripts/catalog/build_catalog.py [--threshold 0.62] [--check]
"""
from __future__ import annotations

import argparse
import math
import re
import sys
from collections import Counter, defaultdict
from difflib import SequenceMatcher
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[2]
RESEARCH = ROOT / "docs" / "features" / "research"
CATALOG = ROOT / "docs" / "features" / "catalog.yaml"
MATRIX = ROOT / "docs" / "features" / "matrix.md"
EXCEPTIONS = ROOT / "docs" / "features" / "exceptions.md"
PROPOSALS = ROOT / "docs" / "features" / "exception-proposals.yaml"
OVERRIDES = ROOT / "docs" / "features" / "milestone-overrides.yaml"

CATEGORIES = {
    "connectivity": "CONN", "explorer": "EXPL", "sql-editor": "EDIT", "code-intelligence": "CODE",
    "execution": "EXEC", "results-grid": "GRID", "data-editing": "DATA", "import-export": "IOEX",
    "schema-design": "DSGN", "modeling": "MODL", "compare-sync": "CMPR", "transfer-migration": "XFER",
    "backup-restore": "BKUP", "admin-security": "ADMN", "monitoring-performance": "MONI",
    "debugging-profiling": "DBUG", "automation-scheduling": "AUTO", "reporting-bi": "REPT", "ai": "AI",
    "collaboration-vcs": "COLB", "nosql": "NOSQ", "ui-ux-productivity": "UIUX", "extensibility": "EXTN",
    "platform-packaging": "PLAT",
}

# Display order of tools in the matrix: DataGrip first (owner's "special attention").
TOOL_ORDER = [
    "DataGrip", "Navicat Premium", "MySQL Workbench", "SSMS", "DBeaver", "Tabularis", "Beekeeper Studio",
    "DBX", "DbGate", "Oracle SQL Developer", "TablePro", "DbVisualizer", "Azure Data Studio",
    "PL/SQL Developer", "HeidiSQL", "TOAD",
]
SHORT = {
    "DataGrip": "**DG**", "Navicat Premium": "NAV", "MySQL Workbench": "MWB", "SSMS": "SSMS", "DBeaver": "DBV",
    "Tabularis": "TBS", "Beekeeper Studio": "BKS", "DBX": "DBX", "DbGate": "DBG", "Oracle SQL Developer": "OSD",
    "TablePro": "TBP", "DbVisualizer": "DVIS", "Azure Data Studio": "ADS", "PL/SQL Developer": "PLSD",
    "HeidiSQL": "HEI", "TOAD": "TOAD",
}
TOOL_ALIASES = {
    "navicat": "Navicat Premium", "navicat premium 17": "Navicat Premium", "mysql workbench 8": "MySQL Workbench",
    "sql server management studio": "SSMS", "beekeeper": "Beekeeper Studio", "dbvis": "DbVisualizer",
    "toad for oracle": "TOAD", "toad data point": "TOAD", "toad for sql server": "TOAD",
    "oracle sql developer data modeler": "Oracle SQL Developer", "sql developer data modeler": "Oracle SQL Developer",
    "sql developer": "Oracle SQL Developer", "pl/sql developer": "PL/SQL Developer", "ads": "Azure Data Studio",
    "dbx": "DBX", "tablepro": "TablePro", "tabularis": "Tabularis", "heidisql": "HeidiSQL", "dbgate": "DbGate",
    "dbeaver": "DBeaver", "datagrip": "DataGrip", "ssms": "SSMS", "azure data studio": "Azure Data Studio",
    "dbvisualizer": "DbVisualizer", "toad": "TOAD", "oracle sql developer": "Oracle SQL Developer",
    "beekeeper studio": "Beekeeper Studio", "navicat premium": "Navicat Premium",
    "quest toad for oracle": "TOAD", "quest toad data point": "TOAD",
    "allround automations pl/sql developer": "PL/SQL Developer",
    "oracle sql developer for vs code": "Oracle SQL Developer",
}

ENGINE_ALIASES = {
    "postgres": "postgresql", "pg": "postgresql", "mssql": "sqlserver", "sql server": "sqlserver",
    "azure sql": "sqlserver", "azuresql": "sqlserver", "synapse": "sqlserver", "maria": "mariadb",
    "elastic": "elasticsearch", "mongo": "mongodb", "sap hana": "hana", "saphana": "hana", "ibm db2": "db2",
    "scylladb": "cassandra", "scylla": "cassandra", "opensearch": "elasticsearch", "valkey": "redis",
}

# Engine -> milestone (order agreed with the owner: PG, MySQL/MariaDB, SQL Server, Oracle, ...).
ENGINE_MILESTONE = {
    "postgresql": "M2", "mysql": "M3", "mariadb": "M3", "sqlserver": "M4", "oracle": "M5",
    "sqlite": "M10", "mongodb": "M10", "redis": "M10",
    "snowflake": "M11", "db2": "M11", "elasticsearch": "M11", "cassandra": "M11", "clickhouse": "M11",
    "duckdb": "M11",
    "databricks": "M12", "bigquery": "M12", "dynamodb": "M12", "neo4j": "M12", "hana": "M12",
    "teradata": "M12", "influxdb": "M12",
}
MILESTONE_ORDER = ["M1", "M2", "M3", "M4", "M5", "M6", "M7", "M8", "M9", "M10", "M11", "M12", "M13", "M14", "M15", "M16", "M17"]

# Generic (engine-independent) features: category -> milestone.
CATEGORY_MILESTONE = {
    "connectivity": "M2", "explorer": "M2", "sql-editor": "M2", "execution": "M2", "results-grid": "M2",
    "data-editing": "M2", "import-export": "M2", "admin-security": "M2", "monitoring-performance": "M2",
    "code-intelligence": "M6", "collaboration-vcs": "M6",
    "schema-design": "M7", "modeling": "M7", "compare-sync": "M7", "transfer-migration": "M7",
    "backup-restore": "M7",
    "extensibility": "M8",
    "debugging-profiling": "M9", "automation-scheduling": "M9", "reporting-bi": "M9", "ai": "M9",
    "nosql": "M10",
    "ui-ux-productivity": "M1", "platform-packaging": "M1",
}

# Features that depend on a vendor's own service or server product: candidates for the owner's
# "equivalent design" or "out-of-scope" decision (nothing is dropped silently).
EXCEPTION_PATTERNS = [
    r"\bnavicat cloud\b", r"\bon-prem\b", r"\bssis\b", r"\bssrs\b", r"\bssas\b", r"integration services",
    r"reporting services", r"analysis services", r"\bpower bi\b", r"\bazure-only\b",
    r"\bcopilot\b", r"\bjetbrains (account|ai service|cloud)\b", r"\bdbeaver cloud\b", r"cloudbeaver",
    r"\bteam server\b", r"\bords\b|rest data services", r"enterprise backup", r"\blicen[cs]e (server|key)\b",
    r"\bmarketplace\b", r"\bdbvis (pro )?license\b", r"\btoad intelligence central\b",
    r"\bquest\b", r"\bsettings sync\b",
    # From the research reports: features that need a vendor server, cloud account or OS-vendor ecosystem.
    r"\bfabric\b", r"azure arc", r"big data cluster", r"\bhdfs\b", r"\bkusto\b|\bkql\b|log analytics",
    r"heatwave", r"\boci\b", r"audit inspector", r"enterprise firewall", r"\bicloud\b", r"\bhandoff\b",
    r"\bios\b|\biphone\b|\bipad\b", r"\bcopilot\b", r"(dbvisualizer|jetbrains|github) account",
    r"azure (storage|portal|resource|sql migration|migration|cosmos)", r"backup to url",
    r"managed instance link", r"\bjvm\b", r"\bjetbrains ai\b", r"\bspark\b",
]

STOP = set("a an the of to for in on and or with by from into via as is are be its it this that each per "
           "any all can user users lets allows support supports supported using use".split())


def norm_tool(name: str) -> str:
    key = name.strip().lower()
    return TOOL_ALIASES.get(key, name.strip())


def norm_engines(engines) -> list[str]:
    if not engines:
        return ["generic"]
    if isinstance(engines, str):
        engines = [engines]
    out = []
    for e in engines:
        k = str(e).strip().lower()
        k = ENGINE_ALIASES.get(k, k)
        if k and k not in out:
            out.append(k)
    if "generic" in out and len(out) > 1:
        out.remove("generic")
    return out or ["generic"]


def tokens(text: str) -> list[str]:
    words = re.findall(r"[a-z0-9]+", text.lower())
    return [w[:-1] if len(w) > 4 and w.endswith("s") else w for w in words if w not in STOP]


def similarity(a: dict, b: dict, idf: dict[str, float]) -> float:
    """IDF-weighted Jaccard over title tokens: shared rare words count, shared domain words barely do."""
    ta, tb = set(a["_tok"]), set(b["_tok"])
    if not ta or not tb:
        return 0.0
    inter = sum(idf.get(t, 1.0) for t in ta & tb)
    union = sum(idf.get(t, 1.0) for t in ta | tb)
    return inter / union if union else 0.0


def engines_compatible(a: list[str], b: list[str]) -> bool:
    return a == b or "generic" in a or "generic" in b or bool(set(a) & set(b))


def load_research() -> tuple[list[dict], list[str]]:
    items, problems = [], []
    for path in sorted(RESEARCH.glob("*.yaml")):
        try:
            data = yaml.safe_load(path.read_text(encoding="utf-8")) or []
        except yaml.YAMLError as exc:
            problems.append(f"{path.name}: YAML error: {exc}")
            continue
        for i, raw in enumerate(data):
            if not isinstance(raw, dict):
                problems.append(f"{path.name}[{i}]: not a mapping")
                continue
            cat = str(raw.get("category", "")).strip()
            feat = str(raw.get("feature", "")).strip()
            if cat not in CATEGORIES or not feat:
                problems.append(f"{path.name}[{i}]: bad category '{cat}' or empty feature")
                continue
            items.append({
                "tool": norm_tool(str(raw.get("tool", path.stem))),
                "category": cat,
                "feature": feat,
                "description": str(raw.get("description", "")).strip(),
                "engines": norm_engines(raw.get("engines")),
                "source_url": str(raw.get("source_url", "")).strip(),
                "_tok": tokens(feat),
            })
    return items, problems


def cluster(items: list[dict], threshold: float) -> list[list[dict]]:
    """Greedy clustering per category. A cluster holds at most one entry per tool: each research
    file already lists a tool's capabilities as distinct, so two entries of the same tool never merge."""
    df = Counter(t for it in items for t in set(it["_tok"]))
    n = len(items) or 1
    idf = {t: math.log(n / c) for t, c in df.items()}
    by_cat = defaultdict(list)
    for it in items:
        by_cat[it["category"]].append(it)
    clusters: list[list[dict]] = []
    for cat in CATEGORIES:
        groups: list[list[dict]] = []
        for it in by_cat.get(cat, []):
            best, best_score = None, threshold
            for group in groups:
                if any(g["tool"] == it["tool"] for g in group):
                    continue
                if not engines_compatible(group[0]["engines"], it["engines"]):
                    continue
                score = max(similarity(g, it, idf) for g in group)
                if score >= best_score:
                    best, best_score = group, score
            if best is None:
                groups.append([it])
            else:
                best.append(it)
        clusters.extend(groups)
    return clusters


def milestone_for(category: str, engines: list[str]) -> str:
    if engines != ["generic"]:
        known = [ENGINE_MILESTONE[e] for e in engines if e in ENGINE_MILESTONE]
        if known:
            return min(known, key=MILESTONE_ORDER.index)
        return "M8"  # engines outside the top 20 arrive through the plugin SDK / ODBC adapter
    return CATEGORY_MILESTONE[category]


def is_exception_candidate(text: str) -> bool:
    low = text.lower()
    return any(re.search(p, low) for p in EXCEPTION_PATTERNS)


def key_of(category: str, title: str) -> str:
    return category + "|" + " ".join(tokens(title))


def build(threshold: float) -> tuple[list[dict], list[str]]:
    items, problems = load_research()
    old = {}
    if CATALOG.exists():
        for entry in yaml.safe_load(CATALOG.read_text(encoding="utf-8")) or []:
            old[entry.get("key")] = entry
    used = Counter()
    for entry in old.values():
        prefix, num = entry["id"].rsplit("-", 1)
        used[prefix] = max(used[prefix], int(num))

    catalog = []
    assigned: set[str] = set()
    for group in cluster(items, threshold):
        # Representative: prefer DataGrip's wording, then the most detailed description.
        rep = sorted(group, key=lambda g: (g["tool"] != "DataGrip", -len(g["description"])))[0]
        engines = sorted({e for g in group for e in g["engines"]} - {"generic"}) or ["generic"]
        tools = sorted({g["tool"] for g in group},
                       key=lambda t: TOOL_ORDER.index(t) if t in TOOL_ORDER else 99)
        key = key_of(rep["category"], rep["feature"])
        prev = old.get(key)
        if prev and prev["id"] in assigned:  # same normalised title in an engine-incompatible cluster
            prev = None
        if prev:
            fid = prev["id"]
        else:
            prefix = CATEGORIES[rep["category"]]
            used[prefix] += 1
            fid = f"{prefix}-{used[prefix]:04d}"
        assigned.add(fid)
        text = " ".join([rep["feature"], rep["description"]] + [g["feature"] for g in group])
        entry = {
            "id": fid,
            "key": key,
            "title": rep["feature"],
            "description": rep["description"],
            "category": rep["category"],
            "engines": engines,
            "source_tools": tools,
            "source_urls": sorted({g["source_url"] for g in group if g["source_url"]}),
            "variants": sorted({g["feature"] for g in group} - {rep["feature"]}),
            "milestone": (prev or {}).get("milestone") or milestone_for(rep["category"], engines),
            "acceptance": (prev or {}).get("acceptance"),
            "tests": (prev or {}).get("tests", []),
            "status": (prev or {}).get("status")
            or ("exception-candidate" if is_exception_candidate(text) else "planned"),
        }
        catalog.append(entry)
    # Requirements from the project owner come from no reference tool: they are kept as written, with their IDs.
    catalog += [entry for entry in old.values() if entry.get("origin") == "owner" and entry["id"] not in assigned]
    apply_decisions(catalog)
    apply_overrides(catalog)
    catalog.sort(key=lambda e: (list(CATEGORIES).index(e["category"]), e["id"]))
    return catalog, problems


def apply_overrides(catalog: list[dict]) -> None:
    """Manual milestone/status corrections (docs/features/milestone-overrides.yaml)."""
    overrides = yaml.safe_load(OVERRIDES.read_text(encoding="utf-8")) if OVERRIDES.exists() else {}
    known = {e["id"] for e in catalog}
    for fid in overrides:
        if fid not in known:
            print(f"WARN override for unknown feature {fid}", file=sys.stderr)
    for e in catalog:
        o = overrides.get(e["id"])
        if not o:
            continue
        if "milestone" in o:
            e["milestone"] = o["milestone"]
        if "status" in o:
            e["status"] = o["status"]


def apply_decisions(catalog: list[dict]) -> None:
    """Owner-approved exception decisions override the automatic status (and milestone hints)."""
    proposals = yaml.safe_load(PROPOSALS.read_text(encoding="utf-8")) if PROPOSALS.exists() else {}
    for e in catalog:
        prop = proposals.get(e["id"])
        if not prop or prop.get("decision") != "approved":
            continue
        kind = prop["proposal"]
        e["status"] = "planned" if kind == "implement" else kind
        hint = re.search(r"\((M\d+)", str(prop.get("reason", "")))
        if kind in ("implement", "equivalent") and hint:
            e["milestone"] = hint.group(1)
        elif kind == "plugin-post-1.0":
            e["milestone"] = "post-1.0"
        elif kind == "out-of-scope":
            e["milestone"] = None


def write_outputs(catalog: list[dict]) -> None:
    header = ("# DUDE feature catalog — generated by scripts/catalog/build_catalog.py from docs/features/research/.\n"
              "# Edit milestone/acceptance/tests/status here; re-running the script keeps those fields and IDs.\n")
    CATALOG.write_text(header + yaml.safe_dump(catalog, sort_keys=False, allow_unicode=True, width=120),
                       encoding="utf-8")

    tools_present = [t for t in TOOL_ORDER if any(t in e["source_tools"] for e in catalog)]
    tools_present += sorted({t for e in catalog for t in e["source_tools"]} - set(tools_present))
    per_tool = Counter(t for e in catalog for t in e["source_tools"])
    per_ms = Counter(e["milestone"] or "none" for e in catalog)
    per_status = Counter(e["status"] for e in catalog)

    lines = ["# Feature matrix", "",
             "Generated from [`catalog.yaml`](catalog.yaml). ✔ = the tool has the capability. "
             "**DataGrip** is listed first because it gets special attention.", "",
             f"**{len(catalog)} distinct features** · by status: "
             + ", ".join(f"{k} {v}" for k, v in sorted(per_status.items())), "",
             "| Tool | Features in catalog |", "|---|---|"]
    lines += [f"| {t} | {per_tool[t]} |" for t in tools_present]
    lines += ["", "| Milestone | Features |", "|---|---|"]
    lines += [f"| {m} | {per_ms[m]} |" for m in MILESTONE_ORDER + ["post-1.0", "none"] if per_ms[m]]
    short = {t: SHORT.get(t, t[:4].upper()) for t in tools_present}
    lines += ["", "Column key: " + ", ".join(f"{short[t]} = {t}" for t in tools_present), ""]
    for cat in CATEGORIES:
        rows = [e for e in catalog if e["category"] == cat]
        if not rows:
            continue
        lines += [f"## {cat} ({len(rows)})", "",
                  "| ID | Feature | Engines | MS | " + " | ".join(short[t] for t in tools_present) + " |",
                  "|---|---|---|---|" + "---|" * len(tools_present)]
        for e in rows:
            marks = " | ".join("✔" if t in e["source_tools"] else "" for t in tools_present)
            title = e["title"].replace("|", "\\|")
            lines.append(f"| {e['id']} | {title} | {', '.join(e['engines'])} | {e['milestone'] or '—'} | {marks} |")
        lines.append("")
    MATRIX.write_text("\n".join(lines), encoding="utf-8")

    proposals = yaml.safe_load(PROPOSALS.read_text(encoding="utf-8")) if PROPOSALS.exists() else {}
    exc = [e for e in catalog if e["status"] in ("exception-candidate", "equivalent", "out-of-scope",
                                                  "plugin-post-1.0") or e["id"] in proposals]
    counts = Counter((proposals.get(e["id"]) or {}).get("proposal", "undecided") for e in exc)
    out = ["# Exception candidates", "",
           "Features that depend on a vendor's own cloud service, server product, licensing system or "
           "runtime (for example the JVM). Every decision below was approved by the owner on 2026-12-01; "
           "nothing is dropped silently.", "",
           "- **implement**: false positive, or doable with public APIs/SQL. Becomes a normal feature.",
           "- **equivalent**: a DUDE-native design gives the same outcome.",
           "- **plugin-post-1.0**: needs a separate vendor server product. Optional plugin after 1.0.",
           "- **out-of-scope**: contradicts an owner decision, or the product no longer exists.", "",
           "Totals: " + ", ".join(f"{k} {v}" for k, v in sorted(counts.items())), "",
           "| ID | Feature | Tools | Proposed | Reason | Decision |", "|---|---|---|---|---|---|"]
    for e in exc:
        title = e["title"].replace("|", "\\|")
        prop = proposals.get(e["id"]) or {}
        reason = str(prop.get("reason", "")).replace("|", "\\|")
        out.append(f"| {e['id']} | {title} | {', '.join(e['source_tools'])} | "
                   f"{prop.get('proposal', 'undecided')} | {reason} | {prop.get('decision', 'pending')} |")
    EXCEPTIONS.write_text("\n".join(out) + "\n", encoding="utf-8")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--threshold", type=float, default=0.4)
    ap.add_argument("--check", action="store_true", help="only validate research files")
    args = ap.parse_args()
    catalog, problems = build(args.threshold)
    for p in problems:
        print("WARN", p, file=sys.stderr)
    if args.check:
        return 1 if problems else 0
    write_outputs(catalog)
    raw = sum(len(e["variants"]) + 1 for e in catalog)
    print(f"{len(catalog)} catalog features from ~{raw} research entries; {len(problems)} warnings")
    return 0


if __name__ == "__main__":
    sys.exit(main())
