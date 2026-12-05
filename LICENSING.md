# Licensing

Copyright (C) 2026 Diego Stammer and DUDE contributors.

DUDE is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. The full licence text is in [`LICENSE`](LICENSE).

DUDE is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.

## Additional permission under GNU GPL version 3 section 7

If you modify this Program, or any covered work, by linking or combining it with a database client library or a database tooling library (or a modified version of such a library) that is distributed by the vendor of a database management system for the purpose of connecting to that system, or of managing, building, comparing or deploying databases of that system, containing parts covered by the terms of that library's licence, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of that library.

### How DUDE uses this permission

- DUDE does **not** bundle proprietary database client or tooling libraries. The client libraries for Oracle, IBM Db2, Teradata and SAP HANA, and Microsoft's SQL Server tooling libraries (DacFx, used for SQL database projects, DACPAC/BACPAC files and schema comparison, with the packages it loads), are downloaded on first use, after the user accepts the vendor's licence.
- Everything that ships inside DUDE's installers is under licences compatible with the GPL; see [`docs/dependencies.md`](docs/dependencies.md).

Adopted by the copyright holder on 2026-12-01; widened from client libraries to vendors' database tooling libraries on 2026-12-05.
