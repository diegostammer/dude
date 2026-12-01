# Research notes (M0)

The inventories were researched on 2026-12-01 from each vendor's public documentation, release notes and READMEs. Feature text is written in our own words, and every entry links the page it came from. No product source code was read.

| Tool | Entries | Main sources | Known gaps |
|---|---|---|---|
| DataGrip | 740 | Full help table of contents (545 pages), inspection reference, What's New 2024.1–2026.3 | Non-SQL inspections (HTML/JSON/XML…) summarised; generic IDE tools (Docker, Kubernetes, HTTP client) summarised |
| SSMS | 454 | learn.microsoft.com SSMS/SQL docs | A few how-to pages returned 404; the Results-to-Grid options page cites the 2014 archive |
| DBeaver | 343 | dbeaver.com docs, GitHub wiki | Formatter profile options are not documented officially |
| Navicat Premium | 289 | Navicat 18 online manual, feature pages | help.navicat.com blocked automated access (403) |
| MySQL Workbench | 281 | dev.mysql.com Workbench manual | The manual does not list features per edition |
| DbVisualizer | 258 | dbvis.com docs 26.3 | — |
| TOAD | 209 | Toad for Oracle 2025 R3 guide, 12.8 user guide, release notes 14.2–2026 R1; Toad Data Point release notes | Quest's online help blocks automated access, so coverage is thinner. Toad for SQL Server is not covered. Five entries rest on community forum threads |
| Azure Data Studio | 194 | learn.microsoft.com (previous-versions) | The product was retired in 2026 |
| Oracle SQL Developer | 181 | SQL Developer 24.x guide, Data Modeler guide, VS Code extension docs; unit testing from the 19.4 guide | — |
| PL/SQL Developer | 157 | Allround Automations product pages and user guide | — |
| DBX | 152 | t8y2/dbx README, docs and releases | Some entries cite the releases index |
| DbGate | 146 | dbgate.org docs, GitHub README | Some entries cite the news index |
| Tabularis | 130 | TabularisDB/tabularis README, wiki | 6 wiki pages not read (split view, saved queries, stored routines, triggers, view management, task manager) |
| Beekeeper Studio | 98 | docs.beekeeperstudio.io | — |
| TablePro | 98 | TableProApp/TablePro, tablepro.app docs | — |
| HeidiSQL | 80 | heidisql.com help and screenshots | The official docs are thin |

**Follow-up:** before each milestone starts, the gaps for the tools that matter most to it get re-checked: Toad and Tabularis for M5, the Toad for SQL Server equivalents for M4. New findings are appended to the research files, and the catalog is rebuilt; IDs stay stable.
