# Feature matrix

Generated from [`catalog.yaml`](catalog.yaml). ✔ = the tool has the capability. **DataGrip** is listed first because it gets special attention.

**3240 distinct features** · by status: equivalent 31, exception-candidate 16, out-of-scope 13, planned 3168, plugin-post-1.0 12

| Tool | Features in catalog |
|---|---|
| DataGrip | 740 |
| Navicat Premium | 289 |
| MySQL Workbench | 281 |
| SSMS | 454 |
| DBeaver | 343 |
| Tabularis | 130 |
| Beekeeper Studio | 98 |
| DBX | 152 |
| DbGate | 146 |
| Oracle SQL Developer | 181 |
| TablePro | 98 |
| DbVisualizer | 258 |
| Azure Data Studio | 194 |
| PL/SQL Developer | 157 |
| HeidiSQL | 80 |
| TOAD | 209 |

| Milestone | Features |
|---|---|
| M1 | 95 |
| M2 | 924 |
| M3 | 266 |
| M4 | 483 |
| M5 | 460 |
| M6 | 207 |
| M8 | 101 |
| M9 | 253 |
| M10 | 105 |
| M11 | 17 |
| M12 | 12 |
| M7 | 249 |
| M13 | 20 |
| M14 | 6 |
| M15 | 5 |
| M16 | 6 |
| M17 | 6 |
| post-1.0 | 12 |
| none | 13 |

Column key: **DG** = DataGrip, NAV = Navicat Premium, MWB = MySQL Workbench, SSMS = SSMS, DBV = DBeaver, TBS = Tabularis, BKS = Beekeeper Studio, DBX = DBX, DBG = DbGate, OSD = Oracle SQL Developer, TBP = TablePro, DVIS = DbVisualizer, ADS = Azure Data Studio, PLSD = PL/SQL Developer, HEI = HeidiSQL, TOAD = TOAD

