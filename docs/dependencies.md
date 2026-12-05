# Third-party dependency licence audit

Policy: the shipped application uses only **MIT, Apache-2.0, BSD or PostgreSQL**-licensed packages. All of these are compatible with GPL-3.0. Proprietary database client libraries (Oracle, Db2, Teradata, SAP HANA) are never bundled: they are downloaded on first use, after the user accepts the vendor's licence (see [LICENSING.md](../LICENSING.md)). Commercial add-ons, such as Avalonia Accelerate's TreeDataGrid, are not used.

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
| xunit.v3 | 4.0.3 | Apache-2.0 | tests |
| Shouldly | 4.3.0 | BSD-3-Clause | test assertions |
| Testcontainers.PostgreSql | 4.17.0 | MIT | database and SSH containers for integration tests (tests only) |
| Testcontainers | 4.17.0 | MIT | generic containers (MySQL, MariaDB and SQL Server) for integration tests (tests only) |
| Microsoft.ICU.ICU4C.Runtime | 72.1.0.3 | Unicode-3.0 (Unicode, Inc. licence, permissive) | app-local ICU for the SQL Server driver tests, which SqlClient needs on hosts in invariant-globalization mode (tests only) |
| Verify.Avalonia | 1.4.1 | MIT | snapshot and screenshot tests |
| Dock.Avalonia.Themes.Fluent, Dock.Model.Mvvm | 12.2.0 | MIT | docking theme and model |
| Avalonia.Fonts.Inter | 12.2.1 | MIT (Inter font: SIL OFL 1.1) | interface font |
| Avalonia.Skia | 12.2.1 | MIT | rendering in headless UI tests |
| Microsoft.Extensions.DependencyInjection / Logging | 10.0.15 | MIT | services and logging |
| System.Security.Cryptography.ProtectedData | 10.0.15 | MIT | Windows DPAPI for the vault key |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | MIT | master-password key derivation |
| Microsoft.Testing.Extensions.CodeCoverage, TrxReport | 18.12.0, 2.5.0 | MIT | coverage and test reports |
| dotnet-reportgenerator-globaltool | 5.5.11 | Apache-2.0 | coverage reports (build tool) |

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

## Build-time packaging tools (not shipped)

| Tool | Version | Licence | Use |
|---|---|---|---|
| nfpm | 2.49.0 (checksum-verified) | MIT | .deb, .rpm and Arch packages |
| appimagetool | continuous | MIT | AppImage |
| Velopack `vpk` | 1.2.161 | MIT | Windows installer |
