# Feature catalog

DUDE aims to implement every capability of 16 reference database tools:
- Navicat Premium, MySQL Workbench, SSMS, DBeaver, Tabularis, **DataGrip**, Beekeeper Studio, DBX, DbGate
- Oracle SQL Developer, TablePro, DbVisualizer, Azure Data Studio, PL/SQL Developer, HeidiSQL, TOAD

This folder makes that goal measurable.

| File | What it is |
|---|---|
| `research/<tool>.yaml` | Capability inventory per tool, written in our own words, with a source URL for every entry |
| `catalog.yaml` | De-duplicated catalog. One entry per capability, with ID, sources, engines, milestone, acceptance criteria, tests and status |
| `matrix.md` | Generated feature × tool matrix, with DataGrip first |
| `exceptions.md` | Features tied to a vendor's own cloud service or server product. Each needs an explicit decision: implement, equivalent, or out-of-scope |

## Catalog entry

```yaml
- id: EDIT-0042            # stable: category prefix + number
  title: …
  description: …
  category: sql-editor
  engines: [generic]       # or [postgresql, mysql, …]
  source_tools: [DataGrip, DBeaver]
  source_urls: [https://…]
  milestone: M2
  acceptance: |            # Given/When/Then, written before the milestone starts
    Given …  When …  Then …
  tests: [Dude.Sql.Tests.CompletionTests.Suggests_columns_after_alias]
  status: planned          # planned | in-progress | done | exception-candidate | equivalent | out-of-scope
```

## Rebuilding

```bash
scripts/catalog/build_catalog.py           # merge research → catalog/matrix/exceptions (IDs stay stable)
scripts/catalog/build_catalog.py --check   # validate research files only
```

Tests reference catalog IDs with `[Feature("EDIT-0042")]`. Once milestone M1 adds the test projects, the CI gate fails when a feature of a finished milestone has no passing test.