## connectivity (344)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| CONN-0001 | Connection dialog with saved profiles | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0002 | Connection string input | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0003 | Driver advanced properties table | sqlserver | M4 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  | ✔ | ✔ |  |  |  |
| CONN-0004 | Encryption options strict/mandatory/optional | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0005 | Secure enclave connection settings | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0006 | Microsoft SQL Server authentication modes | sqlserver | M4 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0007 | Kerberos and Windows authentication (Business) | mariadb, mongodb, mysql, sqlserver | M3 |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  | ✔ |  |
| CONN-0008 | Linked Azure accounts | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0009 | Sovereign and custom Azure cloud endpoints | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0010 | Firewall rule creation prompt | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0011 | Change expired password at login | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0012 | SQL Server alias support | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0013 | Multiple profiles to same target | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0014 | Connection pooling and clear pool command | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0015 | Dataverse TDS endpoint connectivity | dataverse | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0016 | Power BI datamart connectivity | powerbi | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0017 | Launch from command line with connection arguments | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0018 | URI launch handler | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0019 | Connect to PostgreSQL | postgresql | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0020 | Connect to MySQL | mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0021 | Connect to Azure Cosmos DB for MongoDB | mongodb | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0022 | Connect to Azure Data Explorer | kusto | post-1.0 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0023 | Connect to Log Analytics workspaces | loganalytics | post-1.0 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0024 | Connect to TimescaleDB | postgresql | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CONN-0025 | Engine coverage across free and paid tiers | bigquery, cassandra, clickhouse, cockroachdb, duckdb, dynamodb, firebird, libsql, mariadb, mongodb, mysql, oracle, postgresql, redis, redshift, snowflake, sqlanywhere, sqlite, sqlserver, surrealdb, tidb, trino | M13 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0026 | Built-in SSH tunnel | oracle | M5 | ✔ |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  | ✔ |
| CONN-0027 | SSH through a jump host | generic | M2 | ✔ |  |  |  | ✔ |  | ✔ |  |  |  | ✔ |  |  |  |  |  |
| CONN-0028 | Reads ~/.ssh/config | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |
| CONN-0029 | SSH authentication options | generic | M2 |  |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |
| CONN-0030 | SSL modes and custom certificates | mysql, postgresql | M2 |  | ✔ | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0031 | Saved connections with optional password saving | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0032 | Import connection from database URL | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0033 | Socket or TCP connection mode | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0034 | Bundled demo database | sqlite | M10 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0035 | Open database files and URLs from the OS | sqlite | M10 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0036 | SQLite create-or-open database file | sqlite | M10 |  | ✔ |  |  |  | ✔ | ✔ |  | ✔ |  |  |  |  |  |  |  |
| CONN-0037 | SQLite runtime extensions (opt-in) | sqlite | M10 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0038 | AWS IAM authentication for RDS (Business) | mysql, postgresql | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0039 | Azure Entra ID authentication (Business) | mysql, postgresql, sqlserver | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0040 | CockroachDB JWT authentication | cockroachdb | M8 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0041 | Redis connections with ACL users and TLS | redis | M10 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CONN-0042 | Data source as a saved connection configuration | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0043 | Central Data Sources and Drivers dialog | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0044 | Test Connection with copyable diagnostics | generic | M2 | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0045 | Connection type selector (fields vs URL only) | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0046 | Paste a JDBC URL to fill connection fields | generic | M2 | ✔ |  |  |  |  | ✔ |  |  |  |  | ✔ | ✔ |  |  |  |  |
| CONN-0047 | Password storage policies | generic | M2 | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0048 | Set empty password | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0049 | Duplicate data source including password | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0050 | Project-level and global data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0051 | Copy and paste data sources as XML via clipboard | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0052 | Export and import global data sources as ZIP | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0053 | Data source templates stored in the user account | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0054 | Group data sources into nested folders | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0055 | Colour-code a data source | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0056 | Read-only connection mode | oracle | M5 | ✔ |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  | ✔ |  |  |
| CONN-0057 | Single database mode | greenplum, postgresql, redshift, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0058 | Connection time zone | oracle, snowflake | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0059 | Keep-alive query with interval | mysql | M3 | ✔ |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0060 | Auto-disconnect after inactivity | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0061 | Startup script on connect with macros | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0062 | Schema switching mode | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0063 | Session control modes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0064 | Session templates | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0065 | Before-connection tasks | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0066 | Per data source SQL code style | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0067 | Driver VM options, environment variables and working directory | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0068 | SSH authentication with password, key pair or agent | mariadb, mongodb, mysql, oracle, postgresql, redis, sqlserver | M2 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0069 | SSL/TLS with CA, client certificate and key | mariadb, mongodb, mysql, postgresql, redis | M2 | ✔ | ✔ |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0070 | Truststore choice for SSL | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0071 | Kubernetes port forwarding for data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0072 | Bundled and downloadable JDBC drivers | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0073 | Choose a specific driver version | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0074 | Custom user drivers | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0075 | Driver URL templates | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0076 | Maven mirror support for driver download | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0077 | Driver default options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0078 | Show driver usages | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0079 | Change driver for a data source | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0080 | Send application info to server | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0081 | Use IDE proxy settings for drivers | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0082 | Generic connectivity for basic-support databases | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0083 | Problems panel for data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0084 | Cloud provider accounts as connection sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0085 | AWS cloud authentication options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0086 | Google Cloud connection for Cloud SQL and BigQuery | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0087 | Azure connection via plugin | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0088 | Command-line listing of data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0089 | Command-line create, modify and delete data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0090 | Create data sources with AI agents | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0091 | Azure SQL with Azure Active Directory authentication | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0092 | SQL Server LocalDB connections | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0093 | PostgreSQL pgpass and Kerberos authentication | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0094 | MySQL Unix socket and named pipe connections | mariadb, mysql | M3 | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0095 | Oracle TNS and tnsnames.ora connections | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0096 | Oracle OCI (thick) driver mode | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0097 | Oracle Cloud wallet connections | oracle | M5 | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0098 | Oracle Kerberos authentication | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0099 | Amazon Redshift IAM, AWS profile and SAML/Okta authentication | redshift | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0100 | Snowflake authenticator, key pair and SSO/MFA | snowflake | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0101 | BigQuery authentication methods | bigquery | M12 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0102 | MongoDB authentication mechanisms | mongodb | M10 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0103 | MongoDB Atlas SRV connection strings | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0104 | Redis standalone and cluster connections | redis | M10 | ✔ | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0105 | DuckDB in-memory or file connections | duckdb | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0106 | SQLite file database with create-copy and WSL paths | sqlite | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0107 | Cassandra keyspace connections with SSL | cassandra | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0108 | Amazon DynamoDB and DocumentDB connections | documentdb, dynamodb | M12 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0109 | Broad list of fully supported engines | cassandra, clickhouse, cockroachdb, cosmosdb, d1, duckdb, dynamodb, firebird, firestore, libsql, mariadb, mongodb, mysql, oracle, postgresql, redis, redshift, sqlite, sqlserver | M13 | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0110 | Transaction mode and isolation level per data source | generic | M2 | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0111 | Shorten connection names in tab titles | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0112 | SQL Server shared memory via .NET-based driver | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0113 | Oracle connect with specific role | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0114 | Snowflake role and warehouse switching | snowflake | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0115 | Tilde paths in certificate and key fields | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0116 | Non-RSA SSL certificates | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0117 | Data source comment field | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0118 | Google Cloud SQL via proxy or Java connector | mysql, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0119 | New connection wizard with searchable driver catalog | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0120 | Test connection before saving | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0121 | Server connection form with host, port and credentials | generic | M2 |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0122 | Connection naming with variables, description and target project | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0123 | Create a connection from a natural-language AI chat request | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0124 | Edit, rename, copy/paste and delete saved connections | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0125 | Connect, disconnect and disconnect-all actions | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0126 | Commit, roll back or cancel prompt for open transactions on disconnect/reconnect | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0127 | Invalidate and reconnect a stale session | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0128 | Connection types (Development, Test, Production and custom) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0129 | Per-type default auto-commit setting | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0130 | Idle transaction auto-termination | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0131 | Idle connection auto-close | sqlserver | M4 |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0132 | Connection initialization settings (isolation level, default catalog/schema, keep-alive) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0133 | Bootstrap queries run at session start | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0134 | Password obtained from a shell command | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0135 | Multiple authentication models | sqlserver | M4 |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0136 | SSH advanced options (implementation, host-key bypass, keep-alive, timeout) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0137 | Manual local/remote port forwarding for SSH | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0138 | Shared SSH tunnels and tunnel explorer | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0139 | SSL verification toggles (self-signed, skip hostname check, force TLS 1.2, public key retrieval) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0140 | Truststore management and custom certificate import | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0141 | Per-connection SOCKS/HTTP proxy | generic | M2 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0142 | Global network proxy and bypass list | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0143 | Separate proxy for driver downloads | generic | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0144 | Kubernetes port-forward connections (PRO) | generic | M2 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0145 | AWS SSM Session Manager tunnel (PRO) | generic | M2 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0146 | Reusable network profiles (global and project-scoped) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0147 | Driver manager (create, copy, edit, delete, restore drivers) | generic | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0148 | Custom driver definition (class, URL template, default port, embedded/no-auth flags) | generic | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0149 | Driver libraries from JAR files, folders or Maven artifacts | generic | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0150 | Automatic driver download and version switching | generic | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0151 | Driver dialect tuning parameters | generic | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0152 | ODBC data sources (PRO) | odbc | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0153 | Separate metadata and per-editor connections | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0154 | Expired password prompt and replacement on connect | db2, hana, mysql, oracle | M3 |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0155 | Selectable trust store source (Java, macOS Keychain, Windows stores, custom) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0156 | ODBC via OS DSN or manual settings (PRO) | odbc | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0157 | Cloud explorer for AWS, GCP and Azure (Ultimate) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0158 | Query flat files as tables (CSV, JSON, Parquet, XML, XLSX) | csv, json, parquet, xlsx, xml | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0159 | Companion .ddl files describing flat-file schemas | csv | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0160 | Import connections from other tools | generic | M2 |  |  |  |  | ✔ | ✔ |  | ✔ |  |  | ✔ | ✔ |  |  |  |  |
| CONN-0161 | Default database and single-database view | sqlserver | M4 |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0162 | SSH tunnel and SSL connection options | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0163 | Cloud identity authentication (Azure Managed Identity, Amazon IAM, Entra) | mysql, postgresql, sqlserver | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0164 | Export and import connection lists | oracle, sqlserver | M4 |  |  |  | ✔ |  | ✔ |  |  | ✔ |  |  |  |  | ✔ |  | ✔ |
| CONN-0165 | Files as a data source (CSV, XML, JSON, JSONL, ZIP, Excel) | csv, json, xlsx, xml | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0166 | Automatic SSL for Azure databases | mysql, postgresql, sqlserver | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CONN-0167 | Create connection from driver list | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0168 | Server info or URL settings format | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0169 | Database type auto-detect | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0170 | Connection notes | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0171 | Connect several connections at once | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0172 | Connections navigator with folders | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |
| CONN-0173 | Driver Manager | generic | M8 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0174 | Multiple versions of one driver | generic | M8 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0175 | Connection and database-type properties | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0176 | Metadata cache | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0177 | SSL/TLS encryption via driver | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0178 | JVM-wide truststore | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0179 | Test SSH configuration | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0180 | SSO, MFA and browser-based auth | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0181 | Single shared physical connection | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0182 | Validation and keep-alive SQL | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0183 | IFILE support in TNS names | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| CONN-0184 | Variables in connection fields | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0185 | Connection hooks | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0186 | Bulk edit connections | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0187 | Change database password | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0188 | Password save policy | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0189 | Master password and password vault | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0190 | Lock vault and master password rules | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0191 | Shared connection folders | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0192 | Confirm before connecting from scripts | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0193 | Delimited identifiers and qualification settings | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0194 | Production permission mode | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CONN-0195 | 100+ engines via native, agent and JDBC drivers | bigquery, cassandra, clickhouse, cockroachdb, couchdb, d1, dameng, databricks, db2, doris, duckdb, elasticsearch, etcd, firebird, hana, hive, influxdb, mariadb, milvus, mongodb, mysql, neo4j, oceanbase, opengauss, oracle, postgresql, qdrant, questdb, redis, redshift, snowflake, spanner, sqlite, sqlserver, starrocks, tdengine, teradata, tidb, trino, vertica, weaviate, zookeeper | M13 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0196 | Custom JDBC connections and vendor JAR import | generic | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0197 | Driver manager with one-click installs | generic | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0198 | Managed JRE per driver | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0199 | Connection URL parsing | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0200 | Test-then-save connection workflow | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0201 | Layered tunnels and proxies | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0202 | SSH tunnels with ProxyJump and reusable SSH profiles | generic | M2 |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0203 | Expose tunnel to LAN or fixed port | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0204 | PHP HTTP tunnel | mysql, postgresql | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0205 | Remote SQLite over SSH | sqlite | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0206 | Auto reconnect and idle disconnect | mysql, oracle | M3 |  |  | ✔ |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  | ✔ |
| CONN-0207 | Separate database and AI proxy settings | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CONN-0208 | Multi-engine connectivity | firebird, interbase, mariadb, mysql, oracle, postgresql, proxysql, redshift, snowflake, sqlite, sqlserver | M13 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0209 | Session manager with saved sessions | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0210 | Session folders with drag and drop | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0211 | Prompt for credentials option | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0212 | Compressed client/server protocol | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0213 | SQLite encryption cipher settings | sqlite | M10 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0214 | Session database filter and comment | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0215 | Selectable client library | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0216 | SSH tunnel via plink or OpenSSH | mariadb, mysql, postgresql | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0217 | SSL connection settings | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0218 | SQL Server via ODBC with encryption | sqlserver | M8 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0219 | Oracle and Snowflake via ODBC (experimental) | oracle, snowflake | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0220 | Multiple connections in one window | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0221 | Cleartext authentication plugin option | mariadb, mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CONN-0222 | Home screen connection tiles | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0223 | Connection groups via name prefix | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0224 | Manage Server Connections dialog | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0225 | Standard TCP/IP connection | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0226 | TCP/IP over SSH tunnel | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0227 | SSH host fingerprint verification | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0228 | SSH preferences | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0229 | LDAP user/password authentication | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0230 | LDAP SASL Kerberos authentication | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0231 | Native Kerberos authentication | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0232 | SSL key, cert, CA and cipher files | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0233 | SSL certificate wizard | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0234 | Compression protocol option | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0235 | ANSI quotes identifier option | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0236 | Connection timeout and SQL_MODE override | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0237 | Extra driver options | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0238 | Remote management via SSH or WMI | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0239 | Multiple connection profiles per connection | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0240 | Custom start, stop and status commands | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0241 | Read and connect timeout preferences | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0242 | caching_sha2_password support | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0243 | Open connection from command line | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0244 | Old authentication password update | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0245 | Single client for many relational, NoSQL and cloud engines | mariadb, mongodb, mysql, oracle, postgresql, redis, snowflake, sqlite, sqlserver | M13 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0246 | Managed cloud database presets | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0247 | Additional compatible engines | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0248 | HTTP tunnel via uploaded server script | mariadb, mysql, postgresql, sqlite | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0249 | SSH and HTTP tunnels are mutually exclusive | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0250 | Oracle Basic and TNS connection types | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0251 | Oracle connect role (SYSDBA/SYSOPER) and OS authentication | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0252 | MongoDB topology types and auth mechanisms | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0253 | Paste connection string / URI to fill connection form | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0254 | Snowflake connection methods | snowflake | M11 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0255 | Initial queries on connect | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0256 | MongoDB retryable reads/writes and timeouts | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0257 | Connection manager window with bulk actions | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0258 | Copy connection as Navicat or MongoDB URI | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0259 | Settings location per connection | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0260 | Basic, TNS, LDAP and custom JDBC URL connections | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0261 | OS authentication and proxy authentication | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0262 | SSH tunneled connections | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0263 | Advanced JDBC security | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0264 | Connection roles SYSDBA etc. | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0265 | Third-party database connections | db2, mysql, postgresql, redshift, sqlserver, teradata | M12 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0266 | TimesTen connections | timesten | M8 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0267 | NoSQL and cloud connections | generic | M12 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0268 | Third-party JDBC drivers | generic | M8 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0269 | Connections with OCI, Entra ID and Kerberos | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0270 | Licensed database packs per connection | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CONN-0271 | Multiple simultaneous sessions with connection bar | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| CONN-0272 | Window connection pinning | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CONN-0273 | Edition-based redefinition connections | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CONN-0274 | Workspace Manager connections | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CONN-0275 | Proxy user connections and set current schema | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CONN-0276 | Command-line connection, NLS_LANG, TNS_ADMIN and Instant Client parameters | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CONN-0277 | Modern connection dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0278 | Classic connection dialog toggle | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0279 | Recent connections list with sorting | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0280 | Pin favorite connections | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0281 | Custom display name for a connection | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0282 | Paste and copy connection strings | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0283 | Automatically preselect last connection | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0284 | Reset connection properties button | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0285 | Browse local and network servers | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0286 | Browse Azure resources by subscription | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0287 | Browse Microsoft Fabric workspaces | fabric | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0288 | Browse registered servers from connect window | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0289 | Encryption mode selection including strict TDS 8 | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0290 | Trust server certificate option | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0291 | Host name in certificate override | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0292 | Connection timeout and execution timeout settings | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0293 | Additional connection parameters | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0294 | Always Encrypted connection settings | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0295 | Custom color per connection | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0296 | Remember password option | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0297 | Create Azure firewall rule on connect failure | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0298 | Multiple Azure and GitHub accounts | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0299 | Azure tenant selection | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0300 | Connect to Analysis Services instances | ssas | post-1.0 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0301 | Connect to Integration Services | ssis | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0302 | Connect to Reporting Services | ssrs | post-1.0 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0303 | Connect to Azure SQL, Managed Instance, Synapse and Fabric | fabric, sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0304 | Command-line launch confirmation prompt | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0305 | Open script, project or solution files from command line | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0306 | Connection pooling for tool features | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0307 | Reconnect a disconnected query window | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0308 | Change connection of an open query editor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0309 | Local Azure SQL Database container deployment | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0310 | Open in Fabric portal or Database Hub | fabric, sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0311 | Create and delete Fabric SQL databases | fabric | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0312 | Connect to Azure Storage | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0313 | Cloud versus local connection icons | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CONN-0314 | Built-in and plugin database drivers | bigquery, cassandra, clickhouse, cockroachdb, d1, db2, duckdb, dynamodb, elasticsearch, firebird, firestore, hana, influxdb, informix, kafka, libsql, mariadb, mongodb, mysql, neo4j, oceanbase, oracle, postgresql, redis, redshift, snowflake, spanner, sqlite, sqlserver, surrealdb, teradata, tidb, trino | M8 |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0315 | Project folder scan for database settings | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0316 | Import RDS and Aurora from AWS profile | mysql, postgresql | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0317 | TLS modes up to identity verification | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0318 | SOCKS5, Cloudflare Access, Cloud SQL Auth Proxy and custom commands | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0319 | Cloud identity sign-in | bigquery, mariadb, mysql, postgresql, spanner, sqlserver | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0320 | Environment variable placeholders (Pro) | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0321 | Connect and query timeouts with server-side cancel | mysql, postgresql, sqlite | M2 |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |
| CONN-0322 | Connection profiles with keychain password storage | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0323 | Open data files as tables | csv, json, parquet | M8 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0324 | Grid and list connection manager with search | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0325 | Open a connection in its own window | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0326 | Duplicate, edit, disconnect and delete connections | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0327 | Shared credential profiles | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0328 | AWS RDS IAM auth and cleartext plugin for MySQL | mysql | M3 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0329 | Unix socket connections local or over SSH | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0330 | Multi-database and multi-schema connections | mariadb, mysql, postgresql | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0331 | Startup SQL per pooled connection | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0332 | PgBouncer pooler mode | postgresql | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| CONN-0333 | Login window with saved login records | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0334 | TNS, Direct and LDAP connection methods | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0335 | Clientless connection mode | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0336 | Multiple Oracle homes selection | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0337 | Wallet location and server DN match for direct connections | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0338 | Saved passwords and auto-connect on startup | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0339 | Connection colors with rule-based suggestions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0340 | Test/reconnect sessions dialog | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0341 | Favorite connections filter | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0342 | SQLNET and TNSNames editors | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0343 | Cross-platform data source catalog | databricks, db2, mysql, oracle, sap-hana, snowflake, sqlserver, teradata | M13 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CONN-0344 | BI, NoSQL, Excel and Access sources | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## explorer (228)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| EXPL-0001 | Group server and database objects | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0002 | Drag and drop between groups | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0003 | Object Explorer tree | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0004 | Object Explorer filtering | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0005 | Group databases and schemas into folders | sqlserver | M4 | ✔ |  |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0006 | Inline node actions | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0007 | Collapse all | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0008 | Expand timeout setting | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0009 | Azure resource view | postgresql, sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0010 | Object search widget | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |
| EXPL-0011 | Go to definition and peek definition | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0012 | Script as Create/Select/Drop/Alter/Execute | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0013 | Select top 1000 | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0014 | Double-click opens designer | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0015 | Ledger objects in tree | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0016 | Central Management Server | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0017 | File explorer workspace | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXPL-0018 | Entity sidebar | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXPL-0019 | Folders for connections and saved queries | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXPL-0020 | Pin items | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXPL-0021 | Introspection loads database metadata into a local model | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0022 | Choose which databases and schemas to introspect (N of M selector) | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0023 | Schema pattern syntax for introspection scope | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0024 | Regex-based filtering nodes in schema selector | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0025 | Introspection levels (names only, no sources, everything) | db2, mysql, oracle, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0026 | Automatic introspection level by schema size | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0027 | Introspection level icons in the tree | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0028 | Incremental introspection | oracle, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0029 | Smart refresh after DDL in console | oracle, sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0030 | Refresh a single object (fragment introspection) | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0031 | Auto sync of the explorer after DDL | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0032 | Periodic automatic introspection | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0033 | Load object sources for selected schema categories | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0034 | Warn when editing outdated DDL | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0035 | Track schema creation and deletion | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0036 | Pre-introspected system catalogs | db2, mariadb, mysql, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0037 | JDBC-metadata introspector fallback | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0038 | Database tree of data sources and objects | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0039 | Speed search and filter in the tree | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0040 | Object filter by type and regex | oracle, sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  | ✔ |  | ✔ |
| EXPL-0041 | Tree item kind filter | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0042 | Group table elements | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0043 | Group schema objects by kind | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0044 | Group schema objects by name prefix | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0045 | Separate procedures and functions | oracle, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0046 | Place constraints and similar objects under schema | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0047 | Alphabetical or natural sort order | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0048 | Show all namespaces including non-introspected | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0049 | Hide empty groups and intermediate nodes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0050 | Show generated objects | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0051 | Show comments instead of details | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0052 | Show schema last refresh time | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0053 | Query files folder under data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0054 | Reorder data sources and folders | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0055 | Colours on folders and objects with inheritance | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0056 | Database colour display areas | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0057 | Scroll from editor and autoscroll | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0058 | Quick documentation for database objects | mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0059 | Copy reference to qualified name | generic | M2 | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0060 | Drag object names into the editor | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0061 | Jump to query console from tree | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0062 | Go to DDL of an object | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0063 | Request and copy original DDL from server | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0064 | Generate DDL to clipboard or console | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0065 | Run function or procedure from tree | generic | M2 | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXPL-0066 | Manage shown schemas popup | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0067 | Force refresh and forget schema cache | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0068 | Introspection diagnostics and JDBC logging | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0069 | Full-text search across databases | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0070 | Full-text search match modes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0071 | Full-text search column scope | mariadb, mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0072 | Full-text search result limit and query preview | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0073 | Bookmark database objects | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0074 | Virtual foreign keys | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0075 | Virtual foreign key rules by regex | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0076 | Virtual views | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0077 | Virtual columns | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0078 | Virtual objects stored in external XML | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0079 | Empty-state quick actions and demo data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0080 | PostgreSQL search path management | postgresql, redshift | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0081 | Hide PostgreSQL internal schemas and template databases | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0082 | Files tool window with attached folders | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0083 | Attach and detach directories | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0084 | Scopes and file colours | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0085 | Projects with multiple windows | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0086 | Image viewer for files | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0087 | Folders persisted in project configuration | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0088 | Search Everywhere preview | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0089 | Data source scopes for search | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0090 | Snowflake Iceberg, dynamic and hybrid tables | snowflake | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0091 | Server-level object kinds | mysql, oracle, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0092 | Connection folders and subfolders | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0093 | Database navigator tree | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  | ✔ |  |
| EXPL-0094 | Show all databases of a connection | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0095 | Navigator quick filter bar | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0096 | Hide object / show only object filter shortcuts | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0097 | Link navigator with active editor | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0098 | Show connected-only toggle and collapse all | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0099 | Navigator context actions (copy, paste, rename, delete, refresh) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0100 | Copy advanced info (fully qualified name) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0101 | Read data in SQL console from navigator | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0102 | Open recent script for a connection | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0103 | Navigator display preferences | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0104 | Navigator sorting and behavior preferences | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0105 | Simple, Advanced and Custom navigator view modes | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0106 | Toggle system objects, utility objects and folders | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0107 | Saved object filters with include/exclude masks | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0108 | Unified search view with history and pinning | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0109 | Database metadata search | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0110 | Workspace file text search | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0111 | Database search including schema information | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXPL-0112 | Show only non-empty tables option | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXPL-0113 | Object editor tabs | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |
| EXPL-0114 | Opened objects shown in bold | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0115 | Object right-click actions | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0116 | Object context actions | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |
| EXPL-0117 | Table row count in tree | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0118 | Object browser by type | oracle, sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  | ✔ |  | ✔ |  | ✔ |  | ✔ |
| EXPL-0119 | Show only default database or schema | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0120 | Filter sets | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0121 | Custom object labels | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0122 | Locate object in tree | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0123 | Look up object from editor | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0124 | Quick search in grids and trees | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0125 | Favorites tab with folders | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| EXPL-0126 | Files tab with mounted folders | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0127 | Pre-mounted bookmarks and monitors folders | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0128 | Table DDL tab | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0129 | Table references graph | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0130 | Schema-wide references graph | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0131 | ER graph layout and export | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0132 | Relationship navigator | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0133 | Tagging navigator nodes | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0134 | Find tab or script by name | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0135 | Search in Tool Properties | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0136 | Keep tabs open between sessions | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXPL-0137 | Nested connection groups with bulk actions | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0138 | Virtual database folders | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0139 | Pinning across levels | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0140 | Sticky tree headers and tab-tree sync | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0141 | Tree search with regex and remote object search | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0142 | Visible scope settings | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0143 | Configurable tree metadata | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0144 | Reveal file databases in file manager | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0145 | SQL Server linked servers browsing | sqlserver | M4 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXPL-0146 | Object Search | oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  | ✔ |
| EXPL-0147 | Group tree objects by type | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXPL-0148 | Favorite objects and favorites-only filter | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXPL-0149 | Database object list with switchable columns | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXPL-0150 | Filterable, sortable database list at connect | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXPL-0151 | Print object lists | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXPL-0152 | Find text on server | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXPL-0153 | Hide internal schemas | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0154 | Set default schema | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0155 | Filter to this schema | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0156 | Insert object names by double-click | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0157 | Copy to clipboard statement generators | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0158 | Send to SQL editor | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0159 | Select row references and delete with references | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0160 | Select rows limit 200 | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0161 | Create, alter, drop schema | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0162 | Truncate and drop table | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0163 | Refresh all | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0164 | Schema Inspector | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0165 | Table Inspector | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0166 | Session information panel | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0167 | Object info panel | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0168 | Restore expanded tree state | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0169 | Load spatial data from shapefile | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0170 | Table data search | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0171 | Search non-text columns option | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0172 | Virtual groups for connections and objects | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0173 | Hide unused connections | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0174 | Navigation pane filter bar | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0175 | Type-to-jump in tree views | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0176 | Find in database/schema for data or structure | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0177 | Object pane list, detail and ER diagram views | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0178 | Inline ER diagram foreign key editing | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0179 | Information pane with DDL, usage and dependencies | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0180 | Option to show objects under schema/table in tree | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0181 | Open table quick mode and open-table shortcut | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0182 | Empty or truncate table from tree | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0183 | Console with native CLI per engine | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0184 | Type-ahead in navigators | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXPL-0185 | Find Database Object | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |
| EXPL-0186 | Recent objects list | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXPL-0187 | Freeze view to keep multiple object tabs | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXPL-0188 | Describe window (Quick Describe) | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  | ✔ |
| EXPL-0189 | Recycle bin | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXPL-0190 | Object dependency expansion | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXPL-0191 | File Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXPL-0192 | 23ai domains, annotations and assertions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXPL-0193 | Test database link | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXPL-0194 | Remove Object Explorer filter | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0195 | Object Explorer Details pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0196 | Object search from Details pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0197 | Details pane navigation toolbar | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0198 | Choose columns in Details pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0199 | Multi-select actions in Details pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0200 | View object dependencies | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0201 | Context menu Script As | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0202 | Select top N rows | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0203 | Edit top N rows | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0204 | Rename objects inline | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0205 | Delete objects with dependency check | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0206 | Object properties dialogs | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0207 | Refresh nodes | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0208 | Show policy health in tree | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0209 | Vector type details in tree | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0210 | Object Explorer startup behavior | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0211 | Properties window | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0212 | Registered Servers window | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0213 | Register a connected server | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0214 | Export and import registered servers | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0215 | Open Object Explorer for a group | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0216 | Server status indicators in Registered Servers | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0217 | View offline logs of registered servers | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXPL-0218 | Nested connection groups and colored tags | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |
| EXPL-0219 | Sidebar folders for tables | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EXPL-0220 | Routine and trigger source tabs | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EXPL-0221 | Schema tree with inline sidebar editing | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXPL-0222 | Column usage finder | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXPL-0223 | Fuzzy object search across databases | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXPL-0224 | Schema Browser display styles | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXPL-0225 | Schema Browser data tab with auto refresh | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXPL-0226 | Parent/child master-detail grids in Schema Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXPL-0227 | Jump Search | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXPL-0228 | Icon legend and object status | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## sql-editor (263)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| EDIT-0001 | SQL editor with IntelliSense | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0002 | Built-in SQL snippets | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |
| EDIT-0003 | Snippets palette and user-defined snippets | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  |  |  |
| EDIT-0004 | Snippets with tab-navigable placeholders | sqlserver | M4 |  | ✔ |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0005 | Multi-cursor editing | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0006 | Object Palette | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  | ✔ |
| EDIT-0007 | SQLCMD mode | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0008 | Change connection of editor | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0009 | Session ID in tab | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0010 | Parse query | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0011 | Export query editor as notebook | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0012 | Integrated terminal | generic | M2 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0013 | KQL editor | kusto | post-1.0 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0014 | PowerShell editing | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0015 | Offline editor language flavor | mysql, postgresql, sqlserver | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0016 | Text highlight shortcut | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EDIT-0017 | Syntax-highlighted SQL editor | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EDIT-0018 | Vim keymap | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EDIT-0019 | Alternative editor keymaps | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EDIT-0020 | Saved queries and linked SQL folders | generic | M2 |  | ✔ |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  | ✔ |
| EDIT-0021 | Import SQL files as saved queries | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EDIT-0022 | Highly configurable SQL formatter | sqlserver | M4 |  |  |  | ✔ |  | ✔ | ✔ | ✔ |  |  | ✔ | ✔ |  |  |  |  |
| EDIT-0023 | Query console bound to a data source | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0024 | Query files stored in the project | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0025 | Attach, switch or detach a data source for any SQL file | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0026 | Per-console default schema selector | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0027 | Console name templates in tab titles | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0028 | Data source icon and colour for query files | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0029 | Resolve modes Playground vs Script | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0030 | Change SQL dialect for Oracle consoles | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0031 | Edit INSERT statement values as a table | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0032 | Reformat code with SQL code style | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0033 | Exclude files or fragments from formatting | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0034 | Per-dialect code style schemes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0035 | Apply declaration case to identifiers | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0036 | Keyword and identifier case and quoting rules | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0037 | Query layout style options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0038 | DDL layout style options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0039 | Procedural code style options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0040 | Expression and CASE formatting options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0041 | Tabs, indents and preserved line breaks | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0042 | Naming templates for generated keys and indexes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0043 | Command-line formatter | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0044 | EditorConfig support | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0045 | Custom statement delimiter | mysql | M3 | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0046 | Default resolve mode setting for consoles | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0047 | String concatenation on Enter inside literals | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0048 | Auto-close procedural blocks on Enter | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0049 | Syntax highlighting per dialect | generic | M2 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |
| EDIT-0050 | Editor tabs management | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0051 | Split editor views | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0052 | Breadcrumbs | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0053 | Font, ligatures and zoom in editor | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |  |
| EDIT-0054 | Scrollbar lens preview | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0055 | Gutter with line numbers, folding and markers | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0056 | Code folding | oracle | M5 | ✔ | ✔ |  |  | ✔ | ✔ |  |  |  |  | ✔ | ✔ |  | ✔ |  | ✔ |
| EDIT-0057 | Sticky lines | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0058 | Multiple carets and column selection | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0059 | Find and replace in file with regex | oracle, sqlserver | M4 | ✔ | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  | ✔ |  |  |
| EDIT-0060 | Find and replace in files | mysql, oracle, sqlserver | M3 | ✔ |  | ✔ | ✔ |  |  |  |  |  | ✔ |  | ✔ |  |  |  | ✔ |
| EDIT-0061 | Find word at caret | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0062 | TODO comments and TODO tool window | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0063 | Autosave and revert changes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0064 | Local History of files and consoles | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0065 | Scratch files and buffers | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0066 | LightEdit mode | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0067 | Recorded editor macros | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| EDIT-0068 | Clipboard history | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0069 | Global SQL log of all executed queries | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0070 | File encoding management | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0071 | Print files | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0072 | Spelling and grammar checks | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0073 | Markdown editing with preview | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0074 | Reader mode | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0075 | Aligned multi-row INSERT formatting | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0076 | Highlight occurrences of selected text | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0077 | Caret movement animation modes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0078 | Attached data sources persist after restart | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0079 | New Query File dialog | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0080 | Drag objects from navigator into SQL editor | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0081 | Multiple SQL scripts per connection saved in project | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0082 | Active connection switcher for an open script | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0083 | Active catalog/schema selector with search | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0084 | Script outline view | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0085 | Highlight occurrences of word under cursor or selection | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0086 | Smart caret movement inside identifiers | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0087 | Auto-close quotes and brackets | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0088 | Keyword case conversion while typing | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0089 | Strip source-code string syntax on paste | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0090 | SQL templates with variables | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0091 | Format SQL selection or script | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0092 | Upper/lower case and swap lines | oracle | M5 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0093 | Toggle line and block comments | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0094 | Trim leading/trailing whitespace on lines | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0095 | Spell checking in scripts (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0096 | Save, rename, revert and export scripts | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0097 | SQL library and external SQL files | oracle | M5 |  |  |  |  | ✔ |  |  | ✔ |  | ✔ |  |  |  |  |  | ✔ |
| EDIT-0098 | Throw-away SQL console | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0099 | SQL file editing and linked script folders | generic | M2 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| EDIT-0100 | Visual query builder (PRO) | oracle | M5 |  | ✔ |  |  | ✔ | ✔ |  |  |  | ✔ |  |  |  | ✔ |  |  |
| EDIT-0101 | Query builder column, aggregate and grouping settings | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0102 | Query builder joins, conditions and sorting | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0103 | Insert generated UUID | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0104 | Query builder clause tabs | mysql | M7 |  | ✔ | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |
| EDIT-0105 | SQL formatting | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0106 | SQL front matter metadata in scripts | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0107 | Filter saved scripts by connection and database | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0108 | Visual query designer (Premium) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0109 | Query designer joins and pseudo-joins | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0110 | Query designer value-set filters | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0111 | Send designed query to SQL editor | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EDIT-0112 | SQL Commander editor | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0113 | Colored status bar per server | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0114 | Generate SQL for an object | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0115 | Select current statement | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0116 | Web search from editor | oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  | ✔ |  |  |
| EDIT-0117 | Formatting profiles and engines | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0118 | Query templates | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| EDIT-0119 | Morph selection | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0120 | Show special characters and column guide | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0121 | Tab key and comment delimiter settings | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0122 | Vim mode | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  | ✔ | ✔ |  |  |  |  |
| EDIT-0123 | Open, save and recent scripts | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0124 | External file change detection | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0125 | Compare scripts | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0126 | Bookmarks folder for SQL | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0127 | Quick Load | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EDIT-0128 | CodeMirror SQL editor with themes | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0129 | Bookmarks across SQL tabs | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0130 | Vim mode with vimrc and app actions | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0131 | Compact and fold SQL | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0132 | Snippets with tab stops | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0133 | SQL quick actions | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0134 | Global file search with in-place editing | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EDIT-0135 | SQL reformatter | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EDIT-0136 | SQL query tab | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0137 | Editor snapshot restore | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0138 | Auto-save scripts interval | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0139 | Beautify query | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0140 | Change keyword case | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0141 | Invisible character markers and removal | mysql | M3 |  |  | ✔ |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |
| EDIT-0142 | Word wrap and per-editor zoom | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0143 | Matching parenthesis highlight | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0144 | Indentation settings | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0145 | Syntax checker SQL_MODE and case sensitivity | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0147 | My snippets | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0148 | Shared snippets on server | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0149 | Insert snippet into editor or clipboard | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0150 | Context help panel | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0151 | Automatic or manual context help | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0152 | Font and color scheme settings | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0153 | Multi-statement query editor | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0154 | Beautify with options and minify SQL | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0155 | Indent, comment toggle and case conversion | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0156 | Clipboard stack | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0157 | Brace and BEGIN/END matching | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0158 | Copy with quotes for programming languages | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0159 | Create snippet from selection | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0160 | Query builder subqueries and expressions | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0161 | Two-way sync between builder and SQL | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0162 | SQL Worksheet | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0163 | Unshared worksheets | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0164 | SQL*Plus and SQLcl command support in worksheet | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0165 | Formatter with advanced settings and CLI | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0166 | SQL history | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0167 | Worksheet bookmarks and accelerators | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0168 | Extended paste | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0169 | Go to last edit location | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0170 | OLAP DML statements | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0171 | SQL notebooks | oracle | M5 |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0172 | Worksheet with SQLcl commands | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EDIT-0173 | Program Window for stored program units | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0174 | SQL Window with result grid | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0175 | Test Window for running and debugging PL/SQL | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0176 | Command Window (SQL*Plus-like) | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0177 | Command Window extra commands | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0178 | Multi-level undo/redo, column and split editing | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0179 | Macro recorder and macro library | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0180 | Bookmarks and bookmark list | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| EDIT-0181 | Structure highlighting | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0182 | Insert column/value pairing highlight | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0183 | Special Paste and copy from/to host language | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0184 | Compare editor to database source or file | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| EDIT-0185 | Java source editing | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0186 | MLE module editing | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0187 | Duplicate line, font zoom, remove trailing blanks | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0188 | To-Do items | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0189 | Template List | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0190 | Auto Replace | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| EDIT-0191 | Open in VS Code | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0192 | PL/SQL Beautifier with rule sets | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0193 | Search List and Window List | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0194 | Beautify SQL from Session Window | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EDIT-0195 | T-SQL query editor with syntax coloring | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0196 | Editors for MDX, DMX, XMLA and DAX | ssas | post-1.0 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0197 | XML editor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0198 | Comment and uncomment selection | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0199 | Increase and decrease indent | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0200 | Code outlining and collapsible regions | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0201 | Editor bookmarks | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0202 | Regular expression search | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0203 | Incremental search | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0204 | Go to line and code navigation | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0205 | Word wrap and virtual space | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0206 | Tabbed or MDI document layout | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0207 | Font, color and style customization | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0208 | Tabs and indentation settings | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0209 | Convert tabs to spaces and back | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0210 | Line numbers display | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0211 | Scroll bar map mode | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0212 | Fast scroll with modifier | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0213 | Compress blank lines | sqlserver | — |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0214 | Drag and drop text | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0215 | Print scripts and results | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0216 | Associate file extensions with editors | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0217 | Configurable tab text | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0218 | Query editor status bar info | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0219 | Database selector dropdown | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0220 | SQLCMD variables with setvar | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0221 | SQLCMD connect directive | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0222 | SQLCMD include file | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0223 | SQLCMD operating system commands | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0224 | SQLCMD output and error redirection | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0225 | SQLCMD on-error behavior | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0226 | GO with repeat count | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0227 | SQLCMD command shading | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0228 | Configurable batch separator | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0229 | Template Explorer | sqlserver, ssas | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0230 | Custom templates | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0231 | Template parameter replacement dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0232 | Code snippets insertion | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0233 | Surround-with snippets | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0234 | Custom snippet authoring | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0235 | Built-in snippets for indexes, security and AI objects | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0236 | Format on save | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0237 | Formatter options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0238 | Formatter settings preview | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0239 | SQL editor with schema autocomplete | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EDIT-0240 | Statement navigation and gutter run buttons | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EDIT-0241 | Multiple cursors | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EDIT-0242 | Tab version history | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EDIT-0243 | Monaco SQL editor | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EDIT-0244 | Text transforms and IN-list conversion | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EDIT-0245 | Notebook cell references and parameters | mariadb, mysql, postgresql, sqlite | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EDIT-0246 | Notebook cell management and history | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EDIT-0247 | Tabbed SQL and PL/SQL Editor | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0248 | Navigator outline panel | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0249 | Current schema selector | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0250 | Find, find in files, incremental search, goto line | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0251 | Automatic editor backup and document recovery | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0252 | Code formatting (Formatter) | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0254 | Code completion templates | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0255 | Strip/Make code statement | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0256 | SQL Recall (saved and recent SQL) | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0257 | Fullscreen editor toggle | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0258 | Wrap utility | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0259 | High-DPI editor rendering options | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0260 | Visual Query Builder for SELECT/INSERT/UPDATE/DELETE | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0261 | Reverse-engineer SQL into Query Builder | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0263 | Code snippet library | mysql | M5 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0264 | Code snippets library | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EDIT-0265 | Help listing every statement and command per engine, version and variant | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M14 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EDIT-0266 | Context help for the statement at the caret | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M14 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |

## code-intelligence (210)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| CODE-0001 | Scope-aware autocomplete | generic | M6 |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |
| CODE-0002 | Autocomplete identifier quoting and keyword casing | generic | M6 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| CODE-0003 | Context-aware basic completion of objects and keywords | mysql | M3 | ✔ | ✔ | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| CODE-0004 | Auto-popup completion while typing | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0005 | Complete full column list in SELECT | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0006 | Complete JOIN condition from foreign keys | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0007 | JOIN completion from name-matching non-strict keys | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0008 | Complete column list in INSERT | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0009 | Complete GROUP BY column list | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0010 | Window function OVER() insertion | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0011 | Abbreviation completion | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0012 | Completion of names for new objects | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0013 | Alias generation and custom aliases | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0014 | Qualification policy for completed names | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0015 | Completion scope selection | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0016 | ML-assisted completion ranking | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0017 | Type-matching smart completion | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0018 | Statement completion | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0019 | Hippie word completion | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0020 | Parameter info popup | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0021 | Documentation popup during completion | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0022 | Automatic parentheses insertion for functions | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0023 | Postfix completion templates | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0024 | Custom and editable postfix templates | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0025 | Postfix expansion key choice | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0026 | Live templates for SQL | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0027 | Surround-with templates | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0028 | Create and edit live templates with variables | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0029 | Dialect-specific live templates | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0030 | Context live templates for database objects | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0031 | Share live templates | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0032 | Intention actions with preview | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0033 | Introduce table alias intention | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0034 | Replace GROUP BY with DISTINCT intention | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0035 | Assign shortcuts to intentions and manage them | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0036 | Generate database entity templates | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0037 | Generate Java entity classes from tables | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0038 | Rename refactoring for database objects with ALTER | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0039 | Rename refactoring updates usages in scripts | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0040 | In-place rename of aliases and variables | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0041 | Extract variable refactoring | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0042 | Extract subquery as CTE | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0043 | Extract query as table function | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0044 | Refactoring preview | oracle | M5 | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |
| CODE-0045 | Find usages of database objects | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0046 | Highlight usages in file | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0047 | Go to declaration from reference | generic | M6 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0048 | Quick definition and type definition popups | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0049 | Quick documentation in editor | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0050 | Inlay hints | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0051 | Language injection into string literals | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0052 | SQL dialect per file or folder | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0053 | SQL resolution scopes | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0054 | Structural search and replace | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0055 | Custom inspections from structural search | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0056 | On-the-fly inspections with highlighting | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0057 | Run inspections on a scope | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0058 | Problems tool window | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0059 | Code cleanup batch quick-fixes | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0060 | Export inspection results | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0061 | Inspection profiles at IDE and project level | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0062 | Inspection severity customization per scope | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0063 | Suppress or disable inspections | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0064 | Per-file highlighting level | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0065 | Command-line inspection runner | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0066 | Analyze code before commit | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0067 | Inspection - NOT NULL column added without default | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0068 | Inspection - aggregate misuse | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0069 | Inspection - ambiguous cross-query data source name | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0070 | Inspection - ambiguous column reference | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0071 | Inspection - duplicate auto-increment columns | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0072 | Inspection - USING clause column check | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0073 | Inspection - alias shadows column | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0074 | Inspection - column missing from GROUP BY | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0075 | Inspection - constant conditions | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0076 | Inspection - temp table outside single-session mode | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0077 | Inspection - current schema not introspected | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0078 | Inspection - DELETE or UPDATE without WHERE | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0079 | Inspection - deprecated data types | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0080 | Inspection - duplicate column names in SELECT | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0081 | Inspection - derived table without alias | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0082 | Inspection - excessive JOIN count | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0083 | Inspection - built-in function signature | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0084 | Inspection - reserved word used as identifier | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0085 | Inspection - malformed date/time literals | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0086 | Inspection - illegal cursor state | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0087 | Inspection - implicit string truncation | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0088 | Inspection - dropping indexed column | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0089 | Inspection - NULL into NOT NULL column | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0090 | Inspection - insert into generated column | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0091 | Inspection - misleading references | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0092 | Inspection - missing column aliases | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0093 | Inspection - function without RETURN | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0094 | Inspection - multiple row limiting clauses | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0095 | Inspection - named arguments recommended | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0096 | Inspection - no data sources configured | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0097 | Inspection - redundant alias | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0098 | Inspection - redundant COALESCE arguments | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0099 | Inspection - redundant ELSE NULL | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0100 | Inspection - redundant ordering direction | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0101 | Inspection - redundant row limiting | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0102 | Inspection - SQL dialect not set | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0103 | Inspection - object source modified | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0104 | Inspection - side-effect statement on read-only connection | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0105 | Inspection - suspicious trigger transition variables | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0106 | Inspection - type compatibility | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0107 | Inspection - national characters without N prefix | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0108 | Inspection - unreachable code | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0109 | Inspection - unresolved reference | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0110 | Inspection - unsafe JOIN in DELETE | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0111 | Inspection - unused CTE | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0112 | Inspection - unused subquery item | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0113 | Inspection - unused variable or parameter | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0114 | Inspection - GOTO usage | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0115 | Inspection - transaction control in triggers | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0116 | Inspection - CASE vs COALESCE interchange | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0117 | Inspection - CASE vs conditional function interchange | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0118 | Inspection - positional after named arguments | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0119 | Inspection - VALUES cardinality | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0120 | PostgreSQL inspection - SELECT from procedure call | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0121 | MySQL inspections - LOAD path, pre-8.0 syntax, function call spacing | mysql | M3 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0122 | Oracle inspections - forward declarations, missing bodies, overloading | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0123 | SQL Server inspections - built-in functions and ORDER BY in subqueries | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0124 | MongoDB JS inspections | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0125 | Global, project and per-path SQL dialect mapping | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0126 | Generic SQL dialect without syntax errors | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0127 | SQL Server VECTOR and JSON types | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0128 | Snowflake classes support | snowflake | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0129 | PostgreSQL 18 and 19 syntax | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0130 | MariaDB sequences and packages | mariadb | M3 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0131 | DuckDB dialect | duckdb | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0132 | BigQuery table-valued functions | bigquery | M12 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0133 | Redshift external databases via data catalogs | redshift | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0134 | ClickHouse and Snowflake extended syntax | clickhouse, snowflake | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0135 | Oracle back-label reference suppression intention | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0136 | Ctrl+hover hyperlinks to database objects | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0137 | Inline error markers and error list | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| CODE-0138 | Semantic analysis of SQL | oracle | M5 |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |
| CODE-0139 | Expand asterisk into column list | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0140 | Word completion from the current script | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0141 | Quick fix for detected SQL problems | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0142 | Generate SELECT/INSERT/UPDATE/DELETE/MERGE statements from objects | generic | M6 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| CODE-0143 | Generate JOIN from multiple selected tables | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0144 | Metadata-aware completion | generic | M6 |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |
| CODE-0145 | Join helper | generic | M6 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CODE-0146 | AI assistance in editor | generic | M6 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CODE-0147 | Generate SQL templates from objects | generic | M6 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CODE-0148 | Completion from unexecuted DDL | mysql, postgresql, sqlite | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CODE-0149 | Semantic diagnostics | generic | M6 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CODE-0150 | Ctrl-click navigation and alias jump | generic | M6 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CODE-0151 | Query helpers panel | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CODE-0152 | Generate basic queries from columns | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CODE-0153 | Built-in MariaDB help browser | mariadb | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CODE-0154 | Uppercase keyword completion option | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0155 | Version-aware SQL grammar | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0156 | Completion in object editors and models | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0157 | Real-time syntax and reference error detection | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0158 | Hover info with breadcrumbs and DDL | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0159 | Rename symbol refactoring | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0160 | Assign alias refactoring | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0161 | Usage highlighting | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0162 | JOIN ON condition completion | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0163 | MongoDB $lookup and Redis key-pattern completion | mongodb, redis | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0164 | Refresh completion metadata cache | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0165 | Code Insight completion | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |
| CODE-0166 | SQL injection detection | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CODE-0167 | Go to subprogram implementation | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CODE-0168 | Drag-and-drop code generation | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CODE-0169 | Code Assistant | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0170 | Object popup menu in editor | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0171 | Hyperlink navigation | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0172 | Code Contents | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0173 | Code Hierarchy bar | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0174 | Compiler hints | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0175 | Compile with Oracle warnings and PL/Scope | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0176 | Context help from Oracle PDF manuals | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0177 | Compiler preferences | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0178 | Code Assistant file listing in Command Window | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0179 | Code Assistant DML column completion without alias | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CODE-0180 | IntelliSense completion list | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0181 | Quick info tooltips | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0182 | Complete word | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0183 | Brace and keyword pair matching | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0184 | Syntax and semantic error underlining | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0185 | Refresh local IntelliSense cache | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0186 | IntelliSense configuration | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0187 | IntelliSense for latest T-SQL syntax | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0188 | IntelliSense follows USE context | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0189 | File health indicator | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0190 | Syntax diagnostics for brackets and look-alike characters | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CODE-0191 | Build join query from diagram | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| CODE-0192 | Alias tracking and aliases file | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0193 | Generate ANSI join syntax | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0194 | Code statistics | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0195 | Describe (parse) selected query | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0196 | Code Analysis rule checking | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0197 | Code Analysis metrics | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0198 | CRUD matrix from code analysis | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0199 | Custom code analysis rules and rule sets | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0200 | Archive code analysis results for reporting | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0201 | Code Road Map | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CODE-0202 | Version- and variant-aware SQL lint for every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M14 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0203 | Variant-specific commands in lint | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M14 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0204 | Deprecated and removed syntax per version | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M14 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0205 | Lint target for scripts without a connection | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M14 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0206 | Jev decision provider (opt-in) | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0207 | Completion ranking by Jev | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0208 | Statement risk classification by Jev | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0209 | Inspection triage by Jev | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CODE-0210 | Natural-language routing by Jev | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |

## execution (168)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| EXEC-0001 | Run statement, selection or script | sqlserver | M4 |  | ✔ |  |  |  | ✔ | ✔ |  |  |  | ✔ |  | ✔ |  |  |  |
| EXEC-0002 | Cancel running statements and connection attempts | sqlserver | M4 | ✔ |  |  | ✔ |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |
| EXEC-0003 | Messages pane with timing | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXEC-0004 | Query history per console | sqlserver | M4 | ✔ |  |  |  |  | ✔ | ✔ | ✔ | ✔ |  | ✔ | ✔ | ✔ |  |  |  |
| EXEC-0005 | Run or open from query history | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXEC-0006 | Query history size limit | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |
| EXEC-0007 | Query parameters with prompts | generic | M2 |  | ✔ |  |  |  | ✔ | ✔ | ✔ | ✔ |  |  |  |  |  |  |  |
| EXEC-0008 | Multiple result sets in a single tab | generic | M2 |  |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXEC-0009 | Run query to file (paid) | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXEC-0010 | Automatic transaction detection | cockroachdb, firebird, mariadb, mysql, oracle, postgresql, redshift, sqlserver | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXEC-0011 | Smart commit mode | cockroachdb, firebird, mariadb, mysql, oracle, postgresql, redshift, sqlserver | M2 |  |  |  |  | ✔ |  | ✔ |  |  |  | ✔ |  |  |  |  |  |
| EXEC-0012 | Idle transaction auto-rollback with warning | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXEC-0013 | Execute current statement with choice popup | mysql, sqlserver | M3 | ✔ |  | ✔ | ✔ | ✔ |  |  |  | ✔ |  |  | ✔ |  |  |  |  |
| EXEC-0014 | Configurable statement detection when caret is inside a statement | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0015 | Configurable action when caret is outside statements | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0016 | Execute selection as one statement or as separate statements | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0017 | Script splitting strategy for generic dialects | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0018 | Batch-aware execution for T-SQL | sqlserver, sybase | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0019 | Long-query completion notification | oracle, sqlserver | M4 | ✔ |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |
| EXEC-0020 | Inline execution time on the statement | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0021 | Unsafe query warning for UPDATE/DELETE without WHERE | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0022 | Parameterized statement prompt | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0023 | Positional and named user parameters | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |
| EXEC-0024 | Custom parameter patterns by regex | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0025 | Parameters inside SQL string literals | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0026 | Array values for parameters | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0027 | Execute and save results directly to a file | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0028 | Run statements from the Structure view | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0029 | Run stored procedures and functions with argument dialog | mysql, oracle, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0030 | Run a SQL file against chosen targets | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0031 | Run one script against several data sources | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0032 | Large file handling when opening scripts | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0033 | Database Script run configuration | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0034 | Before-launch tasks for run configurations | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0035 | Run configuration output logging and saving | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0036 | Compound run configurations | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0037 | Run Anything popup | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0038 | Execute file from search dialog | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXEC-0039 | Transaction mode toggle auto/manual in toolbar | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0040 | Transaction isolation level selection | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0041 | Pending transaction indicator and commit/rollback | mysql, oracle | M3 | ✔ |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| EXEC-0042 | Session list in Services tool window | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0043 | Switch session or data source for a client | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0044 | Create a new session for a console | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0045 | Close all sessions of a data source | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0046 | Database Output tool window | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0047 | Execution log with timings | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0048 | DBMS_OUTPUT capture | db2, oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  | ✔ |
| EXEC-0049 | Result display location choice | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0050 | In-editor results under the query | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0051 | New tab per query or reuse tab | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0052 | Pin result tabs | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0053 | Result tab titles from comments | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0054 | Open result set in an editor tab | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0055 | Show the query that produced a result | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0056 | When to activate the output window | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0057 | Cross-database queries via Workspace data source | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0058 | Cross-database filter and query pushdown helpers | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0059 | Explain Plan | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0060 | Explain Analyze | mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0061 | Raw plan view and copy in native format | mariadb, mysql, oracle, postgresql, redshift, snowflake, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0062 | Visual plan diagram | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0063 | Query plan flame graph by total or startup cost | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0064 | SQL for MongoDB | documentdb, mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0065 | Show translated MongoDB script | documentdb, mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0066 | Automatic savepoint rollback after failed statement | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0067 | Transaction state tracking for typed COMMIT/ROLLBACK | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0068 | Single session suggestion for temporary tables | oracle, sqlite | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0069 | Cancel statement from gutter | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0070 | Plan row detail panel and table quick docs | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0071 | DBMS_OUTPUT toggle on console toolbar | db2, oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0072 | Unsafe query warning includes WHERE TRUE | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0073 | Transaction log viewer | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0074 | Execute statement into a new result tab | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0075 | Execute statement or script | oracle | M5 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXEC-0076 | Execute script statements in parallel tabs | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0077 | Confirm DROP statements | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0078 | Evaluate SQL expression | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0079 | Row limit for SELECT | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0080 | Export query results directly from the editor | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0081 | Script variables via @set and ${var} | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0082 | Variables panel | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0083 | Script commit mode options | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0084 | Script error handling policy | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0085 | Statement timeout and execution statistics | sqlserver | M4 |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0086 | Pre/post execution behaviors | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0087 | Configurable statement delimiters | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0088 | Client-side commands (@echo, @include, @export) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0089 | Interactive script commands @pause and @accept (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0090 | Dialect CLI command compatibility (MySQL source, Oracle PAUSE/ACCEPT, Exasol define) | exasol, mysql, oracle | M3 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0091 | Execute script with native database client | mariadb, mysql, oracle, postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0092 | SQL terminal output view | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0093 | Query manager (execution history log) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0094 | Query history filters by time, connection and schema (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0095 | Federated cross-database queries (Ultimate) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0096 | Multiple result tabs and messages pane | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |
| EXEC-0097 | Explicit transaction control | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXEC-0098 | SQL dialect recognition for blocks | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0099 | SQL block markers | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0100 | Stop on error | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0101 | Strip comments before execution | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0102 | Reconnect after lost connection | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0103 | Run external script file | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0104 | Log tab | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0105 | Fix errors with AI from log | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0106 | Copy and save the log | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0107 | History navigation in editor | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0108 | Parameterized SQL with variables | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0109 | Parameter markers | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0110 | SQL Commander permissions | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0111 | Procedure editor permissions | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0112 | Auto commit toggle | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXEC-0113 | Execution scope control and cancellation | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXEC-0114 | Multi-statement progress feedback | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXEC-0115 | DML effect preview | postgresql | M2 |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |
| EXEC-0116 | Run SQL files | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  | ✔ |  |
| EXEC-0117 | Run Oracle procedures from member list | oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXEC-0118 | Execute queries | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXEC-0119 | Send batch in one go | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXEC-0120 | Custom delimiter and DELIMITER command | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXEC-0121 | Bind parameters | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXEC-0122 | Run large SQL files without loading | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| EXEC-0123 | Execute statement at cursor | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0124 | Execute to text output | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0125 | Vertical text output | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0126 | Stop execution | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0127 | Continue on error toggle | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0128 | Safe updates mode | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0129 | Max result sets per editor | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0130 | Action output log | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0131 | History output | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0132 | History length limit | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0133 | Progress update interval | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0134 | Explain current statement | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0135 | SQL history persisted per connection | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0136 | Connection/database/schema picker on toolbar | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0137 | Execute SQL file with progress | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0138 | Substitution and bind variables prompt | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |
| EXEC-0139 | Script output pane | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXEC-0140 | Output formatting hints | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXEC-0141 | DBMS Output and OWA Output panes | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXEC-0142 | Commit/rollback and uncommitted changes warning | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXEC-0143 | Multi-threaded non-blocking IDE | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXEC-0144 | Substitution and bind variables in SQL Window | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXEC-0145 | Transaction status indicator | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXEC-0146 | Automatic statistics after execution | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXEC-0147 | Multi-server query against a server group | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0148 | Multi-server connection counter | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0149 | Policy evaluation against a server group | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0150 | Cancel executing query | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0151 | Parse without executing | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0152 | SET ROWCOUNT and TEXTSIZE defaults | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0153 | Advanced session SET options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0154 | Prompt to commit open transactions | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0155 | Client statistics | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0156 | Default diagnostics toggles | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0157 | Query options dialog per window | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0158 | Messages tab | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXEC-0159 | Batches in a transaction with rollback on failure | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EXEC-0160 | SQL Server GO batch splitting | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EXEC-0161 | Smart statement splitting | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXEC-0162 | Per-tab PostgreSQL transactions with indicator | postgresql | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXEC-0163 | Notebook run all with parallel cells | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXEC-0164 | Execute scripts with @ and SQL*Plus compatibility | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXEC-0165 | Toad/Quest Script Runner | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXEC-0166 | Spool SQL | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXEC-0167 | Highlight statement under cursor | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| EXEC-0168 | Execute long-running scripts in background | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## results-grid (259)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| GRID-0001 | Find and replace in result grid | sqlserver | M4 |  | ✔ |  | ✔ | ✔ |  |  |  |  |  |  |  | ✔ |  | ✔ |  |
| GRID-0002 | Grid sort and filter | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0003 | Save results as CSV, TXT, JSON, XML, Excel or Markdown | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0004 | Excel export options | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0005 | Copy with or without headers | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0006 | Selection aggregates | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0007 | JSON cell viewer and editor | sqlserver | M4 |  |  |  | ✔ |  | ✔ |  |  | ✔ |  |  |  | ✔ |  |  |  |
| GRID-0008 | Charts from result sets | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |
| GRID-0009 | Chart configuration | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |
| GRID-0010 | Create insight from chart | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0011 | SandDance visualization | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0012 | Results action bar toggle | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0013 | Long text display | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0014 | Smart chart detection | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0015 | Double-click row selection | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0016 | Shift multi-cell selection | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0017 | Formatted XML in varchar columns | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0018 | Disable JSON special handling | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| GRID-0019 | Result row limit and truncation | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0020 | Query magics column formatting | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0021 | Goto magic linking to other tables | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0022 | Sortable result tables | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0023 | Spreadsheet table view | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0024 | GUI and raw SQL filters | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0025 | Clickable foreign keys | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0026 | Generate IN list from selection | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| GRID-0027 | Copy as TSV, CSV, JSON, Markdown or SQL insert | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |
| GRID-0028 | Per-column display formats and binary decoders | generic | M2 |  |  |  |  | ✔ |  | ✔ |  |  |  | ✔ | ✔ |  |  |  |  |
| GRID-0029 | Data type colors and grid tuning | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  | ✔ |  |
| GRID-0030 | JSON row sidebar (paid) | generic | M9 |  |  |  |  |  | ✔ | ✔ |  |  |  | ✔ |  |  |  |  |  |
| GRID-0031 | Unified data editor for tables and query results | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0032 | Paginated result sets with configurable page size | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0033 | Configurable pagination control position | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0034 | Fetch size setting | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0035 | Reload page | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0036 | Count total rows of a result on demand | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0037 | Go to row number | generic | M2 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0038 | Table, Tree and Text view modes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0039 | Transposed view | generic | M2 | ✔ |  |  |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0040 | Single record side panel | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0041 | Manage Columns popup | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0042 | Pinned (frozen) columns | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0043 | Hide and show columns with indicator | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0044 | Fit columns to window and reset widths | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0045 | Server-side sorting via ORDER BY | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0046 | Multi-column stacked sorting with levels | generic | M2 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0047 | ORDER BY text field | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0048 | Default sort by numeric primary key | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0049 | WHERE filter field with completion and history | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0050 | Quick filter by cell value | generic | M2 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |
| GRID-0051 | Local per-column value filter | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0052 | Clear local filters for all columns | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0053 | Search in grid with filtering of rows | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0054 | Navigate to referenced rows via foreign keys | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0055 | Quick documentation for cells and records | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0056 | Aggregate view for selected cells | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0057 | Status bar aggregate and copy aggregate | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0058 | Custom aggregator scripts | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0059 | Heatmap colouring | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0060 | Geo viewer for spatial data | clickhouse, duckdb, mariadb, mysql, oracle, postgresql, sqlite, sqlserver | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0061 | Image preview of binary cells | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0062 | Value editor panel | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0063 | Array editor grid | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0064 | Language injection for a column | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0065 | Binary value detection and display types | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0066 | LOB size limit per value | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0067 | Boolean display as text or checkboxes | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0068 | Custom number formats | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0069 | Custom date and time formats and display time zone | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0070 | Grid font and striped rows | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0071 | Geometry as hex or WKT | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0072 | Quick actions popup toolbar for cells | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0073 | Open URLs from cells | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0074 | Compare two result sets | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |  |
| GRID-0075 | Compare data of two tables or views | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0076 | View DSV files as a table | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0077 | Tabular user files read-only table view | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0078 | Show two result sets side by side | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0079 | Load full cell value on demand | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0080 | Raw geo-type value display | mariadb, mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0081 | Change display type per column | bigquery | M12 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0082 | Select whole column by header click | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0083 | Extend and shrink selection in grid | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0084 | Result tab naming, pinning and detaching | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0085 | Grid and plain-text result presentations | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0086 | JSON and XML document views of results (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0087 | Cell and header hints | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0088 | Per-column value transformers | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0089 | Expand structured values and arrays into columns | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0090 | Conditional row coloring rules | generic | M2 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0091 | Group row striping | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0092 | Saved named grid filters | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0093 | Order/filter settings dialog | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0094 | Pin, hide and reorder columns | generic | M2 |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0095 | Paged fetching with configurable fetch size | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0096 | Calculate total row count | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0097 | Back/forward navigation history in data editor | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0098 | Manual and timed auto-refresh | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0099 | Advanced copy with format options | generic | M2 |  |  |  |  | ✔ | ✔ |  | ✔ | ✔ |  |  |  |  |  |  |  |
| GRID-0100 | Open value with external application | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0101 | Key status indicator in data editor | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0102 | References panel (parent and child rows) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0103 | Grouping panel with aggregates | generic | M2 |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0104 | Find duplicates via grouping | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0105 | Calc panel statistics for selected cells | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0106 | Metadata panel for result columns | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0107 | Custom map tile layers | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0108 | Curved geometry display | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0109 | Virtual (calculated) columns | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0110 | Data editor preferences (ordering mode, LIMIT usage, auto row count) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0111 | Grid appearance preferences | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0112 | Highlight occurrences of selected cell value | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0113 | Configurable double-click action in grid | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0114 | Auto-switch to record mode for single rows | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0115 | LOB and binary handling preferences | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0116 | Data format profiles (locale, date/time, numbers) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0117 | Spreadsheet-style data browser | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0118 | Column manager | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0119 | Drag-and-drop column reordering | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0120 | Fetch all rows | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0121 | Filter expression language per column type | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0122 | Filter validity coloring | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0123 | Predefined filter menus, value picker and visual filter builder | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0124 | Advanced AND/OR filtering with IN from pasted values (Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0125 | Relation hints for foreign keys | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0126 | Inline foreign key column expansion | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0127 | Open referenced row | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0128 | Master/detail views (Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0129 | Form view for single rows | mysql | M3 |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0130 | Cell data viewer with form mode and bulk editing | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0131 | Binary value viewing with encoding choice | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0132 | Side-by-side tabs (Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0133 | Query results use data browser engine | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0134 | Perspectives (nested read-only views) | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0135 | Perspective filtering | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0136 | Perspective custom joins across databases and engines | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| GRID-0137 | Result set tabs per query | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0138 | Grid, text, chart and map views | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0139 | Merge result sets | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0140 | Pin result tabs | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0141 | Detach results window | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0142 | Max rows and max chars | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0143 | Multi-column sort | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0144 | Choose visible columns | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0145 | Copy and compare data | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0146 | Generate SQL from rows | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0147 | Find values or columns in grid | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0148 | Record viewer | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0149 | JSON value editing | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0150 | Map view for geographic data | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0151 | Export map | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0153 | Export selection only | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0154 | Test data generation on export | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0155 | Open grid in spreadsheet or browser | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0156 | Save export settings | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| GRID-0157 | Result tabs, list mode and pinning | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0158 | Virtual-scrolling grid with layout persistence | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0159 | Column search and visibility | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0160 | Client-side and server-side filtering | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0161 | Switchable filter groups | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0162 | Saved default filters and sort per table | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0163 | Selection count and sum | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0164 | Column formatters | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0165 | Cell detail panel | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0166 | Codec plugin decoding | generic | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0167 | Foreign key navigation and related records panel | generic | M2 |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0168 | Auto-refresh small result sets | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| GRID-0169 | Data tab grid browser | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| GRID-0170 | Client-side filter panel | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| GRID-0171 | BLOB preview and hex editor | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |
| GRID-0172 | UNIX timestamp display as date | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| GRID-0173 | Image BLOB preview | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| GRID-0174 | Result grid per statement | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0175 | Column sorting and reset | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0176 | Filter rows in results | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0177 | Preserve row filter | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0178 | Wrap cell content | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0179 | Copy row variants | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0180 | Copy field | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0182 | Import CSV into result set | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0183 | Field types view | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0184 | Query stats view | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0185 | Value editor for BLOB and JSON | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0186 | Load and save field value from file | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0187 | Show geometry point in browser | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0188 | Max field value length | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0189 | Binary as string option | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0190 | Read-only indicator with reason | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0191 | Multiple result tabs (up to 20) | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0192 | Comment directives for export and tab names | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0193 | Pinned result tabs | oracle, sqlserver | M4 |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0194 | Result layout placement | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0195 | Filter and sort pane with builder and text modes | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0196 | Copy to spreadsheet and paste rows from clipboard | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0197 | Copy rows as INSERT/UPDATE SQL or JSON | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0198 | Copy options for values, headers or both | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0199 | Save cell or selection as text or PNG | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0200 | Column type and comment in headers | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0201 | Table profiles saving view layout | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0202 | Session operation history with counters | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0203 | Gauges in results | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| GRID-0204 | View/edit whole cell value | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| GRID-0205 | Query By Example in result grid | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0206 | Editable result sets with refresh after post | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0207 | Single record view with column comments | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| GRID-0208 | Column filter and sort in result toolbar | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0209 | Column totals | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0210 | Copy as expression list, copy header, copy to Excel | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0211 | CLOB/BLOB fetch on demand | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0212 | Large Data Editor | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0213 | SQL Window auto refresh | oracle | M5 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0214 | Copy all result sets to Excel | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0215 | Clear single result tab and case-sensitive sort | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0216 | Result-only view and fit window to grid | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0217 | Refresh result set button | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0218 | Custom exporters including clipboard target | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0219 | Null value color for mandatory columns | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0220 | Update invisible columns | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| GRID-0221 | Merged multi-server results | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0222 | Add server name and login columns | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0223 | Results to text | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0224 | Results to file | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0225 | Destination keyboard shortcuts | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0226 | Column data type tooltip | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0227 | Thousands separator in grid | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0228 | Custom grid cell border color | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0229 | JSON viewer from grid | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0230 | Spatial results tab | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0231 | Results in separate tab | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0232 | Max characters retrieved settings | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0233 | Discard results after execution | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0234 | Save results with encoding | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| GRID-0235 | Map view for geometry | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0236 | Configurable result cap | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0237 | Highlight rules | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0238 | Foreign key follow and preview | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0239 | PHP serialized, binary, hex and image viewers | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0240 | Row details inspector | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| GRID-0241 | Detect JSON inside text columns | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0242 | Tabbed or stacked multi-result views | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0243 | Virtualized grid with pagination controls | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0244 | Column sizing, freezing and transposed layout | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0245 | Find in loaded cells | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0246 | WHERE/ORDER BY/LIMIT toolbar and structured filter panel | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0247 | Frequent-value picker and filter by cell | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0248 | Column statistics popover | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0249 | Jump to column | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0250 | MySQL geometry support | mysql | M3 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| GRID-0251 | Editable result grids with post/revert | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0252 | Popup editor and special type viewers | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0253 | Sort, group and Excel-style filtering | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0254 | Anchor and hide columns | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0255 | Grid calculations and calculator | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0256 | Row numbers and ROWID display | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0257 | Pivot grid | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0258 | Copy column names and selected row count | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0259 | Foreign key lookup in grid | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| GRID-0261 | Export results | oracle, sqlserver | M3 |  |  |  | ✔ |  |  |  |  |  | ✔ |  | ✔ |  | ✔ |  |  |
| GRID-0262 | Export results | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |

## data-editing (89)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| DATA-0001 | Edit rows grid | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DATA-0002 | Edit query results | mysql | M3 | ✔ |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| DATA-0003 | Inline cell editing with staged, color-coded changes | generic | M2 |  |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |
| DATA-0004 | Add, delete and clone rows | mysql, sqlserver | M3 | ✔ |  | ✔ | ✔ | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |
| DATA-0005 | Paste spreadsheet ranges and new rows | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| DATA-0006 | JSON and large value editor modal | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| DATA-0007 | In-place cell editing | generic | M2 | ✔ |  |  |  | ✔ |  |  | ✔ |  |  |  | ✔ |  |  | ✔ |  |
| DATA-0008 | Multi-cell simultaneous edit | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0009 | Paste CSV lines as rows | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0010 | Copy and paste cell ranges between tables with type conversion | generic | M2 | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| DATA-0011 | Set NULL, DEFAULT or generated UUID | generic | M2 | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0012 | SQL expression mode for cells | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0013 | Value completion in grid cells | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0014 | Save LOB cell content to a file | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0015 | Pending changes with DML preview | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0016 | Submit or submit-and-commit | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0017 | Submit changes immediately option | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0018 | Revert selected changes | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0019 | Edit results of multi-table JOIN queries | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0020 | Read-only toggle per table editor | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0021 | Modify table structure from the data editor | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0022 | Skip computed and generated columns | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0023 | Edit DSV files as tables | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0024 | Conflict resolution when submitting object source | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0025 | Boolean quick entry keys | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0026 | Array edits tracked in value editor | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0027 | UUID generation and editing for binary UUIDs | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0028 | Move columns in CSV files | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0029 | Paste external CSV content into grid with format detection | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0030 | Separate cell editor dialog for long values | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0031 | Pending edits with SQL preview and undo | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |
| DATA-0032 | LOB editing with file load/save and image preview | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0033 | Advanced paste into grid | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0034 | JSON/XML column editing with formatting | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0035 | Dictionary lookup editing for foreign keys | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0036 | Virtual unique keys for keyless tables | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0037 | Mock data generator (Enterprise/Ultimate) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0038 | Mock data generator types | oracle | M5 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |
| DATA-0039 | Insert and delete rows | sqlserver | M4 |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| DATA-0040 | Data editor macros (Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| DATA-0041 | Batch updates in data browser | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| DATA-0042 | Editable query results (Premium) | clickhouse, cockroachdb, duckdb, libsql, mariadb, mysql, oracle, postgresql, sqlite, sqlserver | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |
| DATA-0043 | Preview and confirm changes | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0044 | Row identification for edits | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0045 | Data type checking | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0046 | Edit in value and record viewers | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0047 | Editable result set rules | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0048 | BLOB and CLOB viewing and editing | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DATA-0049 | Typed editors and test value generation | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DATA-0050 | Paste TSV as new rows and keyboard row add | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DATA-0051 | Bulk column update by WHERE | mysql | M3 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DATA-0052 | Insert special values (NULL, functions, GUID) | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DATA-0053 | Specialized cell editors | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DATA-0054 | Review changes before apply | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0055 | Commit or discard result edits | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0056 | Set field to NULL | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0057 | Mark value as function | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0058 | Paste row | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0059 | Change text case of values | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0060 | Grid view with deferred batch save | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0061 | Form view with record sidebar | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0062 | Explicit transactions in data editor | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0063 | Navigation bar with paging and record limit | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0064 | Text cell editor with syntax highlighting | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0065 | JSON cell editor | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0066 | Hex editor for binary data | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0067 | Image viewer with load/save/clear | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0068 | Web view of HTML cell content | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0069 | Foreign key lookup picker | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0070 | Raw mode cell values | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0071 | Data masking on existing tables | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0072 | Automatic masking rule suggestion | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0073 | Masking techniques | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0074 | Masking preview side by side | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0075 | Test data generation wizard | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0076 | Smart generator auto-selection | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0077 | Generator library | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0078 | Foreign-key-aware generation order | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0079 | Table data tab editing | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DATA-0080 | Edit grid with custom SQL | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0081 | Vector data editing | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DATA-0082 | Typed cell editors | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |
| DATA-0083 | Data Rewind (Pro) | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| DATA-0084 | Pending-change editing with undo/redo | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| DATA-0085 | Bulk edit selections | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| DATA-0086 | Special value shortcuts | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| DATA-0087 | Edit tables without primary keys | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| DATA-0088 | Spreadsheet paste as pending changes | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| DATA-0089 | Transform and Cleanse | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## import-export (97)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| IOEX-0001 | Clipboard and file import wizard | sqlserver | M4 |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |
| IOEX-0002 | Import wizard column modification | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| IOEX-0003 | Import CSV, JSON, JSONL and Excel (paid) | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| IOEX-0004 | Create table from imported file | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| IOEX-0005 | Import mapping with truncate, append or upsert | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| IOEX-0006 | One-click export of tables and query results | generic | M2 |  |  |  |  |  |  | ✔ | ✔ | ✔ |  |  |  |  |  |  |  |
| IOEX-0007 | Export/Import Tables | mysql, oracle | M3 |  |  | ✔ |  |  | ✔ | ✔ |  |  |  |  | ✔ |  | ✔ |  |  |
| IOEX-0008 | Data extractors define copy and export format | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0009 | Built-in export formats | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0010 | Custom DSV formats | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0011 | Scripted custom extractors in Groovy or JavaScript | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0012 | Copy selection in current extractor format | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0013 | Export whole table or result to clipboard | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0014 | Export data to file from grid or tree | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0015 | Batch export of multiple objects to files | generic | M2 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0016 | Export MongoDB collections as Extended JSON | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0017 | SQL Generator for DDL | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0018 | SQL Generator file layouts | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0019 | Skip DEFINER clause in generated DDL | mariadb, mysql | M3 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0020 | Import CSV/TSV/DSV files into tables | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0021 | Import tabular files via data loaders | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0022 | Custom scripted data loaders | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0023 | Drag and drop files or tables to import | generic | M2 | ✔ | ✔ |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |
| IOEX-0024 | Import dialog with mapping tree | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0025 | Import query results into a table | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0026 | Import preview of source and target | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0027 | Import error handling options | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0028 | Faster import by disabling indexes and triggers | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0029 | Import Excel files tutorial flow | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0030 | Run SQL dump files to import | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0031 | Scripted export command with JSON settings | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0032 | Data export wizard to many formats | mysql | M3 |  | ✔ | ✔ |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |
| IOEX-0033 | Export extraction settings | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0034 | CSV export options | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0035 | SQL INSERT export options | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |
| IOEX-0036 | XLSX export options (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0037 | JSON, Markdown, HTML, TXT and XML export options | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0038 | Export output options (patterns, encoding, split, compress, clipboard) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0039 | Export to synced folders or cloud storage | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0040 | CSV import with parsing options | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0041 | XLSX and XML import (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0042 | Import column mapping to new or existing tables | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0043 | Duplicate handling on import (ignore, replace, upsert) | firebird, mysql, oracle, postgresql, sqlite | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0044 | Import and Export Wizard | mysql, oracle, sqlserver | M2 |  |  | ✔ | ✔ |  |  |  |  | ✔ | ✔ |  | ✔ |  |  |  | ✔ |
| IOEX-0045 | Saved export/import jobs (Premium) | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| IOEX-0046 | Export to ZIP (Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| IOEX-0047 | Load CSV into temporary tables | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| IOEX-0048 | Export API responses | graphql, odata, openapi | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| IOEX-0049 | Export code objects | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |  |
| IOEX-0050 | Export to file, editor or clipboard | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0051 | Export BLOB/CLOB values to files | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0052 | Variables in export fields | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0053 | Export schema | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0054 | Import BLOB/CLOB data | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0055 | Saved import settings | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0056 | Copy table between connections | db2, h2, mysql, oracle, postgresql, sqlserver | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0057 | @copy table command | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0058 | @export command | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0059 | @import command | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| IOEX-0060 | Reusable import mapping templates | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| IOEX-0061 | Preview data files with DuckDB | duckdb | M11 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| IOEX-0062 | SQL export (dump) | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| IOEX-0063 | Export grid rows to text formats | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| IOEX-0064 | CSV/text file import | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| IOEX-0065 | Insert files into BLOB/TEXT columns | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| IOEX-0066 | Export routines and events | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0067 | Structure-only export | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0068 | Advanced dump options | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0069 | Selective table import from dump folder | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0070 | Custom mysqldump and mysql paths | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0071 | Table data import wizard | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0072 | Batch import of mixed files | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0073 | Import field mapping and type conversion | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0074 | Import modes | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0075 | Export wizard for many formats | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0076 | Export column, encoding and header control | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0077 | Saved import/export profiles with email | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0078 | mongoimport/mongoexport wrappers | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0079 | Database Export (unload) | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| IOEX-0080 | Text Importer | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| IOEX-0081 | ODBC Importer | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| IOEX-0082 | Excel Importer | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| IOEX-0083 | Text Importer progress and failure counts | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| IOEX-0084 | Import flat file column editing | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0085 | Import data-tier application | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0086 | Export data-tier application | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| IOEX-0087 | Multi-format export with saved selections | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| IOEX-0088 | Import SQL, CSV, TSV, JSON and XLSX | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| IOEX-0089 | Data file editor | csv, json, xlsx | M8 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| IOEX-0090 | Grid export with progress | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| IOEX-0091 | Export Dataset | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| IOEX-0092 | Export data to flat file | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| IOEX-0093 | Export DDL | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| IOEX-0094 | Generate Schema Script | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| IOEX-0095 | Data Subset wizard | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| IOEX-0096 | Export/Import Utility wizards | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| IOEX-0097 | Export File Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## schema-design (139)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| DSGN-0001 | Tabbed table designer | sqlserver | M4 |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DSGN-0002 | Graph tables in designer | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DSGN-0003 | Memory-optimized tables in designer | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DSGN-0004 | Temporal tables in designer | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DSGN-0005 | Preview database updates | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DSGN-0006 | Designer computed columns, filtered and included indexes | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DSGN-0007 | No-code table creator | generic | M7 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| DSGN-0008 | Structure editor for columns, indexes, relations and triggers | generic | M7 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| DSGN-0009 | PostgreSQL partition editor | postgresql | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| DSGN-0010 | Create and Modify dialogs for objects | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0011 | Table structure editor with object tree | mysql, oracle | M3 | ✔ |  | ✔ |  |  |  |  | ✔ | ✔ |  |  |  |  | ✔ |  |  |
| DSGN-0012 | Editable SQL preview in Create/Modify dialogs | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0013 | Auto-generate object names | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0014 | Vendor-specific table parameters in Modify dialog | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0015 | Column properties editing | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0016 | Create primary keys including composite | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0017 | Create foreign keys with column mapping | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0018 | Create indexes | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0019 | Create and modify views | generic | M7 | ✔ |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  |  |  |  |
| DSGN-0020 | Create databases and schemas | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0021 | Rename objects from the tree | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0022 | Drop with confirmation dialog and cascade | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0023 | Truncate table | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0024 | Enable or disable triggers and constraints | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0025 | Modify object comment | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0026 | Copy table structure via SQL Generator | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0027 | ClickHouse projections | clickhouse | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0028 | SQL Server columnstore indexes | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0029 | Database object editor with Properties, Data and Diagram tabs | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0030 | Generate DDL for selected objects with options | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0031 | PostgreSQL array column types | postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0032 | Properties editor with persist and revert | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0033 | Create and drop tables with cascade option | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0034 | Column editor | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0035 | Index management | mariadb, mysql | M3 |  |  | ✔ |  | ✔ |  |  | ✔ |  |  |  |  |  |  | ✔ |  |
| DSGN-0036 | Foreign key editor with actions and deferrability | mysql | M3 |  |  | ✔ |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| DSGN-0037 | Primary, unique and check constraint editor | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0038 | Trigger and trigger function editor | postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0039 | Partition management | oracle, postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0040 | SQL preview and recreate warnings | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| DSGN-0041 | Alter Table dialog | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0042 | DDL preview before execution | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0043 | Create Index dialog | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0044 | Create Trigger dialog | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0045 | Table and column comments | mysql, postgresql | M2 |  |  | ✔ |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0046 | Script Table dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  |
| DSGN-0047 | Views handling | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0048 | Code object editor with compile errors | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0049 | Execute code object | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0050 | Script code object | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0051 | @ddl command | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0052 | Query Builder | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0053 | Automatic joins in Query Builder | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0054 | Query Builder columns, conditions, grouping and sorting | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0055 | Edit existing query in builder | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0056 | JOIN clause or WHERE join style | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| DSGN-0057 | Preset fields for new tables | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DSGN-0058 | Oracle-family foreign keys and triggers | oceanbase, oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DSGN-0059 | View and routine source editing | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DSGN-0060 | Rename databases | mariadb, mysql | M3 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DSGN-0061 | Create database with charset and collation | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0062 | Visual table editor with generated SQL | generic | M7 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0063 | View editor | generic | M7 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0064 | Stored procedure and function editor | generic | M7 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0065 | Scheduled event editor | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0066 | Bulk table editor | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| DSGN-0067 | Column definition grid | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0068 | Trigger editor | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0069 | Partitioning editor | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0070 | Table options | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0071 | Apply SQL script review | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0072 | Online DDL algorithm and lock defaults | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0073 | View editor with DDL reformat | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0074 | Create table like template | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0075 | Table templates manager | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0076 | Table maintenance | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0077 | Column context defaults | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0078 | Prefix and descending index columns | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0079 | Index storage, block size, parser and comment | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0080 | SQL preview with Changes view | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0081 | Before/after side-by-side DDL diff in designers | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0082 | Oracle table kinds | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0083 | PostgreSQL normal, foreign and partitioned tables | postgresql | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0084 | MongoDB normal and time-series collections | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0085 | View designer with SQL editor, preview and explain | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0086 | Visual view builder | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0087 | Materialized view refresh | oracle, postgresql, snowflake | M2 |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |
| DSGN-0088 | Function/procedure wizard or direct coding | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0089 | Execute routine with parameter input | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0090 | MySQL/MariaDB events and tablespaces | mariadb, mysql | M3 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0091 | Oracle object coverage | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0092 | PostgreSQL object coverage | postgresql | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0093 | SQL Server object coverage | sqlserver | M4 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0094 | Snowflake object coverage | snowflake | M11 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0095 | Create/Edit Table with advanced options | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0096 | Table creation and column editing | oracle | M5 |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0097 | Create/edit views, indexes, sequences, synonyms, triggers, types, packages | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0098 | Flashback table support | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0099 | XML schema and XMLType support | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0100 | Edition-based objects | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |
| DSGN-0101 | Hive table creation | hive | M8 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0102 | JSON-relational duality views | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0103 | MLE JavaScript modules and environments | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DSGN-0104 | Forms for non-PL/SQL objects | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DSGN-0105 | View DDL of objects | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DSGN-0106 | Compile Invalid Objects tool | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DSGN-0107 | Partitioned indexes and logging options in table editor | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DSGN-0108 | Oracle 12c column features | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DSGN-0109 | Generate Scripts wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0110 | Advanced scripting options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0111 | Script per object or single file | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0112 | Generate Scripts object search | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0113 | Table designer relationships, indexes and constraints | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0114 | Designer change script generation | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0115 | Prevent saving changes requiring table re-creation | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0116 | View designer | sqlserver | M7 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0117 | Query designer | sqlserver | M7 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0118 | Query designer joins | sqlserver | M7 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0119 | Query designer grouping and aggregates | sqlserver | M7 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0120 | Query designer action queries | sqlserver | M7 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0121 | Query designer parameters | sqlserver | M7 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0122 | Database diagrams | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0123 | Diagram layout tools | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0124 | Add related tables to diagram | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0125 | Copy diagram image | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0126 | Draw relationships in diagrams | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0127 | Vector and JSON support in designers | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DSGN-0128 | Structure tab editing | generic | M7 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| DSGN-0129 | SQLite table rebuilds | sqlite | M10 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| DSGN-0130 | PostgreSQL serial types and extension types | postgresql | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| DSGN-0131 | Create/Alter object windows | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0132 | Use existing object as template | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0133 | Drop objects with recycle bin/purge | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0134 | Flashback dropped tables from recycle bin | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0135 | Rebuild table, index and LOB segments | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0136 | Copy objects or data to another schema | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0137 | Column datatype conversion via online redefinition | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0138 | Oracle 23ai object support | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DSGN-0139 | Blockchain and immutable tables, JSON datatype | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## modeling (130)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| MODL-0001 | Interactive ER diagram window | generic | M7 |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |
| MODL-0002 | Database diagrams for data source, schema or table | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0003 | Add tables to an existing diagram | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0004 | Diagram show/hide key, other columns, comments and virtual keys | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0005 | Diagram layouts and auto relayout | generic | M7 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0006 | Diagram colours for objects and links | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0007 | Diagram pan, zoom and magnifier | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0008 | Find elements in a diagram and undo | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0009 | Diagram export formats | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| MODL-0010 | Diagram export to PNG and clipboard | mysql | M3 | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0011 | Open diagram in a web editor | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0012 | Graph analysis focus on paths between nodes | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0013 | Graph centrality and clustering analysis | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0014 | Diagram default settings | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0015 | Print diagrams | mysql | M3 | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0016 | Virtual foreign keys | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0017 | Auto-generated ER diagram for a table or schema | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0018 | Diagram search, outline minimap and zoom | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0019 | Open diagram centered on an object and its relations | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0020 | ER diagram with crow's foot notation | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |
| MODL-0021 | Connector routing styles | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0022 | Diagram attribute visibility and styles | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0023 | Diagram layout tools | mysql | M3 |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0024 | Custom colors and notes on diagrams | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0025 | Show views and partitions in diagrams | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0026 | Diagram export (PNG, GIF, BMP, GraphML, SVG) and print | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0027 | Custom ER diagrams across connections | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0028 | Diagram edit mode generating DDL (Enterprise/Ultimate) | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0029 | Keyboard-only diagram operation | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0030 | Virtual database from DDL scripts (PRO) | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0031 | ER diagram for database or selected tables | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| MODL-0032 | ER diagram styling (Premium) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| MODL-0033 | Editable ER diagram | generic | M7 |  |  |  |  |  |  |  | ✔ | ✔ |  | ✔ |  |  |  |  |  |
| MODL-0034 | Saved and shared diagrams | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| MODL-0035 | Column-level field lineage | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| MODL-0036 | Model files | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0037 | Model overview | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0038 | Multiple diagrams sharing model objects | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0039 | Hand pan and eraser tools | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0040 | Relationship tools | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0041 | Relationship highlight color key | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0042 | Model navigator minimap | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0043 | Layers | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0044 | Labels, notes, shapes and images on diagrams | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0045 | Routines and routine groups | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0046 | Schema privileges in model | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0047 | Import SQL script into model | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0048 | Catalog tree palette | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0049 | Properties palette | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0050 | Diagram markers | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0051 | Model undo history | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0052 | Model auto-save | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0053 | Naming defaults for PK, columns and FKs | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0054 | Target MySQL version for generated SQL | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0055 | Diagram display options | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0056 | Relationship drawing options | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0057 | Color presets and fonts | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0058 | Export diagram to PDF or PostScript | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0059 | Reverse engineer from SQL script | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0060 | Reverse engineer database to model | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0061 | Forward engineer SQL CREATE script | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0062 | Data types model | mysql | M3 |  |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0063 | Forward engineer to live server | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0064 | Object export filter | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0065 | Alphabetical table sort option | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0066 | Model validation | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0067 | DBDoc model reporting | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0068 | Custom DBDoc templates | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0069 | Reverse engineering object filters | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0070 | Conceptual, logical and physical models | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0071 | Hybrid model with logical/physical view toggle | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0072 | Relational, dimensional and Data Vault 2.0 methods | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0073 | MongoDB physical models | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0074 | Model workspace with multiple models and assets | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0075 | Model objects designer | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0076 | Hierarchical bulk field editor | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0077 | Naming standards | generic | M7 |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0078 | Business glossary with abbreviations | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0079 | Auto-format physical names | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0080 | AI assistance in model editor | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0081 | Canvas drag-and-drop field moves | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0082 | In-canvas field entry with type prediction | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0083 | Diagram alignment, snapping and guides | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0084 | Layers, grouping and locking | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0085 | Diagram fullscreen preview, print and export | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0086 | Export model to SQL script | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0087 | Model conversion | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0088 | Data Modeler in SQL Developer | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0089 | Design containing multiple model types | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0090 | Logical model (ER) | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0091 | Relational models | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0092 | Physical models per RDBMS site | db2, oracle, sqlserver | M4 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0093 | Process model and data flow diagrams | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0094 | Multidimensional model | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0095 | Export multidimensional model to XMLA and Analytic Workspaces | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0096 | Business information objects | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0097 | Subviews and displays | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0098 | Forward engineering logical to relational | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0099 | Reverse engineering relational to logical | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0100 | Engineering status and compare mapping | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0101 | Top-down, bottom-up and targeted modeling | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0102 | Import from data dictionary | db2, oracle, sqlserver | M4 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0103 | Import DDL files | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0104 | Import ERwin, Oracle Designer and XMLA | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0105 | Domains and domain administration | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0106 | Discovered and implied foreign keys | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0107 | Table-to-view and view-to-table wizards | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0108 | Name abbreviations from CSV | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0109 | Fixed object names administration | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0110 | Design rules checking | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0111 | Custom rules, rule sets and libraries | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0112 | Transformation scripts | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0113 | DDL generation with options | db2, oracle, sqlserver | M4 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0114 | Sensitive types and TSDP policies | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0115 | Mask templates | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0116 | Spatial definitions | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0117 | Change requests | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0118 | Classification types and common properties | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0119 | Find object with search profiles | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0120 | Split and merge tables | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0121 | Schema diagrams | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MODL-0122 | Diagram Window | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| MODL-0123 | ER diagram export to Mermaid, DBML and Markdown | generic | M7 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| MODL-0124 | ER diagram/Toad Data Modeler bundle | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MODL-0125 | Data modelling for every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M16 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0126 | Reverse engineering from every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M16 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0127 | Forward engineering and synchronisation for every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M16 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0128 | Convert a model to another engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M16 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0129 | Modelling for non-relational engines | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M16 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MODL-0130 | Engine-aware model validation | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M16 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |

## compare-sync (93)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| CMPR-0001 | Compare schemas, databases or tables | sqlserver | M4 |  |  |  | ✔ | ✔ |  |  |  |  |  |  | ✔ | ✔ |  |  |  |
| CMPR-0002 | Schema compare include/exclude | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CMPR-0003 | Schema compare apply or script | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CMPR-0004 | Schema compare options and scmp files | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CMPR-0005 | Register and upgrade data-tier application | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CMPR-0006 | Generate deploy script and data loss warnings | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| CMPR-0007 | Compare structure of two objects | oracle | M5 | ✔ | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| CMPR-0008 | Colour-coded schema diff tree | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0009 | Object diff as table or DDL | oracle | M5 | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CMPR-0010 | Generate migration script from comparison | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CMPR-0011 | Select individual changes to migrate | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0012 | Swap origin and target | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0013 | Migration script generation options | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0014 | Ignore extension, implicit objects and source bodies | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0015 | Diff viewer whitespace and highlighting modes | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0016 | Diff viewer navigation and display options | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0017 | Edit object source and submit as migration | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0018 | Database Changes tool window | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0019 | Gutter change markers in object source | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0020 | Outdated cache detection and synchronize | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0021 | Conflict handling on submit (force, abort, merge) | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0022 | Object state colours (unchanged, modified, conflict) | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0023 | DDL data source from SQL files | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0024 | Dump a live data source to DDL files | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0025 | DDL data source extends a parent data source | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0026 | Scopes and dialect for DDL data sources | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0027 | DDL mappings between live and DDL data sources | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0028 | Update DDL files from database | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0029 | Apply DDL files to database | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0030 | DDL file generation layout settings | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0031 | Compare files and folders | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0032 | Command-line diff and merge | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0033 | Edit sources of multiple objects then submit together | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0034 | Data compare of tables and queries (Enterprise/Ultimate) | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0035 | Data compare column mapping and key selection | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0036 | Data compare limits and storage options | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0037 | Data diff viewer with sync script export | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0038 | Compare two result tabs in the SQL editor | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0039 | Schema compare via Liquibase (Enterprise/Ultimate) | bigquery, cockroachdb, db2, hana, mariadb, mysql, oracle, postgresql, snowflake, sqlite, sqlserver, teradata, vertica, yugabytedb | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0040 | Schema compare create/alter/drop toggles | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0041 | Selective schema migration from diff | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0042 | Liquibase changelog generation (Enterprise/Ultimate) | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0043 | Liquibase PRO extended objects | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0044 | Simple structure compare HTML report | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0045 | Database structure compare and sync (Premium) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CMPR-0046 | Compare database against YAML model (Premium) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CMPR-0047 | Scaffold model from existing database (Premium) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CMPR-0048 | Generate deploy SQL from model diff | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CMPR-0049 | Data deployer (archive vs database compare) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| CMPR-0050 | Compare with schema snapshot | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| CMPR-0051 | @compare schema and @snapshot schema commands | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CMPR-0052 | Compare data between tables or queries | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  | ✔ |
| CMPR-0053 | Compare texts and grids | generic | M7 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CMPR-0054 | Compare two model workspaces | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| CMPR-0055 | Schema diff across connections | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CMPR-0056 | Schema diff rename detection and type mapping | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CMPR-0057 | Rollback SQL and transactional deploy | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CMPR-0058 | Saved comparison configurations | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CMPR-0059 | Table data comparison and sync | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| CMPR-0060 | Synchronize via export | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| CMPR-0061 | Synchronize database to model | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0062 | Per-object sync direction | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0063 | Generate ALTER script | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0064 | Auto and manual table/key mapping for data sync | mysql | M3 |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0065 | Compare schemas diff report | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0066 | Data synchronization between databases | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0067 | Row-level diff viewer with selection | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0068 | Sync script preview, reorder and send to editor | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0069 | Structure synchronization | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0070 | Grouped diff tree with line-level DDL diff | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0071 | Column-level selection of structure changes | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0072 | Structure sync script reorder and send to editor | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0073 | MongoDB structure synchronization | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0074 | Synchronize model to database | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0075 | Database Diff | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CMPR-0076 | Compare/merge relational models | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CMPR-0077 | Compare modeling designs | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CMPR-0078 | Synchronize model and data dictionary in both directions | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| CMPR-0079 | Compare User Objects | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| CMPR-0080 | Internal difference viewer | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| CMPR-0081 | Compare User Objects trigger status and SQL*Plus-safe output | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| CMPR-0082 | Extract DACPAC | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0083 | Apply DACPAC to existing database | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0084 | Generate DACPAC deployment script | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0085 | Create database from DACPAC or BACPAC | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0086 | Schema compare exclusions and options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0087 | Save comparison as scmp | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0088 | Group schema compare results | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| CMPR-0089 | Schema and data compare and sync (Pro) | oracle | M5 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  | ✔ |
| CMPR-0090 | Schema definition snapshot files | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CMPR-0091 | Compare databases | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CMPR-0092 | Data duplicates finder | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| CMPR-0093 | Data compare | generic | M7 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## transfer-migration (54)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| XFER-0001 | Migration to Azure assessment | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| XFER-0002 | Oracle migration assessment | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| XFER-0003 | Data virtualization wizard | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| XFER-0004 | Copy table to another schema or data source | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0005 | Quick table backup by dragging | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0006 | Copy grid data to another table | generic | M7 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0007 | Table-to-table data migration between databases | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0008 | Migration mapping rules | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0009 | Migrate primary and foreign keys | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0010 | Column value transforms during transfer | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0011 | Target table properties (tablespace, partitioning, comment) | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0012 | Data load settings | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0013 | Post-transfer actions | generic | M7 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0014 | Transfer preview and background progress | generic | M7 |  | ✔ |  |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |
| XFER-0015 | Data archives (NDJSON folders) | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| XFER-0016 | NDJSON viewer/editor for large files | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| XFER-0017 | Data replicator | generic | M7 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| XFER-0018 | Copy and paste tables across databases | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  |  |  |  |  |
| XFER-0019 | Multi-table data transfer wizard | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| XFER-0020 | Export query results to a table | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| XFER-0021 | Export directly to another database or server | generic | M7 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| XFER-0022 | Migration wizard | access, mysql, postgresql, sqlanywhere, sqlite, sqlserver, sybase | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0023 | Supported migration sources | access, mysql, postgresql, sqlanywhere, sqlite, sqlserver, sybase | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0024 | Generic ODBC migration | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0025 | Source reverse engineering step | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0026 | Automatic object conversion | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0027 | Manual mapping editing | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0028 | Show generated code during migration | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0029 | Target creation options | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0030 | Online data copy | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0031 | Batch and shell data copy scripts | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0032 | Migration report | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0033 | SSH tunneling in migration | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0034 | wbcopytables utility | generic | M7 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0035 | MySQL-to-MySQL schema transfer | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0036 | HeatWave Migration Assistant | mysql | post-1.0 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0037 | Data masking during transfer | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0038 | Cross-engine data transfer | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0039 | Transfer to SQL script file | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0040 | Object and field selection with renaming | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0041 | Batched and parallel bulk transfer | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0042 | Transfer creation and insert rules | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0043 | Database Copy | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| XFER-0044 | Third-party database migration | db2, mysql, redshift, sqlserver, sybase, teradata | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| XFER-0045 | Copy tables to Oracle | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| XFER-0046 | Translation scratch editor | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| XFER-0047 | Migration command line | generic | M7 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| XFER-0048 | Copy Database Wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0049 | Deploy database to Azure SQL | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0050 | SQL Server upgrade assessment | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0051 | Managed Instance link wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| XFER-0052 | Duplicate database and Transfer To | generic | M7 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| XFER-0053 | Row transfer between tables | postgresql, sqlite | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| XFER-0054 | FTP remote file browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## backup-restore (61)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| BKUP-0001 | Backup dialog | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| BKUP-0002 | Restore Database dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| BKUP-0003 | Restore from Azure URL | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| BKUP-0004 | Backup to URL | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| BKUP-0005 | Attach database | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| BKUP-0006 | Task history | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| BKUP-0007 | Backup and restore wizards (paid) | mariadb, mysql, postgresql, sqlite | M2 |  |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |
| BKUP-0008 | Copy generated backup command | mariadb, mysql, postgresql, sqlite | M2 |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| BKUP-0009 | Dump with mysqldump from the UI | mariadb, mysql | M3 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0010 | Dump with pg_dump from the UI | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0011 | Restore with mysql client | mariadb, mysql | M3 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0012 | Restore with pg_restore and options | mariadb, mysql, postgresql, snowflake, sqlite | M2 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0013 | Restore plain SQL with psql | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0014 | Export and restore SQL Server data with bcp | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0015 | Run dump tools inside Docker containers | mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0016 | WSL paths for native tools | mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0017 | Tooltip of command-line flags for dump options | mysql, postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0018 | Native-tool database dump and restore | greenplum, mariadb, mysql, postgresql, singlestore, tidb, timescaledb, yugabytedb | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0019 | MySQL dump options | mariadb, mysql | M3 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0020 | PostgreSQL backup formats and options | postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0021 | PostgreSQL global backup (roles and tablespaces) | postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0022 | Restore with clean and create options | mysql, postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0023 | Native backup and restore for PostgreSQL and MySQL | mariadb, mysql, postgresql | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| BKUP-0024 | Built-in PostgreSQL dump without pg_dump | postgresql | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| BKUP-0025 | SQL Server native backup and restore | duckdb, mariadb, mysql, postgresql, redshift, sqlserver | M4 |  | ✔ |  |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |  |
| BKUP-0026 | Redis backup and restore | redis | M10 |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| BKUP-0027 | SQLite, libSQL and Cloudflare D1 backup | d1, libsql, sqlite | M10 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| BKUP-0028 | Logical database export to SQL | generic | M7 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| BKUP-0029 | Scheduled database backups | mysql, opengauss, postgresql | M9 |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| BKUP-0030 | Enterprise Backup profiles | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0031 | Partial backups and transportable tablespaces | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0032 | Backup compression and redo-only incrementals | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0033 | Backup to image file | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0034 | Backup recovery wizard | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0035 | Backup history and logs | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0036 | Encrypted table backup password | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0037 | Built-in backup with object selection | mariadb, mysql, postgresql, snowflake, sqlite | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0038 | Extract SQL from backup | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0039 | Cross-platform backup files | generic | M7 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0040 | Oracle Data Pump export/import UI | oracle | M5 |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |
| BKUP-0041 | mongodump/mongorestore wrappers | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0042 | Import SQL dump file | generic | M7 |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| BKUP-0043 | RMAN backup jobs and settings | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| BKUP-0044 | Back Up Database dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0045 | Differential backup | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0046 | Transaction log backup | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0047 | Backup media options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0048 | Backup compression | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0049 | Encrypted backups | sqlserver | M4 |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| BKUP-0050 | Backup devices | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0051 | Point-in-time restore timeline | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0052 | Restore options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0053 | Restore files and filegroups | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0054 | Page restore | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0055 | Verify backup media | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0056 | Detach database | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0057 | Take offline and bring online | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| BKUP-0058 | SQL dump of database | generic | M7 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| BKUP-0059 | Scheduled daily dumps | generic | M7 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| BKUP-0060 | Data Pump Job Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| BKUP-0061 | RMAN script templates | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## admin-security (167)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| ADMN-0001 | Admin pack | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| ADMN-0002 | User management dialogs | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| ADMN-0003 | Server properties dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| ADMN-0004 | Azure SQL Database create dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| ADMN-0005 | SQL Assessment | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| ADMN-0006 | Big Data Cluster management | sqlserver | — |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| ADMN-0007 | PIN lock before connecting | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| ADMN-0008 | Auto-disconnect on suspend, lock or idle | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| ADMN-0009 | Privacy mode | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| ADMN-0010 | Offline operation and telemetry opt-in | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| ADMN-0011 | Enterprise policy config | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| ADMN-0012 | Encrypted saved passwords in workspaces | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| ADMN-0013 | Create users and roles | sqlserver | M4 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0014 | Grant permissions via Grants pane | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0015 | Modify grants of an object | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0016 | Confirm SQL execution of data-modifying statements | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0017 | Confirm grid data changes before saving | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0018 | Trusted shell command allowlist | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0019 | Read-only connection flag with toolbar toggle | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0020 | Granular connection restrictions (data edit, structure edit, script execution, import) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0021 | OS-integrated credential storage | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0022 | Master password protection (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0023 | Secure storage browser and encryption algorithm choice (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0024 | External secret managers for connection credentials (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0025 | Change current database user password | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0026 | Project password and encrypted project configuration (PRO) | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0027 | Pre-provisioned connections and lock password | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0028 | Admin policy restrictions | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0029 | Web administration interface (Team Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| ADMN-0030 | Multiple sign-in methods (Team Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| ADMN-0031 | Fine-grained database and table permissions (Team Premium) | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| ADMN-0032 | Environment-variable configuration for web deployments | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| ADMN-0033 | Export path and remote download hardening | generic | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| ADMN-0034 | Client audit log | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| ADMN-0035 | Enforced audit logging for all users | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| ADMN-0036 | Login settings | mysql, sqlserver | M3 |  |  | ✔ | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| ADMN-0037 | Proxy and server certificates settings | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| ADMN-0038 | SSH host key verification | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0039 | CLI write guards | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0040 | Read-only connections with timed unlock | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0041 | Production protection per connection or database | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0042 | Dangerous SQL confirmation | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0043 | Environment watermark | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0044 | Encrypted credential storage | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0045 | Web login with captcha and lockout | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| ADMN-0046 | Table maintenance (optimize, check, analyze, repair) | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| ADMN-0047 | User manager | mariadb, mysql, oracle, postgresql, sqlserver | M2 |  | ✔ |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  | ✔ |  |
| ADMN-0048 | Client connections list | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0049 | Kill query or connection | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0050 | Connection details, locks and attributes | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0051 | Server logs viewer | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0052 | Startup and shutdown | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0053 | Options file editor | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0054 | User accounts list | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0055 | Expire password | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0056 | Account resource limits | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0057 | Administrative role presets | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0058 | Global privileges checklist | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0059 | Schema privileges entries | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0060 | Revoke all privileges | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0061 | Random passwords and lock settings | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0062 | Server status page | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0063 | Status and system variables browser | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0064 | Persist system variables | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0065 | Custom variable groups | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0066 | Copy variables to clipboard | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0067 | Audit Inspector | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0068 | Enterprise Firewall management | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0069 | Reset password to expired with random temporary password | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0070 | User designer per engine | mariadb, mysql | M3 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0071 | Roles and role membership | mariadb, mongodb, mysql, oracle, postgresql, snowflake, sqlserver | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0072 | Privilege grid with filters | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0073 | Oracle users with quotas and profiles | oracle | M5 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0074 | PostgreSQL users, groups and roles | postgresql | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0075 | SQL Server logins and database users | sqlserver | M4 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0076 | MongoDB users and roles | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0077 | Redis ACL users | redis | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0078 | Snowflake users and roles | snowflake | M11 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0079 | SQLite user management | sqlite | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0080 | DBA panel | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0081 | CDB/PDB management | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0082 | Initialization parameters | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0083 | Undo management, restore points and feature usage | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0084 | Database status and startup/shutdown | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0085 | Data Guard | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0086 | Sharding | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0087 | Resource Manager | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0088 | SQL Translation Framework | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0089 | Users, roles, profiles and audit settings | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0090 | Storage management | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0091 | DBA users, roles and scheduler jobs | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| ADMN-0092 | User editor and privilege management | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| ADMN-0093 | DBMS Scheduler tool | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| ADMN-0094 | Session Window | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| ADMN-0095 | DBMS Scheduler credentials and file watchers | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| ADMN-0096 | Database Mail configuration wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0097 | Send test email | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0098 | Database Mail log | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0099 | Create and edit logins | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0100 | Login status and securables | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0101 | Create database users | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0102 | Application roles | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0103 | Permissions grid on securables | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0104 | Credentials | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0105 | SQL Server Audit | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0106 | View audit logs | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0107 | Always Encrypted wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0108 | Always Encrypted assessment | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0109 | Online Always Encrypted encryption | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0110 | Always Encrypted key management | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0111 | Vulnerability assessment (legacy) | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0112 | Data Discovery and Classification | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0113 | Classification report | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0114 | Transparent Data Encryption management | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0115 | Ledger tables | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0116 | Database properties dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0117 | Database scoped configuration page | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0118 | New database dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0119 | Shrink database and files | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0120 | Index rebuild and reorganize | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0121 | New index dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0122 | Statistics management | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0123 | Create Partition Wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0124 | Data Compression Wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0125 | Linked server wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0126 | Resource Governor UI | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0127 | Full-text catalog management | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0128 | Database snapshots | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0129 | Error log viewer and recycling | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0130 | Windows logins on Managed Instance | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0131 | Auto index compaction and time zone database options | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0132 | Always On availability group wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0133 | Always On dashboard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0134 | Availability group failover wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0135 | Replication configuration wizards | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0136 | Replication Monitor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0137 | Log shipping configuration | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0138 | Policy-Based Management | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0139 | Evaluate policies from object | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0140 | SSIS catalog management | ssis | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0141 | Analysis Services administration | ssas | post-1.0 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0142 | Reporting Services administration | ssrs | post-1.0 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0143 | Row-level security and dynamic data masking objects | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| ADMN-0144 | Keychain password storage | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0145 | Safe Mode levels per connection | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0146 | Dangerous statement warnings | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0147 | Tamper-evident execution log | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0148 | Organization-enforced minimum Safe Mode | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0149 | Maintenance operations | mysql, postgresql | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| ADMN-0150 | Environment labels with production guard | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| ADMN-0151 | Backend-enforced read-only connections | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| ADMN-0152 | Destructive statement confirmations | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| ADMN-0153 | Sensitive column masking | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| ADMN-0154 | Configure grantees for system privileges | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0155 | User and role management | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0156 | Proxy users view | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0157 | Unified audit policies | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0158 | Audit SQL and system privileges | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0159 | SQL Firewall administration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0160 | Sensitive Data Protection | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0161 | Session Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0162 | Instance Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0163 | Administer tablespaces | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0164 | Toad Space Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0165 | Analyze All objects | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0166 | LogMiner front end | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| ADMN-0167 | Objects flashback | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## monitoring-performance (145)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| MONI-0001 | Estimated and actual plan viewer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0002 | Operator tooltips and properties | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0003 | Top operations pane | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0004 | Find node and highlight expensive operator | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0005 | Plan comparison | sqlserver | M4 |  |  |  |  |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0006 | Save, open and view plan XML | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0007 | Collapse plan subtrees | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0008 | Server dashboard | clickhouse, cockroachdb, mariadb, mongodb, mysql, oracle, postgresql, redis, sqlserver | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |  |  |  |
| MONI-0009 | Insight widgets from T-SQL | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0010 | Insight details flyout | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0011 | Built-in slow queries insight | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0012 | Table space usage insight | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0013 | Dashboard customization in settings | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0014 | Dashboard actions toolbar | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0015 | Dashboard color detection from hex | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| MONI-0016 | Performance diagnostics for the IDE | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0017 | Introspection diagnostic mode for slow loading | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0018 | Virtual views for monitoring queries | mysql, postgresql, sqlserver | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0019 | Visual explain plan with cost threshold | clickhouse, couchbase, db2, exasol, firebird, hana, hsqldb, mariadb, mongodb, mysql, oracle, postgresql, snowflake, sqlite, sqlserver, vertica | M2 |  | ✔ | ✔ |  | ✔ | ✔ |  | ✔ |  | ✔ |  | ✔ |  | ✔ |  | ✔ |
| MONI-0020 | Graphical plan diagram with heavy route | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0021 | Tabular plan view with node details | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0022 | Query trace panel for Cassandra/Yugabyte | cassandra, yugabyte | M11 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0023 | BigQuery result details panel | bigquery | M12 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0024 | Connection dashboards with built-in server charts | bigquery, exasol, mysql, oracle, postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0025 | Session manager | db2, exasol, greenplum, mariadb, mongodb, mysql, netezza, oracle, postgresql, redshift, sqlserver | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0026 | Lock manager | alloydb, db2, exasol, greenplum, oracle, postgresql | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0027 | Data monitors | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  | ✔ |
| MONI-0028 | Monitor auto reload | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| MONI-0029 | Monitor charts | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| MONI-0030 | Start monitors at startup | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| MONI-0031 | Explain plan cost coloring | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| MONI-0032 | Explain graph zoom and detail level | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| MONI-0033 | Save, load and compare explain plans | oracle | M5 |  |  |  |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  | ✔ |
| MONI-0034 | Explain plan settings per database | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| MONI-0035 | Driver runtime monitor | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| MONI-0036 | Oracle session diagnostics | oceanbase, oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| MONI-0037 | Process and session views and dashboards | mysql, postgresql | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| MONI-0038 | MySQL query profiling and status | mariadb, mysql | M3 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| MONI-0039 | Server monitor process list | mariadb, mongodb, mysql, oracle, postgresql, redis, snowflake, sqlserver | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| MONI-0040 | Server variables list and editor | mariadb, mysql | M3 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| MONI-0041 | Command statistics graphs | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| MONI-0042 | Performance dashboard | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0043 | Dashboard tooltips | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0044 | Performance schema reports | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0045 | Unused indexes report | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0046 | Full table scan reports | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0047 | Report export and copy query | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0048 | Performance schema setup | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0049 | Install sys schema helper | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0050 | Query statistics | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0051 | Explain cost color coding | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0052 | Explain cost and row labels | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0053 | Tabular, JSON and traditional explain | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0054 | EXPLAIN ANALYZE with safety opt-in | mariadb, mysql, postgresql | M2 |  |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| MONI-0055 | Hash join visualization | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0056 | Visual/tabular explain switcher | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0057 | Explain plan as JSON, text and grid | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0058 | Explain statistics per node type and relation | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0059 | Explain selected text | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0060 | Server status counters | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0061 | Autotrace pane | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0062 | SQL Tuning Advisor | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0063 | Real Time SQL Monitor | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0064 | Instance Viewer | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0065 | AWR snapshots, baselines and templates | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0066 | ADDM findings | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0067 | ASH report viewer | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0068 | Trace File Browser | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |
| MONI-0069 | Sessions and locks reports | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0070 | Task Monitor | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0071 | Real Time SQL Monitor dashboard | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0072 | ASH and AWR reports | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| MONI-0073 | Load Tester | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| MONI-0074 | Monitor dbms_alert and dbms_pipe events | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| MONI-0075 | Actual execution plan | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0076 | Plan zoom and navigation | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0077 | Find node in plan | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0078 | Show plan XML | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0079 | Open plan in a new tab | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0080 | Live query statistics | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0081 | Live statistics from Activity Monitor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0082 | Compare showplan | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0083 | Side-by-side plan layout and dual properties | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0084 | Analyze actual execution plan | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0085 | Multi-statement plan analysis | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0086 | Missing index hints in plans | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0087 | Plan warnings | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0088 | Actual I/O statistics in plans | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0089 | Activity Monitor overview | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0090 | Activity Monitor processes pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0091 | Kill process from Activity Monitor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0092 | Resource waits pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0093 | Data file I/O pane | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0094 | Recent and active expensive queries | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0095 | Activity Monitor column filtering and sorting | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0096 | Activity Monitor refresh interval | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0097 | Query Store settings page | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0098 | Query Store regressed queries report | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0099 | Query Store overall resource consumption | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0100 | Query Store top resource consuming queries | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0101 | Query Store queries with forced plans | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0102 | Query Store queries with high variation | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0103 | Query Store wait statistics report | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0104 | Query Store tracked queries | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0105 | Force and unforce plans from reports | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0106 | Compare plans in Query Store | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0107 | Query Store replica selector | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0108 | Query Store report time format | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0109 | Query Store hints | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0110 | Performance Dashboard report | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0111 | Database Engine Tuning Advisor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0112 | DTA workload sources | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0113 | DTA recommendations and reports | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0114 | Analyze query in DTA from editor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0115 | Query Hint Recommendation tool | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0116 | Log File Viewer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0117 | Log File Viewer export | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0118 | Data collection management data warehouse | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0119 | EXPLAIN visualization | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| MONI-0120 | Query Insights (Pro) | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| MONI-0121 | Table health checks | mariadb, mysql, postgresql | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| MONI-0122 | Automatic plan issue detection | mariadb, mysql, postgresql | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| MONI-0123 | Web plan viewer | mysql, postgresql | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| MONI-0124 | Auto Trace statistics | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0125 | Auto Optimize SQL | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0126 | SQL Optimizer integration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0127 | Oracle Tuning Advisor front end | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0128 | Benchmark Factory load testing hand-off | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0129 | Session lock and blocking detail tabs | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0130 | Top Session Finder | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0131 | Database Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0132 | Database Probe | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0133 | DB Health Check/Health Scan | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0134 | AWR browser and ADDM/AWR reports | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0135 | Statspack browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0136 | Shared Pool Browser (SGA trace) | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0137 | Alert log viewer | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0138 | Index monitoring | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0139 | Redo log manager and switch frequency map | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0140 | Spotlight on Oracle integration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| MONI-0141 | Plan viewer for every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M15 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0142 | Estimated and actual plans with operator details | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M15 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0143 | Raw plan formats, saved plans and export | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M15 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0144 | Compare plans and plan history | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M15 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| MONI-0145 | Nearest equivalent for engines without query plans | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M15 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |

## debugging-profiling (53)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| DBUG-0001 | Profiler extension | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DBUG-0002 | Open xel event files | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DBUG-0003 | Profiler session templates | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| DBUG-0004 | PL/SQL debugger | oceanbase, oracle | M5 | ✔ | ✔ |  |  |  |  |  | ✔ |  | ✔ |  |  |  | ✔ |  | ✔ |
| DBUG-0005 | Compile PL/SQL with debug information | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0006 | Breakpoints in routines and anonymous blocks | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0007 | Step, pause, resume and restart debug sessions | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0008 | Inspect variables, watches and evaluate expressions | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0009 | Debug triggers via DML | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0010 | utPLSQL test runner | oracle | M5 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0011 | tSQLt test runner | sqlserver | M4 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0012 | PL/pgSQL debugger | postgresql | M2 |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0013 | REF CURSOR preview in debugger | oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| DBUG-0014 | Remote debugging | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DBUG-0015 | Debugger port and firewall configuration | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DBUG-0016 | Hierarchical profiler integration | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |
| DBUG-0017 | Run/Debug/Profile parameters dialog | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DBUG-0018 | Unit testing framework | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DBUG-0019 | Unit test suites, library and reports | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| DBUG-0020 | Unit tests from execution results | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  | ✔ |
| DBUG-0021 | Variable list with compound values | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0022 | Error breakpoints | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0023 | Save/load breakpoints | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0024 | DBMS_DEBUG and DBMS_DEBUG_JDWP support with setup wizard | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0025 | Grant debug privileges from UI | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0026 | Execution trace in Test Window | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0027 | PL/SQL Profiler | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0028 | Test Manager regression testing | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0029 | Standard tests per program unit | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| DBUG-0030 | XEvent Profiler quick sessions | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0031 | Extended Events new session dialog | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0032 | Extended Events session wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0033 | Start and stop XEvent sessions | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0034 | Watch live event data | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0035 | Event viewer column selection and merging | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0036 | Event viewer filters | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0037 | Event viewer grouping and aggregation | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0038 | Event viewer bookmarks and find | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0039 | Show runtime query plan from event | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0040 | Export event data | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0041 | SQL Server Profiler | sqlserver, ssas | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0042 | Profiler trace save to file or table | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0043 | Profiler trace replay | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0044 | Correlate trace with performance counters | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| DBUG-0045 | Watches and smart watches | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0046 | Call stack, DBMS output and PL/SQL results panes | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0047 | Set parameters for debug runs including triggers | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0048 | Script debugger | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0049 | Debug external sessions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0050 | DBMS Profiler integration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0051 | utPLSQL support | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0052 | Code Tester for Oracle integration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| DBUG-0053 | Unit Test Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## automation-scheduling (87)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| AUTO-0001 | SQL Agent jobs | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| AUTO-0002 | Sequential multi-step runs via before-launch chains | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0003 | Temporary vs permanent run configurations | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0004 | Run configuration templates | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0005 | Allow parallel instances of a run configuration | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0006 | Batch JSON actions for data source CLI | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0007 | HTTP request run configurations | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0008 | Shell commands on connection events | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0009 | Email export results via SMTP profiles (PRO) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0010 | Send export results to Slack (PRO) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0011 | Saved tasks for tool configurations | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0012 | Task timeouts | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0013 | Run actions from the command line | oracle | M5 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0014 | Engine-specific maintenance tasks | exasol, mysql, oracle | M3 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0015 | Task scheduler via OS scheduler (Enterprise/Ultimate) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0016 | Composite tasks | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0017 | SQL script tasks with variables and multiple targets | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0018 | Headless task execution with variables (PRO) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0019 | Non-destructive model deploy | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AUTO-0020 | Deploy migration scripts and journal | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AUTO-0021 | Command-line deploy for CI/CD | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AUTO-0022 | Generate JavaScript from export/import jobs | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AUTO-0023 | Node.js scripting API | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AUTO-0024 | Run JavaScript shell scripts in the app | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AUTO-0025 | Client-side commands | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0026 | Dry run mode | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0027 | @set variables and result naming | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0028 | @describe and @call | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0029 | @echo and @log | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0030 | @notify and @beep | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0031 | @mail command | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0032 | @open and @window | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0033 | dbviscmd command-line interface | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0034 | Scheduled jobs via OS scheduler | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0035 | CLI connection management | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0036 | CLI execution options | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0037 | CLI password sources | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0038 | CLI in CI/CD pipelines | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AUTO-0039 | DBML export and schema drift check in CI | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AUTO-0040 | Standalone CLI | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AUTO-0041 | Desktop deep links | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AUTO-0042 | Batch jobs combining many tasks | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0043 | OS-level task scheduling | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0044 | Email notification with placeholders | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0045 | Continue on error and job history | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0046 | Timestamped output files | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0047 | Saved profiles for every wizard | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0048 | Scheduler objects | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| AUTO-0049 | Scheduler design editor | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| AUTO-0050 | SQL Server Agent node | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0051 | Create Agent job | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0052 | T-SQL job steps | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0053 | CmdExec and PowerShell job steps | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0054 | SSIS and SSAS job steps | sqlserver, ssas, ssis | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0055 | Job step flow control | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0056 | Job step output logging | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0057 | Job tokens | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0058 | Job schedules | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0059 | Job notifications | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0060 | Start job at step and stop job | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0061 | Enable or disable jobs | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0062 | Job categories | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0063 | Job history viewer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0064 | Job Activity Monitor | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0065 | Agent operators | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0066 | Fail-safe operator | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0067 | Alerts on error number or severity | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0068 | Performance condition alerts | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0069 | WMI event alerts | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0070 | Alert responses | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0071 | Agent proxies and credentials | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0072 | Multiserver administration | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0073 | Agent properties | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0074 | Agent error log viewer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0075 | Script any action to an Agent job | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0076 | Maintenance Plan Wizard | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0077 | Maintenance plan designer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0078 | Multiserver maintenance plans | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0079 | Maintenance plan reporting | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AUTO-0080 | AppleScript, URL scheme and Raycast | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| AUTO-0081 | Automation Designer apps and actions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0082 | Action parameter files | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0083 | Task Scheduler integration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0084 | Action recall/rerun menu | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0085 | Save wizard settings as actions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0086 | Workbook workflows | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| AUTO-0087 | Automation scripts with activities and variables | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## reporting-bi (59)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| REPT-0001 | Charts from results | generic | M9 | ✔ |  |  |  | ✔ | ✔ |  |  | ✔ |  | ✔ |  |  |  |  |  |
| REPT-0002 | Multiple chart series and axis grouping | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0003 | Export chart as PNG | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0004 | Chart export, copy, print and zoom | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0005 | Custom dashboard charts defined by SQL | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0006 | Dashboard web and Tableau charts | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0007 | Detachable dashboard panels | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0008 | Tableau integration (Enterprise/Ultimate) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0009 | Chart definitions saved in SQL script | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| REPT-0010 | Chart HTML export | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| REPT-0011 | Geo data on maps | mysql, postgresql, sqlserver | M2 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| REPT-0012 | Map HTML export | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| REPT-0013 | Database documentation viewer | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| REPT-0014 | Data profiling of table or query results | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| REPT-0015 | Column statistics panel | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0016 | Profiling spotlight | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0017 | Data dictionary PDF generator | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0018 | Data dictionary layout themes | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0019 | Scheduled data dictionary generation | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0020 | BI workspace | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0021 | BI data sources from databases, files and ODBC | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0022 | Cross-source visual joins | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0023 | Live and archive data source modes | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0024 | BI custom fields | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0025 | Profiling inside BI data sources | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0026 | 20+ chart types | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0027 | Drag-and-drop chart shelves | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0028 | In-chart aggregations and running totals | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0029 | Reference, target and trend lines | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0030 | KPI value card with previous value comparison | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0031 | BI global parameters | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0032 | Multi-page dashboards with page links | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0033 | Cross-filtering interaction controls | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0034 | Saved query dashboard tiles | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| REPT-0035 | Dashboard presentation mode with auto refresh | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0036 | Dashboard print and export | sqlserver | M4 |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0037 | BI themes | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0038 | Create BI workspace from table | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0039 | Separate data filter and display filter in charts | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0040 | Predefined reports | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0041 | User-defined reports | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0042 | Report bind variables | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0043 | PDF export formatting | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0044 | Reports with custom report files | oracle, sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |
| REPT-0045 | Reporting repository schema | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0046 | Print/export diagrams to PDF, PNG, JPG, SVG and HTML | generic | M9 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0047 | Notebook chart output | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| REPT-0048 | Query Reporter command-line tool | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| REPT-0049 | plsqldoc HTML documentation plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| REPT-0050 | Custom reports | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| REPT-0051 | Data dictionary export | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| REPT-0052 | Notebook charts and KPI cards | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| REPT-0053 | Notebook report view and export | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| REPT-0054 | HTML Schema Doc Generator | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| REPT-0055 | HTML Database Doc Generator | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| REPT-0056 | Reports Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| REPT-0057 | Master/Detail Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| REPT-0058 | Pivot grid with configurable data area | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| REPT-0059 | Dimensional viewer | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## ai (134)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| AI-0001 | AI Code with GitHub Copilot | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  | ✔ |
| AI-0002 | Machine Learning extension | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| AI-0003 | AI Shell agent (paid) | generic | M9 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| AI-0004 | AI Shell custom instructions and read-only auto-run | generic | M9 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| AI-0005 | Bring-your-own AI provider | generic | M9 |  |  |  | ✔ |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |
| AI-0006 | AI for MongoDB and Redis commands | mongodb, redis | M10 |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| AI-0007 | AI chat with database schema context | generic | M9 | ✔ | ✔ |  |  | ✔ |  |  |  | ✔ |  |  | ✔ |  |  |  |  |
| AI-0008 | Consent setting for database context in AI | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0009 | Attach individual database objects to AI chat | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0010 | Mention schema in prompt to attach it | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0011 | Attach project files to AI chat | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0012 | Text-to-SQL in the editor | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0013 | In-editor diff for AI-generated SQL | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0014 | AI help in the Modify table dialog | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0015 | Explain with AI for execution errors | generic | M9 | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0016 | Fix with AI for execution errors | generic | M9 | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0017 | AI intentions to explain or fix SQL problem under caret | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0018 | Explain code with AI aware of current schema | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0019 | Analyze query plan with AI | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0020 | Optimize query with AI | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0021 | Model selection including third-party and local models | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0022 | AI inline code completion | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0023 | Floating toolbar with AI actions on selection | generic | M9 | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0024 | Coding agents inside the IDE | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0025 | External agents via Agent Client Protocol | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0026 | Agent sessions with review of changes | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0027 | Run SQL snippets from AI chat | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0028 | Tabular agent output shown in grid | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0029 | Create SQL file from chat with dialect and data source | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0030 | Built-in MCP server | oracle | M5 | ✔ |  |  | ✔ | ✔ | ✔ |  | ✔ | ✔ | ✔ | ✔ |  |  |  |  |  |
| AI-0031 | MCP database tools | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0032 | AI database permission settings | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0033 | Agent skills for database work | generic | M9 | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0034 | Consent prompt before agent database operations | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0035 | Agent-run queries recorded in query history | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0036 | Agent-created objects appear immediately in explorer | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0037 | Token-saving object links for agents | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0038 | Import data sources from other tools via agent | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0039 | AI explanation of execution plans | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0040 | AI smart mapping of target types (PRO) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0041 | Multiple AI providers and profiles | generic | M9 |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0042 | AI metadata scope control | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0043 | Open files as tables from AI chat | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0044 | Image attachments and voice dictation in AI chat | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0045 | Per-conversation model switching and usage display | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0046 | Inline @ai command in SQL editor | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0047 | AI execution safety policy per query type | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0048 | AI ghost-text autocomplete (PRO) | generic | M9 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0049 | Explain query with AI (PRO) | oracle | M5 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |
| AI-0050 | Describe database object with AI (PRO) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0051 | AI agent tools (PRO) | sqlserver | M9 |  |  |  | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0052 | External MCP servers as AI tools (PRO) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0053 | Custom AI prompt instructions | generic | M9 |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0054 | AI response language and join style settings | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0055 | AI data privacy consent and request logging | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0056 | AI analysis of data compare results | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| AI-0057 | AI chat execution modes | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0058 | AI charts | generic | M9 |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |
| AI-0059 | AI consultant mode for procedures and views | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0060 | AI self-correction of failed queries | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0061 | Multi-provider AI assistant | oracle | M5 |  |  |  |  |  |  |  | ✔ | ✔ |  |  | ✔ |  | ✔ |  |  |
| AI-0062 | Server chat across databases (Premium) | mariadb, mysql, postgresql, sqlserver | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0063 | Built-in AI gateway and own API keys | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0064 | ChatGPT account sign-in | generic | M9 |  |  |  |  |  | ✔ |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0065 | GraphQL chat | graphql | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0066 | Theme AI assistant | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| AI-0067 | Disable AI features | generic | M9 |  |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  |  |  |  |
| AI-0068 | Run, copy or insert AI-generated code | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0069 | AI model selection | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0070 | Built-in AI connection | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0071 | Local models via Ollama or LM Studio | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0072 | Administrator AI settings | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0073 | Local context selection model | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| AI-0074 | Local CLI agents as AI backends | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0075 | Ask mode | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0076 | AI context binding and @-mentions | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0077 | AI skills, instructions and templates | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0078 | AI write safety | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0079 | AI SQL block actions and conversation history | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0080 | MCP access modes and allowlists | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0081 | MCP call history | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0082 | CLI agent skill setup | generic | M9 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| AI-0083 | Generate table structure from natural language | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0084 | AI table review | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0085 | AI-generated table and column comments | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0086 | Saved reusable AI actions | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0087 | Ask AI inside query editor | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0088 | AI diff review before applying | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0089 | Open AI answer in new query tab | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0090 | Compare answers across AI models | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0091 | Fork a chat session | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0092 | Fill with AI in the data grid | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0093 | Fill with AI personas, preview and saved actions | generic | M9 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0094 | AI Enrichment | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| AI-0095 | AI Create from natural language | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| AI-0096 | AI Modify, Finish, Fix, Optimize, Add Comments | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| AI-0097 | AI Review, Explain and Ask Question | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| AI-0098 | Custom AI functions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| AI-0099 | AI usage report and cost control | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| AI-0100 | AI from Object Browser | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| AI-0101 | Copilot chat window | fabric, sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0102 | Inline chat in editor | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0103 | Copilot code actions: document, explain, fix, optimize | sqlserver | M9 |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0104 | Copilot code completions | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0105 | Next edit suggestions | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0106 | Agent tool approvals | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0107 | Agent opens tool windows | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0108 | Agent interacts with Object Explorer | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0109 | Agent diagnostic skills | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0110 | Agent query performance tuning | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0111 | Database instructions via extended properties | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0112 | Copilot execution context user | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0113 | Chat context and threads | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0114 | Chat interacts with results pane | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0115 | Copilot admin controls | generic | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0116 | Connection banner in responses | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0117 | Ask Copilot in feature search | generic | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0118 | Copilot walkthrough | generic | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0119 | Sync chat to active editor | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| AI-0120 | Many AI providers including local Ollama | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0121 | AI chat with Ask, Edit and Agent modes | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0122 | AI context attachments and slash commands | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0123 | AI query actions and inline suggestions | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0124 | Per-connection AI policy and rules | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0125 | MCP tokens, approvals and activity log | generic | M9 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| AI-0126 | AI plan analysis | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0127 | Text-to-SQL with schema snapshot | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0128 | AI naming of result tabs and notebook cells | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0129 | Editable AI prompts | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0130 | One-click MCP client setup | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0131 | MCP read-only policies | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0132 | MCP approval gates | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0133 | AI activity audit log | generic | M9 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| AI-0134 | AI Ask in workbooks | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## collaboration-vcs (81)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| COLB-0001 | SQL database projects | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0002 | Create project from database | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0003 | Publish project with profiles | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0004 | Project target platforms | fabric, sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0005 | Table designer inside projects | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0006 | Git source control | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0007 | Open folder workspaces | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| COLB-0008 | Cloud workspaces (paid) | generic | M6 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| COLB-0009 | Per-item sharing permissions | generic | M6 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| COLB-0010 | Import queries from PopSQL repositories | generic | M6 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| COLB-0011 | Git integration | oracle | M5 | ✔ |  |  | ✔ |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |
| COLB-0012 | Commit tool window with partial commits | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0013 | Fetch, pull and update from remote | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0014 | Branch management | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0015 | Merge, rebase and cherry-pick | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0016 | Three-way merge conflict resolver | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0017 | Git log and history browsing | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0018 | Changelists, shelve and stash | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0019 | Patches | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0020 | Undo changes, revert and reset | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0021 | Tags and GPG signing | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0022 | Git worktrees | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0023 | GitHub integration | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0024 | GitLab integration | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0025 | CI workflow file support | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0026 | Issue tracker links in commits | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0027 | Version database schema via DDL data source in Git | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0028 | Shared run configurations and data source settings | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0029 | Gutter change markers and blame | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0030 | Projects grouping connections, scripts and diagrams | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0031 | Project export and import | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0032 | Link and unlink external folders as projects via command line | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0033 | Git commit search (PRO) | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0034 | Git integration for projects (Enterprise/Ultimate) | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0035 | Database model as YAML and SQL files | generic | M6 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| COLB-0036 | Cloud storage for connections and scripts | generic | M6 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| COLB-0037 | Shared cloud folders with roles (Premium) | generic | M6 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| COLB-0038 | Public knowledge base of SQL scripts | generic | M6 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| COLB-0039 | Team files with permissions (Team Premium) | generic | M6 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| COLB-0040 | Git change view and undo | generic | M6 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| COLB-0041 | Git conflict resolution | generic | M6 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| COLB-0042 | Git commit history browser | generic | M6 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| COLB-0043 | GitHub authentication | generic | M6 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| COLB-0044 | Workspaces | generic | M6 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| COLB-0045 | Encrypted config export/import | generic | M6 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| COLB-0046 | Navicat Cloud sync | generic | M6 |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| COLB-0047 | Share snippets to team projects | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0048 | On-Prem Server | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0049 | Shared projects with member rights | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0050 | Push synchronization and cache control | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0051 | Personal profile sync | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0052 | Centralized account administration portal | generic | M6 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0053 | Cart | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0054 | Deploy cart to cloud | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0055 | Subversion integration | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0056 | Perforce and CVS integration | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0057 | Change Manager change plans | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0058 | Git integration for designs | generic | M6 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0059 | Subversion integration for designs | generic | M6 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0060 | Share diagrams with SQL Developer Web | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| COLB-0061 | Project Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  | ✔ |
| COLB-0062 | Worksets | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| COLB-0063 | Built-in Git and Subversion | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| COLB-0064 | SCC Version Control plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| COLB-0065 | Project database references | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0066 | Git diff and commit of scripts | generic | M6 |  |  |  | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| COLB-0067 | Git settings | generic | M6 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0068 | Solution Explorer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0069 | Project connections | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0070 | Schema compare and publish files in Solution Explorer | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| COLB-0071 | iCloud sync (Pro) | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| COLB-0072 | Encrypted connection file export | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| COLB-0073 | Linked folders of connection files (Pro) | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| COLB-0074 | Team Catalog and Team Library (Team) | generic | M6 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| COLB-0075 | Handoff between Apple devices (Pro) | generic | — |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| COLB-0076 | Markdown schema notes | generic | M6 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| COLB-0077 | Team Coding | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| COLB-0078 | Team Coding VCS integration | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| COLB-0079 | Team Coding Manager | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| COLB-0080 | Project Manager file syntax check and FTP | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| COLB-0081 | Publish to Toad Intelligence Central | generic | M6 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |

## nosql (93)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| NOSQ-0001 | Jupyter notebooks | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0002 | SQL kernel notebooks | postgresql, sqlserver | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0003 | Change notebook connection | sqlserver | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0004 | Python kernel notebooks | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0005 | Notebook package manager | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0006 | PowerShell notebooks | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0007 | Kqlmagic in Python notebooks | kusto | post-1.0 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0008 | Kusto kernel notebooks | kusto | post-1.0 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0009 | Log Analytics kernel notebooks | loganalytics | post-1.0 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0010 | Charts in SQL notebooks | sqlserver | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0011 | WYSIWYG markdown editing | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0012 | Run all and run cell | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0013 | Split and collapsible cells | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0014 | Notebook views | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0015 | Papermill parameterization | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0016 | URI parameterization | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0017 | Run with Parameters action | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0018 | Jupyter Books | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0019 | Trusted notebooks | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0020 | Python dependencies wizard | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0021 | Cosmos DB Mongo shell and collections | mongodb | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0022 | MongoDB Atlas extension | mongodb | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0023 | Move and convert cells | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0024 | Find in notebook | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0025 | Pin notebooks | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0026 | SQL notebook results streaming | sqlserver | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0027 | Spark kernels for Big Data Clusters | sqlserver | — |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0028 | .NET Interactive notebooks | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0029 | Open notebook from browser | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0030 | Use own Python or Anaconda | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0031 | Clear all outputs and run all toolbar | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0032 | Markdown toolbar shortcuts | generic | M10 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| NOSQ-0033 | MongoDB table view, editing and SQL | mongodb | M10 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| NOSQ-0034 | MongoDB client-side field-level encryption | mongodb | M10 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| NOSQ-0035 | Redis key browser | redis | M10 |  | ✔ |  |  |  |  | ✔ | ✔ | ✔ |  |  |  |  |  |  |  |
| NOSQ-0036 | MongoDB documents in a grid | couchbase, mongodb | M10 | ✔ | ✔ |  |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |
| NOSQ-0037 | Add fields to MongoDB documents from the grid | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0038 | Edit raw JSON of a document | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0039 | JSON as default extractor for MongoDB | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0040 | Redis key browsing via SCAN with key filter | redis | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0041 | Hierarchical Redis key tree by separator | redis | M10 | ✔ |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |
| NOSQ-0042 | Redis Stack module commands | redis | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0043 | Redis multiple logical databases | redis | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0044 | MongoDB shell scripts in console | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0045 | MongoDB schema inference sample size | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0046 | MongoDB read preference and replica set settings | mongodb | M10 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0047 | DynamoDB PartiQL queries | dynamodb | M12 | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0048 | Cassandra CQL support | cassandra | M11 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0049 | Couchbase Query Service | couchbase | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0050 | MongoDB document browsing and editing (PRO) | mongodb | M10 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0051 | MongoDB JavaScript and shell commands in editor (PRO) | mongodb | M10 |  |  |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |
| NOSQ-0052 | SQL dialect over MongoDB (PRO) | mongodb | M10 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0053 | Redis standalone, cluster and sentinel connections (PRO) | redis | M10 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0054 | Redis CLI commands and Lua scripts in editor (PRO) | redis | M10 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0055 | Cassandra CQL browsing, editing and querying (PRO) | cassandra | M11 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0056 | DynamoDB tables and JSON documents (PRO) | dynamodb | M12 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0057 | Couchbase buckets and N1QL (PRO) | couchbase | M8 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0058 | InfluxDB InfluxQL/Flux querying with graphs (PRO) | influxdb | M12 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0059 | Neo4j graph browsing (PRO) | neo4j | M12 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0060 | MongoDB collection browsing with JSON view | mongodb | M10 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| NOSQ-0061 | Mongo shell (Premium) | mongodb | M10 |  |  |  |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |
| NOSQ-0062 | Redis script generation and runner | redis | M10 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| NOSQ-0063 | DynamoDB and Firestore support (Premium) | dynamodb, firestore | M12 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| NOSQ-0064 | Document filtering with shell syntax | mongodb | M10 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| NOSQ-0065 | View and edit whole documents | couchbase, mongodb | M10 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| NOSQ-0066 | Document scripts | couchbase, mongodb | M10 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| NOSQ-0067 | Redis type editors | redis | M10 |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0068 | Redis TTL and key creation | redis | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0069 | Redis command line | redis | M10 |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0070 | Redis Pub/Sub window | redis | M10 |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0071 | Redis server dashboard and slowlog | redis | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0072 | Redis bulk operations | redis | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0073 | MongoDB shell queries with autocomplete | mongodb | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0074 | MongoDB collection and index management | mongodb | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0075 | MongoDB GridFS management | mongodb | M10 |  | ✔ |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0076 | MongoDB import, export, backup and restore | mongodb | M10 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0077 | Vector database workspaces | chromadb, milvus, qdrant, weaviate | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0078 | Search engine index browsing | elasticsearch, meilisearch | M11 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0079 | CouchDB documents with Mango filters | couchdb | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0080 | HBase browser | hbase | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0081 | Message queue workspaces | kafka, mqtt, pulsar, rabbitmq, rocketmq | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0082 | Config and service registry workspaces | consul, etcd, nacos, zookeeper | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| NOSQ-0083 | MongoDB map-reduce designer | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0084 | MongoDB server-side function editor | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0085 | Redis show/hide empty databases | redis | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0086 | MongoDB find builder and aggregate builder | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0087 | MongoDB field type coloring | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0088 | MongoDB schema analysis | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0089 | Aggregation pipeline designer | mongodb | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0090 | Redis key search and incremental fetch | redis | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0091 | Execute Redis command file | redis | M10 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| NOSQ-0092 | MongoDB shell and Redis CLI in editor | mongodb, redis | M10 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| NOSQ-0093 | MongoDB Extended JSON and Redis grid editing | mongodb, redis | M10 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |

## ui-ux-productivity (147)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| UIUX-0001 | Keyboard shortcuts | generic | M1 |  | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  | ✔ |  | ✔ |  |
| UIUX-0002 | Workspaces | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  | ✔ |
| UIUX-0003 | Welcome page | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0004 | Auto-closing notifications | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0005 | Run selected text in terminal | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0006 | Multiple terminals | generic | M9 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0007 | Feature tour | generic | M13 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0008 | Welcome page quick actions | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0009 | Keyboard shortcut customization | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| UIUX-0010 | Global quick search | generic | M1 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| UIUX-0011 | Tabbed workspace with tab persistence | generic | M1 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| UIUX-0012 | Multi-window support | generic | M1 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| UIUX-0013 | Zen editor mode | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| UIUX-0014 | Editor font size controls | generic | M2 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| UIUX-0015 | Keyboard shortcuts reference and customizable keybindings | oracle | M5 |  |  |  |  | ✔ |  | ✔ |  | ✔ |  |  |  |  |  |  | ✔ |
| UIUX-0016 | Themes with light/dark/auto modes | oracle | M5 |  | ✔ |  | ✔ |  |  | ✔ |  | ✔ |  |  |  |  | ✔ |  |  |
| UIUX-0017 | INI configuration system | generic | M1 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| UIUX-0018 | Search Everywhere | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0019 | Search Everywhere for database objects with type commands | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0020 | Math evaluation in Search Everywhere | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0021 | Find Action | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0022 | Go to file and Select In | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0023 | Navigation bar | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0024 | Recent files, locations and changes | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0025 | Structure popup and tool window | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0026 | Navigate between errors and warnings | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0027 | Go to line and column | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0028 | Bookmarks with mnemonics and lists | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0029 | Speed search in tool windows and settings | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0030 | Switcher popup | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0031 | Configurable keymaps | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0032 | Quick lists | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0033 | Customize menus and toolbars | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0034 | Tool window layouts and view modes | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0035 | IDE viewing modes | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0036 | Presentation Assistant | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0037 | Themes and colour schemes | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0038 | Background image | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0039 | IDE zoom | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0040 | Accessibility support | oracle | M5 | ✔ |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| UIUX-0041 | Language and region | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0042 | Notifications center | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0043 | Feature trainer | generic | M13 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0044 | Tip of the day and quick start | generic | M13 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0045 | Settings backup and sync | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0046 | Settings export and import | generic | M1 | ✔ |  |  | ✔ |  |  |  |  |  | ✔ |  | ✔ |  |  |  |  |
| UIUX-0047 | Tasks and contexts | generic | M6 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0048 | Advanced settings page | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0049 | Password storage choice | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0050 | HTTP proxy settings | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0051 | Server certificate management | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0052 | Project security trust prompts | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0053 | Classic UI optional | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0054 | Color-coded connections, editors and tabs by connection type | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0055 | SQL editor layout controls | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0056 | Background tasks view with cancel | generic | M1 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0057 | Light, dark and classic themes with high-contrast support | generic | M1 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0058 | Localized interface | generic | M1 |  |  |  |  | ✔ | ✔ |  |  | ✔ |  |  |  |  |  |  |  |
| UIUX-0059 | Screen reader and keyboard-only accessibility | generic | M1 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0060 | Command palette | generic | M1 |  |  |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0061 | Editor navigation history | generic | M6 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0062 | Toolbar customization | oracle | M5 |  |  |  | ✔ | ✔ |  |  |  |  | ✔ |  |  |  |  |  |  |
| UIUX-0063 | Configurable confirmation dialogs | generic | M1 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0064 | Pre-configured variables | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0065 | Custom JSON color themes | generic | M1 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| UIUX-0066 | Settings in a tab and persisted zoom | generic | M1 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| UIUX-0067 | Customizable main window | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0068 | Tab grouping, splitting and floating | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0069 | Tab label patterns and connection colors | generic | M2 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0070 | Appearance and fonts | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0071 | Notifications view | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0072 | Printing grids, charts and graphs | generic | M9 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0073 | Internationalization fonts and encoding | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0074 | Built-in file chooser | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0075 | Tool Properties | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0076 | Demo database | h2 | M8 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| UIUX-0077 | Tab restoration options | generic | M2 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| UIUX-0078 | Dark mode and localization | oracle | M5 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  | ✔ | ✔ |
| UIUX-0079 | Launch command-line client with current session | mariadb, mysql | M3 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| UIUX-0080 | Reopen files and tab click preferences | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| UIUX-0081 | Unicode support throughout | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| UIUX-0082 | Translated user interface | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| UIUX-0083 | Home screen panes | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0084 | Recent models list | mysql | M3 |  |  | ✔ | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0085 | Create EER model from database shortcut | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0086 | Keyboard navigation on home screen | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0087 | Sidebar and secondary sidebar panels | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0088 | Welcome message toggle | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0089 | Configurable map service URL | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0090 | Multiple instances option | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0091 | Log level setting | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0092 | Share any object by Navicat URI | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0093 | Open object from URI with connection mapping | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0094 | Native desktop builds for Windows, macOS and Linux | generic | M1 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0095 | Connection color coding propagated to tabs | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0096 | Starred connections and show-starred filter | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0097 | Favorites with numbered hotkeys | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0098 | Focus mode | generic | M1 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0099 | Tab opening policy and session restore | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0100 | Safe confirm dialog and SQL preview before save | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0101 | History log viewer | generic | M2 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0102 | Detachable windows and multiple forms per object | generic | M1 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0103 | Look-and-feel and shortcut customization | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| UIUX-0104 | Command-line interface | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| UIUX-0105 | Ribbon UI with Quick Access Toolbar | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0106 | SDI and MDI modes | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0107 | Crash recovery | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0108 | Configurable key mapping | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0109 | Application title formatting | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0110 | High-DPI and translations | oracle | M5 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0111 | Docking tool windows | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0112 | Window type color coding | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0113 | Colored or grey icon sets and reduced icon sizes | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0114 | Horizontal mouse wheel and multi-monitor layouts | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| UIUX-0115 | Presenter mode | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0116 | Query shortcuts | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0117 | Dockable tool windows | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0118 | Feature search | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0119 | Startup options | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0120 | Unified settings experience | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0121 | Output window SMO channel | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0122 | Built-in web browser | generic | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0123 | Localized UI | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0124 | Toolbox for maintenance tasks | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0125 | Prompt to save unsaved query windows | sqlserver | M4 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0126 | Auto recovery of files | generic | M2 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0127 | Multiple connections per window or one per window | generic | M2 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| UIUX-0128 | Open Quickly | generic | M1 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| UIUX-0129 | Themes and interface languages | generic | M1 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| UIUX-0130 | Rebindable shortcuts | generic | M1 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| UIUX-0131 | Per-connection icon, emoji, image and accent color | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0132 | Numbered quick connection switching | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0133 | Advanced tab management | generic | M1 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0134 | Split view | generic | M2 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0135 | Follow system theme | generic | M1 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0136 | Real-time log viewer | generic | M1 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0137 | Relocatable config storage and session restore | generic | M1 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| UIUX-0138 | Self-configuring menus | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| UIUX-0139 | Window tabs per server or user | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| UIUX-0140 | Manage user settings with backup restore | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| UIUX-0141 | Toad Advisor and support bundle | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| UIUX-0142 | Feature parity across engines | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M17 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0143 | Same look and feel on every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M17 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0144 | Same usage on every engine | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M17 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0145 | Nearest equivalent and clear absence | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M17 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0146 | Engine parity matrix and gate | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M17 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| UIUX-0147 | Bring earlier engines up to parity | postgresql, redshift, cockroachdb, mysql, mariadb, tidb, sqlserver, oracle, sqlite, mongodb, redis, snowflake, db2, elasticsearch, cassandra, clickhouse, duckdb, databricks, bigquery, dynamodb, neo4j, hana, teradata, influxdb | M17 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |

## extensibility (76)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| EXTN-0001 | Extension marketplace | generic | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0002 | Extension authoring APIs | generic | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0003 | Keymap extensions | generic | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0004 | Dashboard extensions | generic | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0005 | Extensions | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  | ✔ |  |  |  |
| EXTN-0006 | Jupyter Book extensions | generic | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0007 | Provider events hook | generic | M8 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0008 | Third-party extensions (SQL Prompt, IntelliCode, Plan Explorer, Idera) | sqlserver | — |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| EXTN-0009 | Community theme packages | generic | M8 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXTN-0010 | Plugin system with tabs and sidebar views | generic | M8 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXTN-0011 | Plugin manager | generic | M8 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXTN-0012 | Plugin menu placements and SDK | generic | M8 |  |  | ✔ |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXTN-0013 | Private plugin registries (Business) | generic | M8 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| EXTN-0014 | Plugin marketplace and management | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0015 | Custom plugin repositories | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0016 | Required plugins per project | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0017 | Vim emulation with ideavimrc | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0018 | Scripted extensions directory | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0019 | IDE scripting console | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0020 | External tools | oracle | M5 | ✔ |  |  | ✔ |  |  |  |  |  | ✔ |  |  |  | ✔ |  | ✔ |
| EXTN-0021 | Built-in IDE macros | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0022 | TextMate bundles | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0023 | File and code templates | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0024 | File type associations | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0025 | Docker integration | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0026 | Kubernetes integration | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0027 | Integrated terminal | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0028 | HTTP client | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0029 | Remote file systems browser | generic | M9 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0030 | Kerberos configuration for big data tools | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0031 | Terraform, Vagrant, YAML and Shell script support | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0032 | Shell Script run configuration | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0033 | XSLT run configuration | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0034 | Plugin development | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0035 | Run a database in a Docker container | postgresql | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0036 | API connections for GraphQL, OData and OpenAPI (Premium) | graphql, odata, openapi | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0037 | GraphQL schema explorer and query builder | graphql | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0038 | OpenAPI request builder | openapi | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0039 | OData query explorer | odata | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0040 | API authentication and proxy | graphql, odata, openapi | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0041 | Plugin architecture (drivers, file formats, themes) | generic | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0042 | Plugins usable outside the app | generic | M8 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| EXTN-0043 | Database profiles | generic | M8 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXTN-0044 | Extending database profiles | generic | M8 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXTN-0045 | Creating new database profiles | generic | M8 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| EXTN-0046 | Web API | generic | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXTN-0047 | Plugin system with sandboxed UI and sidecars | generic | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXTN-0048 | Plugin CLI, templates and signed marketplace | generic | M8 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| EXTN-0049 | Python plugins | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0050 | User modules folder | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0051 | Scripting shell | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0052 | GRT object model | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0053 | MForms GUI toolkit | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0054 | Run script file | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0055 | Command-line script execution | generic | M8 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0056 | Diagram scripting functions | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0057 | MySQL Utilities console | mysql | M3 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0058 | REST Data Services integration | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXTN-0059 | Kafka integration | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXTN-0060 | Spatial support | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXTN-0061 | RDF and property graph support | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXTN-0062 | APEX applications | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXTN-0063 | APEXlang applications | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| EXTN-0064 | Plug-In interface | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0065 | Third-party plug-ins | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0066 | Customized syntax highlighting plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0067 | Connection Manager plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0068 | PL/SQL Wrapper interface plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0069 | FTP file interface plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0070 | Dependency viewer plug-in | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0071 | NamedSQL plug-ins | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0072 | FindAll and Sort lines plug-ins | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| EXTN-0073 | SMO and DacFx libraries | sqlserver | M9 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| EXTN-0074 | Signed plugin registry | generic | M8 |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| EXTN-0075 | JSON-RPC plugin drivers in any language | generic | M8 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| EXTN-0076 | UI extensions and theme plugins | generic | M8 |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |

## platform-packaging (63)

| ID | Feature | Engines | MS | **DG** | NAV | MWB | SSMS | DBV | TBS | BKS | DBX | DBG | OSD | TBP | DVIS | ADS | PLSD | HEI | TOAD |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| PLAT-0001 | Deployment wizards | sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| PLAT-0002 | Azure Arc data services | postgresql, sqlserver | M4 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| PLAT-0003 | Cross-platform desktop application | oracle | M5 | ✔ |  | ✔ |  |  | ✔ |  |  |  | ✔ |  |  | ✔ |  |  |  |
| PLAT-0004 | Open source code on GitHub | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| PLAT-0005 | Usage data controls | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| PLAT-0006 | Preview features toggle | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |
| PLAT-0007 | Windows, Linux and macOS builds | generic | M1 |  |  |  |  |  |  | ✔ |  | ✔ |  | ✔ |  |  |  | ✔ |  |
| PLAT-0008 | Windows MSI enterprise deployment | generic | M13 |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| PLAT-0009 | Open-core licensing | generic | — |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |
| PLAT-0010 | Offline operation guidance | generic | M13 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0011 | In-IDE updates and patches | generic | M13 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0012 | Command-line launcher | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0013 | Install plugins from command line | generic | M8 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0014 | Configurable memory heap and boot runtime | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0015 | Invalidate caches and repair IDE | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0016 | Directories for settings, caches, plugins and logs | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0017 | Troubleshooting materials collection | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0018 | Connection issue reporting | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0019 | Usage statistics opt-in | generic | M1 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0020 | Bundled JDBC drivers | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0021 | Untrusted projects block database connections | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0022 | Interactive onboarding tour | generic | M13 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0023 | Toolbox and jetbrains URL handling service | generic | M2 | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0024 | Cloud storage browser for S3, GCS and Azure Blob (Ultimate) | generic | M9 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0025 | Command-line control of a running instance | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0026 | Ad-hoc connection definition from command line | generic | M2 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0027 | Workspace, language and JVM options at launch | generic | M1 |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0028 | Cross-platform installers and packages | generic | M1 |  |  |  |  | ✔ |  |  |  |  |  |  | ✔ |  |  |  |  |
| PLAT-0029 | Self-hosted web app (Docker, NPM, AWS, Azure) | generic | — |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| PLAT-0030 | Browser-only Lite edition | duckdb, sqlite | M10 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| PLAT-0031 | Shareable setup links and published read-only views (Lite) | duckdb, sqlite | M10 |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |
| PLAT-0032 | JVM options and memory | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| PLAT-0033 | Automatic updates and beta channel | generic | M13 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| PLAT-0034 | Free and Pro editions with license | generic | — |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| PLAT-0035 | GUI command-line arguments | generic | M1 |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| PLAT-0036 | Telemetry opt-out | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  | ✔ |  |  |  |  |
| PLAT-0037 | Desktop packages | generic | M1 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| PLAT-0038 | Docker self-hosting and web version | generic | — |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| PLAT-0039 | Built-in auto-update | generic | M13 |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |
| PLAT-0040 | Command-line connection switches | generic | M2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| PLAT-0041 | Portable mode | generic | M1 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| PLAT-0042 | Update check | generic | M13 |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |
| PLAT-0043 | Community and commercial editions | generic | — |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0044 | Enterprise-only features | mysql | — |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0045 | Settings and log files location | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0046 | Command-line launch options | generic | M1 |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0047 | Linux distribution as AppImage and Flatpak | generic | M1 |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0048 | VS Code extension | oracle | M5 |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |  |
| PLAT-0049 | No server-side install, Oracle Net only | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| PLAT-0050 | Policy file and user preferences | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |
| PLAT-0051 | Visual Studio Installer based setup | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0052 | Command-line and offline installation | generic | M13 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0053 | Side-by-side versions | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0054 | Release channels | generic | M13 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0055 | In-product updates | generic | M13 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0056 | 64-bit and Arm64 support | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0057 | Windows-only desktop app | generic | M1 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0058 | Local help content | generic | M13 |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |  |  |
| PLAT-0059 | iPhone and iPad app | generic | — |  |  |  |  |  |  |  |  |  |  | ✔ |  |  |  |  |  |
| PLAT-0060 | Self-hosted web mode | generic | — |  |  |  |  |  | ✔ |  |  |  |  |  |  |  |  |  |  |
| PLAT-0061 | Windows installer with command-line restrictions | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| PLAT-0062 | Toad for Oracle on Mac | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
| PLAT-0063 | Subscription licensing and auto update | oracle | M5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | ✔ |
