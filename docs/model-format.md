# DUDE model file format

A DUDE data model (File › New data model, or File › Open on a `.dudemodel` file) is one JSON document. It holds:

- the schemas, with their tables, views, routines and routine groups
- the diagrams that show them
- SQL scripts and notes
- users and roles with their privileges
- user data types
- the model's options

The format is DUDE's own and engine-neutral. Engine-specific SQL is produced only by forward engineering and read only by reverse engineering, through the engine's `IModelSql`. The classes are in `src/Dude.Sdk/Modeling/Model.cs`, and reading and writing is in `src/Dude.Tools/Modeling/ModelFile.cs`.

## The file

- **Name:** the extension is `.dudemodel`.
- **Encoding:** UTF-8 JSON, indented.
- **Property names:** camelCase (`formatVersion`, `referencedTable`).
- **Enumerations:** camelCase strings (`"primary"`, `"routineGroup"`).
- **Absent values:** properties whose value is `null` are left out. Missing properties take the defaults listed below, so a hand-written file needs only what differs from them.
- **Saving:** DUDE writes `<file>.saving` next to the file first, then moves it over the file. A crash during a save leaves the previous file whole.
- **Versions:** `formatVersion` is 1. A file with a higher version is refused with "written by a newer DUDE". Text that is not JSON, or JSON that is not a model, is refused as "not a model". Unknown properties are ignored.
- **Ids:** objects referred to from elsewhere carry an `id`, a 12-character hexadecimal string. Ids only need to be unique within the file. Everything else refers to objects by name: foreign keys name their referenced table, routine groups name their routines, and privileges name their schema and object.

## Top level (`DataModel`)

| Property | Type | Default | Meaning |
|---|---|---|---|
| `formatVersion` | int | 1 | Storage format version |
| `name` | string | `"Model"` | The model's name |
| `engine` | string | `"mysql"` | Driver id whose forward and reverse engineering the model uses |
| `schemas` | [Schema] | [] | Schemas and their objects |
| `diagrams` | [Diagram] | [] | Diagrams that show objects of the schemas |
| `scripts` | [Script] | [] | SQL scripts kept with the model |
| `notes` | [Note] | [] | Free-text notes |
| `users` | [User] | [] | Users and roles |
| `dataTypes` | [DataType] | [] | User data types |
| `options` | Options | {} | Naming defaults, display and colours |

## Options

| Property | Default | Meaning |
|---|---|---|
| `targetVersion` | `"8.0"` | Server version generated scripts target |
| `primaryKeyColumn`, `primaryKeyType` | `"id"`, `"INT"` | Primary key column of new tables |
| `columnName`, `columnType` | `"column{n}"`, `"VARCHAR(45)"` | New columns |
| `foreignKeyName` | `"fk_{stable}_{dtable}{n}"` | Names of new foreign keys |
| `foreignKeyColumn` | `"{dtable}_{dcolumn}"` | Columns added by relationship tools |
| `associativeTable` | `"{stable}_{dtable}"` | The table an n:m relationship creates |
| `indexName` | `"{column}_idx"` | Names of new indexes |
| `foreignKeyOnDelete`, `foreignKeyOnUpdate` | `"NO ACTION"` | Rules of new foreign keys |
| `showColumnTypes`, `showColumnFlags`, `showSchemaNames` | true, false, false | What table boxes show |
| `maxColumns`, `maxEnumLength` | 0, 20 | Columns per box (0: all); length of ENUM/SET lists (0: whole) |
| `showCaptions`, `showLineCrossings` | false, true | Relationship captions; hops where lines cross |
| `tableColor`, `viewColor`, `routineGroupColor`, `layerColor`, `noteColor` | presets | Colours (`#RRGGBB`) of new figures |
| `fontFamily`, `fontSize` | `"Inter"`, 11 | Diagram text |
| `showGrid`, `snapToGrid`, `gridSize` | true, true, 10 | Canvas grid |

Name templates use these placeholders:

- `{n}`: a number that makes the name unique (empty the first time, then 2, 3 …)
- `{stable}` and `{dtable}`: the source (referencing) table and the destination (referenced) table
- `{dcolumn}`: the referenced column
- `{column}`: the indexed column
- `{table}`: the table

