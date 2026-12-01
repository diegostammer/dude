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
| PostgreSQL | — | — | — | M2 |
| MySQL / MariaDB | — | — | — | M3 |
| SQL Server | — | — | — | M4 |
| Oracle | — | — | — | M5 |
