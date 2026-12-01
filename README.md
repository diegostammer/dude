# DUDE

**DUDE Understands Database Engines.** DUDE is a free, open-source desktop database manager for Windows, macOS and Linux.

> **Status: pre-alpha (M0 — research and planning).** There is nothing to install yet. Follow the [roadmap](docs/roadmap.md).

## Goals

- **One desktop app for every database you run.** The first wave is PostgreSQL, MySQL/MariaDB, SQL Server and Oracle. After that come SQLite, MongoDB, Redis, Snowflake, Db2, Elasticsearch/OpenSearch, Cassandra/ScyllaDB, ClickHouse, DuckDB, Databricks, BigQuery, DynamoDB, Neo4j, SAP HANA, Teradata and InfluxDB. A driver plugin SDK, plus generic ADO.NET and ODBC adapters, covers everything else.
- **Any server version.** Drivers detect the server version and adapt. Each engine is tested from its oldest to its newest available release; see [compatibility](docs/compatibility.md).
- **Feature-complete.** DUDE aims to cover the combined feature set of the database tools DBAs and developers already use. Every feature is tracked in a public [feature catalog](docs/features/) and backed by automated tests.
- **Built for DBAs and developers alike.**
  - SQL editing with deep code intelligence
  - Data editing that's safe by default
  - Modelling, compare/sync, migrations, monitoring and administration

## Platforms

| OS | Architectures | Packages |
|---|---|---|
| Windows 10/11 | x64, x86, ARM64 | installer, portable zip |
| macOS 12+ | Apple Silicon, Intel | .dmg |
| Linux | x64, ARM64 | .deb, .rpm, AppImage, Arch Linux (AUR) |

## Technology

- C# on .NET 10
- [Avalonia UI](https://avaloniaui.net/) for a native cross-platform interface
- Official or community ADO.NET drivers for each engine

## License

DUDE is free software, released under the [GNU General Public License v3.0 or later](LICENSE), with an [additional permission](LICENSING.md) that allows connecting through vendors' proprietary database client libraries. Those libraries are never bundled; they are downloaded on first use.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Security issues: see [SECURITY.md](SECURITY.md).
