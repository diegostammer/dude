# Database version compatibility

**Policy:** DUDE must connect to *any* version of a supported engine.

1. **Detect, don't assume.** On connect, every driver builds a server profile: version, edition and flavour (for example Aurora, Azure SQL, or MariaDB versus MySQL). Features are enabled by probing the server, not by guessing.
2. **Versioned queries.** Introspection, DDL generation, execution plans and administration use query sets selected by server version. Features that a server does not have are hidden, not broken.
3. **Legacy paths.** When the modern client library cannot talk to an old server, DUDE falls back to a legacy path, for example:
   - FreeTDS/ODBC for very old SQL Server and Sybase
   - an older Oracle client for Oracle 9i–11.1
   - legacy authentication for old MySQL servers
   - reduced type loading for very old PostgreSQL

   Different driver versions run side by side, each in its own isolated load context.
4. **Tested oldest → newest.** Every release is tested against each engine's versions, from the oldest to the newest that has a container image. Versions without images are covered by recorded protocol fixtures and optional live tests.

## Tested matrix

The table is filled in as each engine milestone lands.

| Engine | Oldest tested | Newest tested | Legacy path | Notes |
|---|---|---|---|---|
| PostgreSQL | 9.1 | 18 | none needed (version-gated catalog queries) | `scripts/pg-matrix.sh`: the driver suite passes on all 15 versions with a container image (9.1–18). 8.4 and 9.0 have no published image. |
| MySQL / MariaDB | — | — | — | M3 |
| SQL Server | — | — | — | M4 |
| Oracle | — | — | — | M5 |

### PostgreSQL: what changes with the version

Gaps the matrix found and how the driver handles them:

| Version | Difference | Handling |
|---|---|---|
| before 9.2 | `pg_stat_activity` has `procpid` and `current_query`, no `state`; custom settings need server configuration; no `deadlocks`/`temp_bytes` counters | old column names, state derived from the query text, a built-in setting for the transaction probe, counters shown as 0 |
| before 9.3 | no `pg_column_is_updatable`, so Npgsql cannot describe result columns | results are read without column sources (not editable in place) |
| before 9.4 | `EXPLAIN` reports `Total Runtime` and no planning time | both spellings are read |
| before 9.6 | no `current_setting(name, missing_ok)`, no wait events or `pg_blocking_pids` | one-argument form; lock waits shown as "Lock" |
| before 10 | no identity columns, declarative partitioning, `pg_sequences` or `backend_type` | features hidden; sequence DDL not generated |
| before 11 | no procedures, `prokind` or covering indexes | `proisagg`/`proiswindow` used instead |
| before 12 | no generated columns or `EXPLAIN (SETTINGS)` | omitted |
| 17+ | domain `NOT NULL` is also a `pg_constraint` row | only `CHECK` constraints are read as domain checks |

