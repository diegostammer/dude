# Third-party dependency licence audit

Policy: the shipped application uses only **MIT, Apache-2.0, BSD or PostgreSQL**-licensed packages. All of these are compatible with GPL-3.0. Proprietary database client and tooling libraries (Oracle, Db2, Teradata, SAP HANA clients; Microsoft's DacFx for SQL Server) are never bundled: they are downloaded on first use, after the user accepts the vendor's licence (see [LICENSING.md](../LICENSING.md)). Commercial add-ons, such as Avalonia Accelerate's TreeDataGrid, are not used.

The audit below was checked against nuget.org on 2026-12-01. It is re-run automatically by the licence gate from M1 onwards.

| Package | Version | Licence | Use |
|---|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent | 12.2.1 | MIT | UI framework |
| Avalonia.Controls.DataGrid | 12.1.2 | MIT | result and data grids |
| Avalonia.Headless.XUnit | 12.2.1 | MIT | headless UI tests and screenshots |
| Avalonia.AvaloniaEdit, AvaloniaEdit.TextMate | 12.0.0 | MIT | SQL editor |
| Dock.Avalonia | 12.2.0 | MIT | docking layout |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM |
| Microsoft.Msagl | 1.1.6 | MIT | ER/graph layout |
| LiveChartsCore.SkiaSharpView.Avalonia | 2.2.0 | MIT | charts |
| ScottPlot.Avalonia | 5.1.59 | MIT | charts (profiling/monitoring) |
| Velopack | 1.2.161 | MIT | installers and auto-update |
| SSH.NET | 2026.0.1 | MIT | SSH tunnels |
| Microsoft.Data.Sqlite | 10.0.15 | MIT | query history and audit log |
| DocumentFormat.OpenXml | 3.5.1 | MIT | XLSX export and import |
| Tmds.DBus.Protocol | 0.95.2 | MIT | Linux Secret Service (keychain) |
| Npgsql | 11.0.0 | PostgreSQL | PostgreSQL driver |
| MySqlConnector | 3.0.0 | MIT | MySQL and MariaDB driver |
| Microsoft.Data.SqlClient | 8.0.0 | MIT | SQL Server and Azure SQL driver |
| Microsoft.Data.SqlClient.Extensions.Azure | 8.0.0 | MIT | Microsoft Entra ID sign-in for the SQL Server driver |
| Microsoft.Bcl.Cryptography | 10.0.16 | MIT | referenced directly to replace the 10.0.15 that SqlClient 8.0.0 brings (GHSA-jhxf-6qff-p2jg) |
| Azure.Identity | 1.13.2 | MIT | Azure credential chain for cloud IAM tokens (PostgreSQL and MySQL on Azure) |
| Microsoft.Identity.Client (MSAL) | 4.67.2 | MIT | linked Microsoft accounts: browser and device-code sign-in, token cache in the secret store, sovereign and custom clouds |
| xunit.v3 | 4.0.3 | Apache-2.0 | tests |
| Shouldly | 4.3.0 | BSD-3-Clause | test assertions |
| Testcontainers.PostgreSql | 4.17.0 | MIT | database and SSH containers for integration tests (tests only) |
| Testcontainers | 4.17.0 | MIT | generic containers (MySQL, MariaDB and SQL Server) for integration tests (tests only) |
| php:8-apache (Docker image) | 8.x | PHP License 3.01 (PHP), Apache-2.0 (httpd) | the web server that runs DUDE's own HTTP tunnel script in the tunnel tests (tests only; neither is shipped) |
| Microsoft.ICU.ICU4C.Runtime | 72.1.0.3 | Unicode-3.0 (Unicode, Inc. licence, permissive) | app-local ICU for the SQL Server driver tests, which SqlClient needs on hosts in invariant-globalization mode (tests only) |
| Verify.Avalonia | 1.4.1 | MIT | snapshot and screenshot tests |
| Dock.Avalonia.Themes.Fluent, Dock.Model.Mvvm | 12.2.0 | MIT | docking theme and model |
| Avalonia.Fonts.Inter | 12.2.1 | MIT (Inter font: SIL OFL 1.1) | interface font |
| Avalonia.Skia | 12.2.1 | MIT | rendering in headless UI tests |
| Microsoft.Extensions.DependencyInjection / Logging | 10.0.15 | MIT | services and logging |
| System.Security.Cryptography.ProtectedData | 10.0.15 | MIT | Windows DPAPI for the vault key |
| System.Management | 10.0.15 | MIT | WMI on Windows: the service state of registered SQL Servers |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | MIT | master-password key derivation |
| Microsoft.Testing.Extensions.CodeCoverage, TrxReport | 18.12.0, 2.5.0 | MIT | coverage and test reports |
| dotnet-reportgenerator-globaltool | 5.5.11 | Apache-2.0 | coverage reports (build tool) |
| Microsoft.Data.SqlClient | 8.0.0 | MIT | SQL Server connections of the SQL Server tools (projects, compare, data-tier tasks) |
| Microsoft.SqlServer.TransactSql.ScriptDom | 180.154.0 | MIT | T-SQL parsing: project table files, problem locations, upgrade assessment, models read from T-SQL scripts |
| Microsoft.ICU.ICU4C.Runtime | 72.1.0.3 | Unicode/ICU (permissive) | app-local ICU for the SQL Server tests on machines with invariant globalization (tests only) |

## Downloaded on first use (Microsoft licence, not shipped)

DacFx is not open source; DUDE uses it under the additional permission for vendors' database tooling libraries in
[`LICENSING.md`](../LICENSING.md). DUDE compiles against it (`ExcludeAssets="runtime"`, so the build output does not contain it) and
`src/Dude.Tools/SqlServer/DacFxLibrary.cs` downloads it from nuget.org the first time a SQL project, schema comparison or
data-tier task needs it, after the user accepts Microsoft's licence. Every package is pinned to a version and checked
against its SHA-512 before it is loaded. The test projects reference DacFx directly.

DacFx can send usage data (Application Insights) when its host turns that on. DUDE never does: `DacFxLibrary.Activate`
also switches it off and sets `DACFX_TELEMETRY_OPTOUT`, and DacFx's telemetry library, Microsoft.ApplicationInsights, is
neither downloaded nor in the test projects' output (DacFx does not load it while its telemetry is off).

| Package | Version | Licence | Use |
|---|---|---|---|
| Microsoft.SqlServer.DacFx | 170.6.60 | Microsoft (proprietary; [licence](https://www.nuget.org/packages/Microsoft.SqlServer.DacFx/170.6.60/License)) | building .sqlproj projects to .dacpac, schema compare, DACPAC/BACPAC extract, deploy, export, import, registration |
| Microsoft.SqlServer.Types | 170.1000.7 | Microsoft (proprietary) | spatial and hierarchy types DacFx loads |
| Microsoft.Build, Microsoft.Build.Framework, Microsoft.Build.Utilities.Core | 15.9.20 | MIT | DacFx's dependencies, downloaded with it |
| Azure.Core, Azure.Storage.Blobs, Azure.Storage.Common | as pinned in DacFxLibrary.cs | MIT | DacFx's dependencies, downloaded with it |
| Microsoft.SqlServer.Dacpacs.Master / Msdb / Azure.Master | as pinned in SqlPlatform.cs | Microsoft (proprietary) | system database references of SQL projects, downloaded when such a reference is added |

## Considered and not used

| Package | Why not |
|---|---|
| Svg.Skia (MIT) | depends on Svg.Custom, which is MS-PL (outside the policy above). SVG cell previews use a small in-house renderer instead (`src/Dude.App/Controls/SvgImage.cs`: shapes, groups, transforms, plain colours). |

| OmniSharp.Extensions.LanguageClient / DebugAdapter.Client (MIT) | checked for the PowerShell editor's LSP and DAP clients: licence fits, but they pull in a large dependency tree (Reactive Extensions, MediatR, DryIoc, Newtonsoft.Json…) for the few requests DUDE sends. |
| StreamJsonRpc (MIT) with Microsoft.VisualStudio.LanguageServer.Protocol | checked too: StreamJsonRpc brings its own dependencies (MessagePack, Nerdbank.Streams…), the protocol types are made for Visual Studio, and neither covers DAP. DUDE has its own small JSON-RPC client over stdio (`src/Dude.Core/Scripting`: Content-Length framing, LSP and DAP requests with System.Text.Json). |

## External tools (not bundled)

DUDE starts these when the user has them; it does not ship them. The tests download them (`scripts/fetch-powershell.sh`).

| Tool | Version tested | Licence | Use |
|---|---|---|---|
| PowerShell 7 (`pwsh`) | 7.7.0 | MIT | running scripts in the terminal; host of PowerShell Editor Services |
| PowerShell Editor Services | 4.7.0 (with PSReadLine 2.4.5, BSD-2-Clause, and PSScriptAnalyzer 1.25.0, MIT) | MIT | completion, hover help, problems (LSP) and debugging (DAP) in the PowerShell editor |

## Bundled assets

| Asset | Version | Licence | Use |
|---|---|---|---|
| Lucide icons ([third_party/lucide](../third_party/lucide/LICENSE)) | 1.86.0 | ISC (Feather-derived icons: MIT) | line icons, imported by `scripts/icons/import_lucide.py` |
| English word list ([third_party/scowl](../third_party/scowl/LICENSE)) | ESDB (SCOWL) size 50, revision f7f278c | permissive (Kevin Atkinson's notice; sources public domain) | spell checking in the SQL editor, imported by `scripts/spelling/import_scowl.py` |
| Noto Sans Devanagari, Bengali, Tamil, Telugu, Arabic, Georgian, Armenian ([third_party/noto](../third_party/noto/OFL.txt)) | notofonts.github.io @ 4272183 | SIL OFL 1.1 | fallback fonts for scripts many systems lack, imported by `scripts/fonts/import_noto.py` |
| Natural Earth 1:110m land ([third_party/naturalearth](../third_party/naturalearth/README.md)) | 5.x (ne_110m_land) | public domain | the offline vector map under spatial values (outer rings, 0.1° precision) |

## Build-time packaging tools (not shipped)

| Tool | Version | Licence | Use |
|---|---|---|---|
| nfpm | 2.49.0 (checksum-verified) | MIT | .deb, .rpm and Arch packages |
| appimagetool | continuous | MIT | AppImage |
| Velopack `vpk` | 1.2.161 | MIT | Windows installer |
