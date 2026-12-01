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
| Tmds.DBus.Protocol | 0.95.2 | MIT | Linux Secret Service (keychain) |
| Npgsql | 11.0.0 | PostgreSQL | PostgreSQL driver |
| xunit.v3 | 4.0.3 | Apache-2.0 | tests |
| Shouldly | 4.3.0 | BSD-3-Clause | test assertions |
| Verify.Avalonia | 1.4.1 | MIT | snapshot and screenshot tests |
