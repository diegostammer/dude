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
| MySQL / MariaDB | MySQL 5.5, MariaDB 5.5 | MySQL 9, MariaDB 11 | none needed (catalog features probed, version-gated syntax) | `scripts/mysql-matrix.sh` runs the driver suite on MySQL 5.5, 5.6, 5.7, 8.0, 8.4 and 9 and MariaDB 5.5, 10.3, 10.6, 10.11 and 11; see the table below. |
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

### MySQL and MariaDB: what changes with the version

The driver reads `information_schema` to find which catalog tables and columns exist, and uses the version only for
syntax that the catalog cannot show (EXPLAIN formats, roles, `SHOW CREATE USER`, password expiry). Gaps the matrix found
and how the driver handles them:

| Version | Difference | Handling |
|---|---|---|
| MySQL before 5.6, MariaDB before 10.1 | no `EXPLAIN FORMAT=JSON` | the traditional table is the default; asking for JSON is refused |
| MySQL before 5.7, MariaDB before 10.2 | the images ship yaSSL (TLS 1.0 only); one trigger per timing (`ACTION_ORDER` is 0); no `SHOW CREATE USER` | TLS tests skipped there; trigger order omitted; account DDL is its `SHOW GRANTS` lines only |
| MySQL before 5.7, MariaDB | statements that read no table keep the previous statement's diagnostics | the session clears stale warnings before the next request |
| MySQL before 8.0, MariaDB before 10.2 | no `CHECK_CONSTRAINTS`, generated columns or functional indexes in the catalog | those columns and properties are omitted |
| MySQL before 8.0 | locks in `INNODB_LOCKS`/`INNODB_LOCK_WAITS` (removed in 8.0) | `performance_schema.data_locks`/`data_lock_waits` on 8.0+, the InnoDB tables before |
| MySQL before 8.0.16 / 8.0.18 | no `EXPLAIN FORMAT=TREE` / `EXPLAIN ANALYZE` | formats hidden; MariaDB uses `ANALYZE FORMAT=JSON` (10.1+) |
| MySQL 5.7 (official images, OpenSSL 1.0) | no ECDHE key exchange; .NET on Linux offers only ECDHE suites by default | DHE suites with AES-GCM are offered as well unless the data source sets its own cipher list |
| MariaDB before 10.5.10 | `CHECK_CONSTRAINTS` has no `LEVEL` column | probed; every check reads as a table check |
| MySQL 8.0+ | `caching_sha2_password` by default; needs TLS or the server's RSA key | the RSA key file or public-key retrieval (a connection option) |
| MySQL (all) | `disconnect_on_expired_password=ON` refuses expired logins before a session exists | reported as an expired password: an administrator must set a new one |
| MySQL 9 | `explain_format` defaults to `TREE` and `explain_json_format_version` to 2 | the traditional table is asked for by name (`FORMAT=TRADITIONAL`, MySQL 5.7+); JSON version 2 (the iterator tree) is read as well as version 1 |
| MariaDB 10.3+ | sequences and system-versioned tables | listed as sequences and tables |

Small join plans differ by version (older optimizers scan both tables into a join buffer), so the plan tests check the
mapping of each access type rather than one fixed plan.