## Schemas and their objects

**Schema:** `id`, `name`, `charset`, `collation`, `comment`, `tables`, `views`, `routines`, `routineGroups`.

**Table:**

| Property | Meaning |
|---|---|
| `id`, `name`, `comment` | Identity |
| `engine`, `charset`, `collation`, `rowFormat`, `autoIncrement`, `keyBlockSize`, `statsPersistent` | Table options as SQL text; absent for the server's default |
| `columns` | [Column], in order |
| `indexes` | [Index]; the primary key is the index of kind `primary` |
| `foreignKeys`, `checks`, `triggers` | See below |
| `partitioning` | Partitioning, or absent |
| `inserts` | Rows forward engineering writes as INSERTs: each row is a list of SQL literals, `null` for NULL |

**Column:**

| Property | Default | Meaning |
|---|---|---|
| `name` | | Column name |
| `type` | `"INT"` | Data type as written, with its length or values (`"VARCHAR(45)"`, `"ENUM('a','b')"`), or a user data type's name |
| `notNull`, `unsigned`, `zeroFill`, `binary`, `autoIncrement` | false | Flags |
| `default` | | Default as SQL: a literal, `NULL` or an expression |
| `onUpdate` | | ON UPDATE expression |
| `generated` | | Expression of a generated column |
| `stored` | false | The generated column is stored rather than virtual |
| `charset`, `collation`, `comment` | | Column options |

**Index:**

- `name`
- `kind`: `primary`, `unique`, `index`, `fullText` or `spatial`
- `columns`: [{`column`, `length` (prefix length), `descending`}]
- `using`: `BTREE` or `HASH`
- `comment`, `keyBlockSize`, `parser`
- `visible` (default true)

**Foreign key:**

| Property | Default | Meaning |
|---|---|---|
| `name` | | Key name |
| `columns` | | Referencing columns |
| `referencedSchema` | | Absent for the table's own schema |
| `referencedTable`, `referencedColumns` | | The referenced key |
| `onDelete`, `onUpdate` | | Rules; absent for the server's default |
| `oneToOne` | false | 1:1 rather than 1:n |
| `identifying` | false | The key's columns are part of the primary key |
| `mandatory` | true | Every row has a parent |
| `caption` | | Line caption; absent: the key's name |

**Check:** `name`, `expression`, `enforced` (default true).

**Trigger:**

- `name`
- `timing`: `BEFORE` or `AFTER`
- `event`: `INSERT`, `UPDATE` or `DELETE`
- `body`: a single statement or `BEGIN … END`
- `order`: `FOLLOWS other` or `PRECEDES other`

**Partitioning:**

- `method`: `HASH`, `LINEAR HASH`, `KEY`, `LINEAR KEY`, `RANGE`, `LIST`, `RANGE COLUMNS` or `LIST COLUMNS`
- `expression`
- `count`: PARTITIONS n
- `subMethod`, `subExpression`, `subCount`
- `partitions`: [{`name`, `values`, `comment`}]. `values` is `LESS THAN (10)`, `LESS THAN MAXVALUE` or `IN (1, 2)`, and empty for HASH and KEY.

**View:**

- `id`, `name`
- `definition`: the SELECT
- `algorithm`: `MERGE` or `TEMPTABLE`; absent for UNDEFINED
- `security`: `INVOKER`; absent for DEFINER
- `checkOption`: `CASCADED` or `LOCAL`; absent for none
- `comment`

**Routine:**

- `id`, `name`
- `kind`: `procedure` or `function`
- `definition`: the whole CREATE statement
- `comment`

**Routine group:** `id`, `name`, `routines` (names of routines in the same schema), `comment`.

## Scripts, notes, accounts and data types

**Script and note:** `id`, `name`, `text`.

**User:**

- `id`, `name`
- `host` (default `"%"`)
- `isRole`: a role rather than a user
- `roles`: role names granted
- `privileges`: [{`schema` (default `"*"`), `object` (default `"*"`), `privileges` (for example `["SELECT", "INSERT"]`), `grantOption`}]
- `comment`

**Data type:**

