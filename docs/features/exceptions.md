# Exception candidates

Features that depend on a vendor's own cloud service, server product, licensing system or runtime (for example the JVM). Every decision below was approved by the owner on 2026-12-01; nothing is dropped silently.

- **implement**: false positive, or doable with public APIs/SQL. Becomes a normal feature.
- **equivalent**: a DUDE-native design gives the same outcome.
- **plugin-post-1.0**: needs a separate vendor server product. Optional plugin after 1.0.
- **out-of-scope**: contradicts an owner decision, or the product no longer exists.

Totals: equivalent 32, implement 54, out-of-scope 15, plugin-post-1.0 12, undecided 8

| ID | Feature | Tools | Proposed | Reason | Decision |
|---|---|---|---|---|---|
| CONN-0016 | Power BI datamart connectivity | Azure Data Studio | implement | Power BI datamarts expose a TDS SQL endpoint; covered by the SQL Server driver (M4). | approved |
| CONN-0021 | Connect to Azure Cosmos DB for MongoDB | Azure Data Studio | implement | Cosmos DB for MongoDB speaks the MongoDB wire protocol; covered by the MongoDB driver (M10). | approved |
| CONN-0022 | Connect to Azure Data Explorer | Azure Data Studio | plugin-post-1.0 | Azure Data Explorer (Kusto/KQL) is a separate engine; Kusto plugin with KQL editor and notebooks. | approved |
| CONN-0023 | Connect to Log Analytics workspaces | Azure Data Studio | plugin-post-1.0 | Log Analytics is an Azure Monitor service queried with KQL; part of the Kusto plugin. | approved |
| CONN-0053 | Data source templates stored in the user account | DataGrip | equivalent | Templates live in the DUDE workspace and sync through Git/WebDAV instead of a vendor account. | approved |
| CONN-0067 | Driver VM options, environment variables and working directory | DataGrip | equivalent | No JVM: per-driver environment variables, working directory and process options for out-of-process drivers. | approved |
| CONN-0096 | Oracle OCI (thick) driver mode | DataGrip | implement | False positive (OCI = Oracle Call Interface). Thick mode via Oracle Instant Client is the legacy path (M5). | approved |
| CONN-0097 | Oracle Cloud wallet connections | DataGrip, Oracle SQL Developer | implement | Oracle Cloud wallets (mTLS) are supported by ODP.NET managed (M5). | approved |
| CONN-0178 | JVM-wide truststore | DbVisualizer | equivalent | No JVM: app-wide custom CA/truststore setting plus per-connection CA. | approved |
| CONN-0198 | Managed JRE per driver | DBX | out-of-scope | Owner decision 2026-12-07: a managed Java runtime per JDBC driver; .NET drivers need no separate runtime. | approved |
| CONN-0204 | PHP HTTP tunnel | DBX | implement | Owner decision 2026-12-07: DUDE ships its own HTTP tunnel script (token, host allow-list) and connects through it (M4). | approved |
| CONN-0215 | Selectable client library | HeidiSQL | equivalent | Owner decision 2026-12-07: one managed client library (MySqlConnector) for MySQL and MariaDB with every protocol option exposed; no native libmysql/libmariadb choice (M3). | approved |
| CONN-0229 | LDAP user/password authentication | MySQL Workbench | implement | LDAP simple authentication is a MySQL Enterprise server plugin: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| CONN-0230 | LDAP SASL Kerberos authentication | MySQL Workbench | implement | LDAP SASL/GSSAPI authentication is a MySQL Enterprise server plugin: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| CONN-0231 | Native Kerberos authentication | MySQL Workbench | implement | Native Kerberos authentication (authentication_kerberos) is a MySQL Enterprise server plugin: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| CONN-0248 | HTTP tunnel via uploaded server script | Navicat Premium | implement | Owner decision 2026-12-07: the HTTP tunnel script also supports base64-encoded queries, HTTP authentication and proxy settings (M4). | approved |
| CONN-0250 | Oracle Basic and TNS connection types | Navicat Premium | implement | False positive: Basic/TNS connection types (M5). | approved |
| CONN-0269 | Connections with OCI, Entra ID and Kerberos | Oracle SQL Developer | implement | False positive: OCI IAM, Entra ID and Kerberos auth are client-side features (M5/M4). | approved |
| CONN-0286 | Browse Azure resources by subscription | SSMS | implement | Azure Resource Manager APIs are public; browse servers by subscription after Entra sign-in (M4). | approved |
| CONN-0287 | Browse Microsoft Fabric workspaces | SSMS | implement | Fabric REST APIs are public; browse workspaces and SQL endpoints (M4). | approved |
| CONN-0298 | Multiple Azure and GitHub accounts | SSMS | implement | Accounts manager for several Entra/GitHub identities (M4). | approved |
| CONN-0299 | Azure tenant selection | SSMS | implement | Tenant selection during Entra sign-in (M4). | approved |
| CONN-0300 | Connect to Analysis Services instances | SSMS | plugin-post-1.0 | Needs SQL Server Analysis Services; SSAS plugin (ADOMD/XMLA). | approved |
| CONN-0301 | Connect to Integration Services | SSMS | implement | Integration Services catalog (SSISDB) is managed with T-SQL procedures in SQL Server (M4). | approved |
| CONN-0302 | Connect to Reporting Services | SSMS | plugin-post-1.0 | Needs SQL Server Reporting Services; SSRS plugin over its REST API. | approved |
| CONN-0303 | Connect to Azure SQL, Managed Instance, Synapse and Fabric | SSMS | implement | Azure SQL, Managed Instance, Synapse and Fabric SQL are TDS endpoints (M4). | approved |
| CONN-0310 | Open in Fabric portal or Database Hub | SSMS | implement | Open the matching portal URL in the browser (M4). | approved |
| CONN-0311 | Create and delete Fabric SQL databases | SSMS | implement | Fabric REST API create/delete of SQL databases (M4). | approved |
| CONN-0312 | Connect to Azure Storage | SSMS | implement | Azure Storage SDK is public; needed for backup-to-URL and bacpac (M4). | approved |
| EXPL-0009 | Azure resource view | Azure Data Studio | implement | Same as Azure resource browsing (M4). | approved |
| EXPL-0037 | JDBC-metadata introspector fallback | DataGrip | implement | Owner decision 2026-12-07: when the catalogue-based introspection fails, fall back to the driver's standard schema metadata (ADO.NET GetSchema), built with the generic ADO.NET and ODBC adapters (M8). | approved |
| EDIT-0013 | KQL editor | Azure Data Studio | plugin-post-1.0 | KQL editor ships with the Kusto plugin. | approved |
| EDIT-0128 | CodeMirror SQL editor with themes | DBX | equivalent | Owner decision 2026-12-07: DUDE's native SQL editor provides what the CodeMirror editor offers (dialect highlighting, hover details, editor themes); each capability has its own catalogue item and test (M6). | approved |
| EDIT-0196 | Editors for MDX, DMX, XMLA and DAX | SSMS | plugin-post-1.0 | MDX/DMX/XMLA/DAX editors ship with the SSAS plugin. | approved |
| EDIT-0213 | Compress blank lines | SSMS | out-of-scope | Owner decision 2026-12-05: the editor component gives every line the same height, so blank lines cannot be drawn shorter. | approved |
| EDIT-0243 | Monaco SQL editor | Tabularis | equivalent | Owner decision 2026-12-07: DUDE's native SQL editor provides what the Monaco editor offers (highlighting, multi-cursor, occurrence selection, line duplication, minimap, whitespace markers, font zoom); each capability has its own catalogue item and test (M6). | approved |
| EXEC-0165 | Toad/Quest Script Runner | TOAD | implement | False positive: script runner for SQL*Plus-style scripts (M5). | approved |
| EXEC-0166 | Spool SQL | TOAD | implement | False positive: SPOOL output to file (M5). | approved |
| GRID-0107 | Custom map tile layers | DBeaver | implement | Owner decision 2026-12-07: user-configured map tile layers; DUDE ships no default tile service and keeps its offline vector map (M4). | approved |
| IOEX-0044 | Import and Export Wizard | MySQL Workbench, SSMS, DbGate, Oracle SQL Developer, DbVisualizer, TOAD | implement | False positive: generic import/export wizard (M2); 'save as SSIS package' is the only part tied to SSIS and becomes 'save as DUDE job'. | approved |
| IOEX-0086 | Export data-tier application | SSMS | implement | bacpac/dacpac via DacFx (MIT) (M4). | approved |
| CMPR-0039 | Schema compare via Liquibase (Enterprise/Ultimate) | DBeaver | equivalent | Owner decision 2026-12-07: DUDE's own schema compare and sync covers comparing schemas, databases or objects by type and showing the DDL that syncs them (M7). | approved |
| XFER-0001 | Migration to Azure assessment | SSMS, Azure Data Studio | equivalent | Microsoft's assessment rules are proprietary; DUDE ships its own compatibility checks for Azure SQL targets. | approved |
| XFER-0036 | HeatWave Migration Assistant | MySQL Workbench | plugin-post-1.0 | Requires an Oracle Cloud (OCI) account and HeatWave service. | approved |
| XFER-0051 | Managed Instance link wizard | SSMS | implement | Managed Instance link uses T-SQL plus public Azure APIs (M4). | approved |
| BKUP-0004 | Backup to URL | SSMS, Azure Data Studio | implement | BACKUP/RESTORE ... TO URL is T-SQL; needs the Azure Storage connection (M4). | approved |
| BKUP-0030 | Enterprise Backup profiles | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| BKUP-0031 | Partial backups and transportable tablespaces | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| BKUP-0032 | Backup compression and redo-only incrementals | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| BKUP-0033 | Backup to image file | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| BKUP-0034 | Backup recovery wizard | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| BKUP-0035 | Backup history and logs | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| BKUP-0036 | Encrypted table backup password | MySQL Workbench | implement | MySQL Enterprise Backup: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| ADMN-0001 | Admin pack | Azure Data Studio | equivalent | Owner decision 2026-12-05: the Admin Pack is an extension bundle; DUDE has its parts built in (Agent, Profiler, import, DACPAC, schema compare) (M4). | approved |
| ADMN-0006 | Big Data Cluster management | Azure Data Studio | out-of-scope | SQL Server Big Data Clusters were retired by Microsoft. | approved |
| ADMN-0029 | Web administration interface (Team Premium) | DbGate | out-of-scope | Owner decision 2026-12-07: a web administration page of a hosted team server; DUDE is desktop-only. | approved |
| ADMN-0030 | Multiple sign-in methods (Team Premium) | DbGate | out-of-scope | Owner decision 2026-12-07: sign-in methods of a hosted team server; DUDE is desktop-only. | approved |
| ADMN-0031 | Fine-grained database and table permissions (Team Premium) | DbGate | out-of-scope | Owner decision 2026-12-07: per-user permissions of a hosted team server; DUDE is desktop-only. | approved |
| ADMN-0032 | Environment-variable configuration for web deployments | DbGate | out-of-scope | Owner decision 2026-12-07: environment-variable configuration of a web deployment; DUDE is desktop-only. | approved |
| ADMN-0045 | Web login with captcha and lockout | DBX | out-of-scope | Owner decision 2026-12-07: web login with captcha and lockout of a Docker deployment; DUDE is desktop-only. | approved |
| ADMN-0067 | Audit Inspector | MySQL Workbench | implement | Audit Inspector reads MySQL Enterprise Audit logs: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| ADMN-0068 | Enterprise Firewall management | MySQL Workbench | implement | MySQL Enterprise Firewall: built and tested against a locally built MySQL Enterprise test image, never published; owner decision 2026-12-05 (M3). | approved |
| ADMN-0140 | SSIS catalog management | SSMS | implement | SSISDB catalog folders, projects, environments and executions via T-SQL (M4). | approved |
| ADMN-0141 | Analysis Services administration | SSMS | plugin-post-1.0 | Needs SQL Server Analysis Services; SSAS plugin. | approved |
| ADMN-0142 | Reporting Services administration | SSMS | plugin-post-1.0 | Needs SQL Server Reporting Services; SSRS plugin. | approved |
| MONI-0120 | Query Insights (Pro) | TablePro | implement | Owner decision 2026-12-07: Query Insights from the local query history: slow, failing and most-run queries grouped by shape and compared across periods (M9). | approved |
| DBUG-0041 | SQL Server Profiler | SSMS | implement | False positive: SQL Trace/XEvent-based profiler against the engine (M4). | approved |
| AUTO-0054 | SSIS and SSAS job steps | SSMS | implement | Agent job step types are configured through msdb procedures (M4). | approved |
| AI-0001 | AI Code with GitHub Copilot | Azure Data Studio, TOAD | equivalent | DUDE AI assistant with user-chosen providers (Claude, OpenAI-compatible, Ollama, and GitHub Models where the API allows). | approved |
| AI-0024 | Coding agents inside the IDE | DataGrip | implement | Agent mode inside DUDE through MCP/agent protocols (M9). | approved |
| AI-0041 | Multiple AI providers and profiles | Navicat Premium, DBeaver | implement | False positive: multiple AI providers and profiles (M9). | approved |
| AI-0051 | AI agent tools (PRO) | SSMS, DBeaver, DBX | implement | AI agent tools with per-category consent (M9). | approved |
| AI-0101 | Copilot chat window | SSMS | equivalent | DUDE AI chat window (M9). | approved |
| AI-0102 | Inline chat in editor | SSMS | equivalent | DUDE inline AI chat in the editor (M9). | approved |
| AI-0103 | Copilot code actions: document, explain, fix, optimize | SSMS, Tabularis | equivalent | DUDE AI code actions: document, explain, fix, optimize (M9). | approved |
| AI-0104 | Copilot code completions | SSMS | equivalent | DUDE AI inline completions (M9). | approved |
| AI-0105 | Next edit suggestions | SSMS | equivalent | DUDE AI next-edit suggestions (M9). | approved |
| AI-0111 | Database instructions via extended properties | SSMS | implement | AI instructions stored as database comments/extended properties (M9). | approved |
| AI-0112 | Copilot execution context user | SSMS | implement | AI runs queries under a configurable lower-privilege login (M9). | approved |
| AI-0115 | Copilot admin controls | SSMS | implement | Admin policy for AI features (enable/disable, allowed providers) (M9). | approved |
| AI-0117 | Ask Copilot in feature search | SSMS | equivalent | Ask AI from the command palette (M9). | approved |
| AI-0118 | Copilot walkthrough | SSMS | equivalent | First-run AI walkthrough (M9). | approved |
| COLB-0004 | Project target platforms | SSMS, Azure Data Studio | implement | SQL database projects with target platform selection (M4/M7). | approved |
| COLB-0023 | GitHub integration | DataGrip | implement | GitHub/GitLab integration through public APIs (M6). | approved |
| COLB-0046 | Navicat Cloud sync | Navicat Premium, DBX | equivalent | Workspace sync through Git, WebDAV or GitHub Gist instead of a vendor cloud; secrets never synced. | approved |
| COLB-0047 | Share snippets to team projects | Navicat Premium | equivalent | Shared snippets through a team Git repository. | approved |
| COLB-0048 | On-Prem Server | Navicat Premium | equivalent | Team sharing through a shared Git repository; no DUDE server product. | approved |
| COLB-0071 | iCloud sync (Pro) | TablePro | equivalent | Same workspace sync (Git/WebDAV/Gist); iCloud Drive folders also work as a sync folder. | approved |
| COLB-0075 | Handoff between Apple devices (Pro) | TablePro | out-of-scope | Apple Handoff between Apple devices; DUDE is desktop-only and cross-platform. | approved |
| COLB-0081 | Publish to Toad Intelligence Central | TOAD | equivalent | Publish to a shared Git repository / file share. | approved |
| NOSQ-0007 | Kqlmagic in Python notebooks | Azure Data Studio | plugin-post-1.0 | Part of the Kusto plugin. | approved |
| NOSQ-0008 | Kusto kernel notebooks | Azure Data Studio | plugin-post-1.0 | Part of the Kusto plugin. | approved |
| NOSQ-0009 | Log Analytics kernel notebooks | Azure Data Studio | plugin-post-1.0 | Part of the Kusto plugin. | approved |
| NOSQ-0027 | Spark kernels for Big Data Clusters | Azure Data Studio | out-of-scope | SQL Server Big Data Clusters were retired by Microsoft. | approved |
| EXTN-0001 | Extension marketplace | Azure Data Studio | equivalent | DUDE plugin index hosted on GitHub with signed packages (M8). | approved |
| EXTN-0008 | Third-party extensions (SQL Prompt, IntelliCode, Plan Explorer, Idera) | Azure Data Studio | out-of-scope | Owner decision 2026-12-05: third-party commercial extensions (SQL Prompt, IntelliCode, Plan Explorer, Idera) are other vendors' products; DUDE builds its own formatting, completion, plan analysis and monitoring. | approved |
| EXTN-0014 | Plugin marketplace and management | DataGrip | equivalent | DUDE plugin manager with the same index (M8). | approved |
| EXTN-0029 | Remote file systems browser | DataGrip | implement | Remote file browser (SFTP/S3) for scripts and dumps (M9). | approved |
| EXTN-0048 | Plugin CLI, templates and signed marketplace | DBX | equivalent | dotnet new plugin template, signing tool and plugin index (M8). | approved |
| EXTN-0057 | MySQL Utilities console | MySQL Workbench | equivalent | Owner decision 2026-12-07: MySQL Utilities reached end of life; DUDE opens MySQL Shell with the current session instead (M3). | approved |
| EXTN-0058 | REST Data Services integration | Oracle SQL Developer | implement | ORDS is configured through PL/SQL packages in the database (M5). | approved |
| EXTN-0073 | SMO and DacFx libraries | SSMS | equivalent | Owner decision 2026-12-05: SMO and DacFx as script libraries; DUDE's own scripting and automation API covers this (M9). | approved |
| PLAT-0002 | Azure Arc data services | Azure Data Studio | implement | Owner decision 2026-12-05: build Azure Arc data services (M4) (was approved as equivalent on 2026-12-01: connect only); tested against simulated Azure services, live with opt-in credentials. | approved |
| PLAT-0005 | Usage data controls | Azure Data Studio | undecided |  | pending |
| PLAT-0007 | Windows, Linux and macOS builds | Beekeeper Studio, DbGate, TablePro, HeidiSQL | implement | False positive: Windows, Linux and macOS builds (M1). | approved |
| PLAT-0009 | Open-core licensing | Beekeeper Studio | undecided |  | pending |
| PLAT-0014 | Configurable memory heap and boot runtime | DataGrip | equivalent | No JVM: .NET runtime/GC settings at launch. | approved |
| PLAT-0019 | Usage statistics opt-in | DataGrip | undecided |  | pending |
| PLAT-0027 | Workspace, language and JVM options at launch | DBeaver | equivalent | Startup options: workspace path, language, runtime settings. | approved |
| PLAT-0029 | Self-hosted web app (Docker, NPM, AWS, Azure) | DbGate | out-of-scope | Owner decision: DUDE is desktop-only. | approved |
| PLAT-0032 | JVM options and memory | DbVisualizer | equivalent | No JVM: .NET runtime/GC settings at launch. | approved |
| PLAT-0034 | Free and Pro editions with license | DbVisualizer | out-of-scope | DUDE is free software; every feature is included, no editions or licence keys. | approved |
| PLAT-0036 | Telemetry opt-out | SSMS, DbVisualizer | undecided |  | pending |
| PLAT-0038 | Docker self-hosting and web version | DBX | undecided |  | pending |
| PLAT-0043 | Community and commercial editions | MySQL Workbench | undecided |  | pending |
| PLAT-0044 | Enterprise-only features | MySQL Workbench | out-of-scope | DUDE is free software; no enterprise-only features. | approved |
| PLAT-0051 | Visual Studio Installer based setup | SSMS | equivalent | Native installers per OS (Velopack, MSI/NSIS, dmg, deb/rpm/AppImage, AUR). | approved |
| PLAT-0057 | Windows-only desktop app | SSMS | undecided |  | pending |
| PLAT-0059 | iPhone and iPad app | TablePro | out-of-scope | Owner decision: DUDE is desktop-only (no iPhone/iPad app). | approved |
| PLAT-0060 | Self-hosted web mode | Tabularis | undecided |  | pending |
| PLAT-0063 | Subscription licensing and auto update | TOAD | equivalent | Auto-update via Velopack; no subscription licensing. | approved |
