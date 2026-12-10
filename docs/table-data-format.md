# DUDE table data format

Export › DUDE table data writes a table's rows (or a result's) as a `.dudedata` file, and Import reads it back. It is DUDE's own format: unlike CSV, every value keeps its kind, so a table exported and imported again holds the same data. The code is in `src/Dude.Tools/Export/TableDataFile.cs`.

## The file

UTF-8 text, one JSON value per line (JSON Lines):

1. The first line is the header: an object with `format` (always `"dude-table-data"`), `version` (1) and `columns`, an array of `{ "name", "type" }`. The type is the server's type name, for information.
2. Every further line is one row: an array with one value per column, in column order.

```
{"format":"dude-table-data","version":1,"columns":[{"name":"id","type":"bigint"},{"name":"name","type":"text"},{"name":"photo","type":"bytea"}]}
[1,"Ann",{"base64":"AAH/"}]
[2,null,null]
```

## Values

| Value | Written as |
|---|---|
| NULL | `null` |
| Boolean | `true`, `false` |
| Number | a JSON number (integers stay exact; decimals are written in full) |
| Binary | `{"base64": "…"}` |
| Date and time | a string: `2026-01-02`, `2026-01-02 10:30:00`, or with its offset `2026-01-02 10:30:00-03:00` |
| Anything else | a string (text, UUIDs, JSON, intervals…) |

A NaN or infinite floating-point number is written as a string. Reading returns integers as 64-bit numbers, other numbers as decimals (or doubles when a decimal cannot hold them), and binary as bytes. The import then converts each value to its target column as it does for every other format.

## Rules

- A file with a higher `version` is refused as "written by a newer DUDE"; a first line that is not such a header is refused as "not DUDE table data".
- A row with more or fewer values than columns is refused, naming the row.
- Blank lines are ignored.

## Other files the import reads

- **INSERT statements** (`.sql`): the rows of `INSERT` (and `REPLACE`) statements, as DUDE's SQL export or a dump writes them. The first statement's column list names the columns (`column1`, `column2`… without one). Other statements (`SET`, `LOCK TABLES`, `CREATE TABLE`…) and comments are skipped. Literals keep their kind: `NULL`, `TRUE`/`FALSE`, numbers, strings (with backslash escapes on MySQL and MariaDB), and binary as `X'…'`, `0x…` or PostgreSQL's `'\x…'::bytea`. Any other expression, such as `NOW()`, is read as its SQL text.
- **Zip archives** (`.zip`): the first file in the archive, read by its own extension. The export writes one when Zip is ticked.
