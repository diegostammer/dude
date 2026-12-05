# Additional permission (GPL-3.0 section 7) — ADOPTED

**Status:** adopted by the copyright holder on 2026-12-01; widened to vendors' database tooling libraries on 2026-12-05. The binding text is in [`LICENSING.md`](../../LICENSING.md). This page keeps the rationale. It is not legal advice.

## Why

Some database vendors ship their client libraries only under proprietary licences: Oracle, IBM Db2, Teradata and SAP HANA. Combining a GPL-3.0 program with such a library and distributing the result can conflict with the GPL. Many GPL database tools handle this with an additional permission, which GPL-3.0 section 7 allows.

Some vendors also ship their database tooling only under proprietary licences. Microsoft's Data-Tier Application Framework (DacFx) builds SQL database projects into DACPAC files, extracts, deploys, imports and exports DACPAC/BACPAC files and compares SQL Server schemas; its purpose is managing and deploying databases rather than connecting, so the first wording (client libraries "for the purpose of connecting to that system") did not clearly cover it. On 2026-12-05 the copyright holder widened the permission to vendors' database tooling libraries.

## Text

> Additional permission under GNU GPL version 3 section 7
>
> If you modify this Program, or any covered work, by linking or combining it with a database client library or a database tooling library (or a modified version of such a library) that is distributed by the vendor of a database management system for the purpose of connecting to that system, or of managing, building, comparing or deploying databases of that system, containing parts covered by the terms of that library's licence, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of that library.

## Distribution approach

Even with the permission, DUDE does not bundle proprietary client or tooling libraries (vendors' redistribution terms, such as Microsoft's for DacFx, add obligations DUDE does not take on). They are downloaded on first use, after the user accepts the vendor's licence.
