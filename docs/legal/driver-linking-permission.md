# Additional permission (GPL-3.0 section 7) — ADOPTED

**Status:** adopted by the copyright holder on 2026-12-01. The binding text is in [`LICENSING.md`](../../LICENSING.md). This page keeps the rationale. It is not legal advice.

## Why

Some database vendors ship their client libraries only under proprietary licences: Oracle, IBM Db2, Teradata and SAP HANA. Combining a GPL-3.0 program with such a library and distributing the result can conflict with the GPL. Many GPL database tools handle this with an additional permission, which GPL-3.0 section 7 allows.

## Draft text

> Additional permission under GNU GPL version 3 section 7
>
> If you modify this Program, or any covered work, by linking or combining it with a database client library (or a modified version of that library) that is distributed by the vendor of a database management system for the purpose of connecting to that system, containing parts covered by the terms of that library's licence, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of that library.

## Distribution approach

Even with the permission, DUDE does not bundle proprietary client libraries. They are downloaded on first use, after the user accepts the vendor's licence.