- `id`, `name`
- `kind`: `distinct`, `structured`, `collection` or `logical`
- `baseType`: the built-in type a distinct or logical type stands for, or a collection's element type (default `"VARCHAR(45)"`)
- `fields`: [{`name`, `type`}] of a structured type
- `comment`

## Diagrams

**Diagram:**

- `id`, `name`
- `width`, `height`: canvas size, default 2400 × 1600
- `figures`: drawn back to front
- `markers`: [{`number` (1–9), `x`, `y`, `zoom`}], places Ctrl+Shift+digit remembered

**Figure:**

| Property | Default | Meaning |
|---|---|---|
| `id` | | Figure id |
| `kind` | `table` | `table`, `view`, `routineGroup`, `dataType`, `layer`, `note`, `label`, `shape` or `image` |
| `objectId` | | The id of the table, view, routine group or data type shown; absent for drawings |
| `modelFile` | | Another model file the object comes from, relative to this file's folder; absent for this model |
| `x`, `y`, `width`, `height` | 0, 0, 180, 120 | Place and size |
| `color` | | `#RRGGBB`; absent for the model's preset |
| `text` | | A note's, label's or layer's text |
| `fontFamily`, `fontSize` | | Absent for the model's font |
| `shape` | | `rectangle`, `rounded` or `ellipse` (shapes) |
| `imageData` | | An image's PNG or JPEG bytes, base64 |
| `locked` | false | Cannot be moved or resized |
| `group` | | Figures with the same group move together |
| `layer` | | The layer figure the figure sits on |

Each diagram draws a model object at most once. Several diagrams can show the same object, and a change to the object shows on all of them. Relationship lines are not stored. They come from the tables' foreign keys whenever both tables are on the diagram.

## Example

```json
{
  "formatVersion": 1,
  "name": "shop",
  "engine": "mysql",
  "schemas": [
    {
      "id": "5f0c2a91d3b4",
      "name": "shop",
      "charset": "utf8mb4",
      "tables": [
        {
          "id": "a1b2c3d4e5f6",
          "name": "customers",
          "columns": [
            { "name": "id", "type": "INT", "notNull": true, "unsigned": false, "zeroFill": false, "binary": false, "autoIncrement": true, "stored": false },
            { "name": "email", "type": "VARCHAR(80)", "notNull": true, "unsigned": false, "zeroFill": false, "binary": false, "autoIncrement": false, "stored": false }
          ],
          "indexes": [ { "name": "PRIMARY", "kind": "primary", "columns": [ { "column": "id", "descending": false } ], "visible": true } ],
          "foreignKeys": [], "checks": [], "triggers": [], "inserts": []
        }
      ],
      "views": [], "routines": [], "routineGroups": []
    }
  ],
  "diagrams": [
    {
      "id": "0d9e8f7a6b5c",
      "name": "Main diagram",
      "width": 2400,
      "height": 1600,
      "figures": [ { "id": "c0ffee000001", "kind": "table", "objectId": "a1b2c3d4e5f6", "x": 40, "y": 40, "width": 180, "height": 120, "locked": false } ],
      "markers": []
    }
  ],
  "scripts": [], "notes": [], "users": [], "dataTypes": [],
  "options": { "targetVersion": "8.0" }
}
```

## Scripting diagrams from the command line

A launch of DUDE can show a diagram of a model and save it as a PNG image. It works at start-up and against a DUDE that is already running: the second launch hands its arguments to the running window, which does the work.

```
dude shop.dudemodel --diagram "Orders"                       # open the model on the diagram named Orders
dude shop.dudemodel --diagram "Orders" --export-png orders.png
dude shop.dudemodel --export-png first.png --quit            # the model's first diagram, then exit
dude --diagram "Orders" --export-png orders.png              # the model tab in front of a running DUDE
```

- `--diagram <name>` picks the diagram by name, ignoring case. Without it, `--export-png` uses the model's first diagram.
- `--export-png <file>` writes the image the diagram's own Export › PNG writes: the figures on a white background, cropped to what they cover. A relative path is taken from the folder the command was run in.
- When the command line names more than one `.dudemodel` file, the last one is used. Without one, the model tab in front is used.
- A diagram the model lacks, or no model at all, is reported as a warning notification. Nothing is saved.
- `--quit` closes DUDE once the other options are done, so a script can make images unattended.
