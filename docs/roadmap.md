# Roadmap

DUDE is delivered in milestones. Each milestone is one pull request that passes the local CI, the coverage gate and the feature-catalog gate. Milestones are built in the order of this table.

| Milestone | Scope |
|---|---|
| **M0** | Research and repository: feature catalog of 16 reference tools, compatibility policy, licensing |
| **M1** | Desktop skeleton:<br>- Avalonia shell, docking, themes, keymaps (default/Vim/Emacs), command palette, search everywhere<br>- settings, secret storage, i18n (en, pt-BR)<br>- packaging for every platform, CI |
| **M2** | Core + **PostgreSQL**:<br>- connections (SSH/TLS), explorer, query console, streaming grid with transactional editing<br>- import/export, history, production safe mode<br>- first SQL language services, PostgreSQL administration |
| **M3** | **MySQL / MariaDB**: driver, language services, administration (build order: [milestones/m3.md](milestones/m3.md)) |
| **M4** | **SQL Server**: driver, language services, administration (Agent, XEvents, Query Store, …); plan in [milestones/m4.md](milestones/m4.md) |
| **M5** | **Oracle**: driver, language services, administration, PL/SQL debugging and profiling |
| **M6** | Deep code intelligence: inspections and quick-fixes, intentions, refactorings, navigation, live templates, local history, Git, diff; opt-in Jev decision provider (completion ranking, statement risk, inspection triage, natural-language routing; CODE-0206..0210) |
| **M8** | Plugin SDK: plugin host, generic ADO.NET and ODBC adapters, SDK and conformance-kit packages |
| **M9** | Productivity and analysis: data generator, profiling, data dictionary, charts/dashboards, notebooks, scheduler, AI assistant, MCP server, multi-server query, result diff |
| **M10** | SQLite, MongoDB, Redis |
| **M11** | Snowflake, Db2, Elasticsearch/OpenSearch, Cassandra/ScyllaDB, ClickHouse, DuckDB |
| **M12** | Databricks, BigQuery, DynamoDB, Neo4j, SAP HANA, Teradata, InfluxDB |
| **M7** | Designers and modelling (built after M12, once every engine is in):<br>- table/object designers, ER and data modelling<br>- schema/data compare and sync, transfer, dump/restore, visual query builder, visual plans |
| **M13** | 1.0: feature catalog complete, all installers, auto-update, user guide |
| **M14** | Version- and variant-aware SQL lint and statement help for every engine:<br>- the console lints each statement against the engine, exact version and variant (e.g. Aurora PostgreSQL/MySQL with their own commands, SQL Server on-premises vs Azure SQL Database/Managed Instance, Oracle editions, and every other engine), including deprecated and removed syntax<br>- a help listing every statement and command per engine, version and variant, with context help at the caret<br>- catalogue: CODE-0202–CODE-0205, EDIT-0265, EDIT-0266 |
| **M15** | A plan viewer for every engine:<br>- one viewer draws each engine's execution plan as an operator tree with estimated and actual rows, cost and time, hot spots and warnings, from the engine's own plan source and version<br>- operator details, raw text/JSON/XML forms, saved plans opened without a connection, export<br>- compare plans side by side and keep a plan history per statement<br>- engines without SQL plans get their nearest equivalent (profiles, traces, explain, capacity) in the same viewer<br>- catalogue: MONI-0141–MONI-0145 |
| **M16** | Data modelling for every engine:<br>- a model targets any supported engine, version and variant, with its own types, object kinds, options and validation<br>- reverse engineering from live databases and schema scripts, forward engineering and synchronisation, on every engine<br>- converting a model from one engine to another, with a report of what could not be mapped<br>- models of their own kind for document, key-value, wide-column, search and graph engines<br>- catalogue: MODL-0125–MODL-0130 |
| **M17** | Feature parity across engines, with one look and feel:<br>- every feature built for one engine exists for every other engine with the same or a similar capability<br>- the same layout, commands, shortcuts, wording and steps on every engine; engine-specific options are additions in the same places<br>- nearest equivalents where engines differ; disabled with the reason where an engine lacks it<br>- a generated parity matrix (feature × engine) and a CI gate; earlier engine-specific screens unified<br>- catalogue: UIUX-0142–UIUX-0147 |

Pre-releases (0.x) are planned after M2, M5, M10 and M7.
