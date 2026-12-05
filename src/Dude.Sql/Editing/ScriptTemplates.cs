using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Dude.Sql.Editing;

/// <summary>A script template of the template explorer: its folder (object type or task), name and text.</summary>
public sealed record ScriptTemplate(string Folder, string Name, string Body)
{
    /// <summary>The dialect it is written for (e.g. "SQL Server"); null for every dialect.</summary>
    public string? Dialect { get; init; }

    public bool AppliesTo(string dialect) => Dialect is null || string.Equals(Dialect, dialect, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A template parameter, written &lt;name, type, value&gt; in a script.</summary>
public sealed record TemplateParameter(string Name, string Type, string Value);

/// <summary>
/// Script templates: the built-in ones for SQL Server, grouped by object type and task, and the parameters they hold
/// (&lt;name, type, value&gt;, filled in all at once); the built-in T-SQL snippets (typed by a name starting with
/// "sql", or wrapped around the selection); and snippets read from Visual Studio code snippet XML files.
/// </summary>
public static partial class ScriptTemplates
{
    private const string Sql = "SQL Server";

    private static ScriptTemplate T(string folder, string name, string body) => new(folder, name, body.ReplaceLineEndings("\n")) { Dialect = Sql };

    /// <summary>The built-in SQL Server script templates.</summary>
    public static IReadOnlyList<ScriptTemplate> BuiltIn { get; } =
    [
        T("Database", "Create Database", """
            CREATE DATABASE <database_name, sysname, sample_database>;
            GO
            """),
        T("Database", "Create Database with Files", """
            CREATE DATABASE <database_name, sysname, sample_database>
            ON PRIMARY (NAME = <data_name, sysname, sample_data>, FILENAME = '<data_file, nvarchar(260), /var/opt/mssql/data/sample_data.mdf>', SIZE = <data_size, int, 64>MB, FILEGROWTH = 64MB)
            LOG ON (NAME = <log_name, sysname, sample_log>, FILENAME = '<log_file, nvarchar(260), /var/opt/mssql/data/sample_log.ldf>', SIZE = <log_size, int, 16>MB, FILEGROWTH = 16MB);
            GO
            """),
        T("Database", "Create Database Snapshot", """
            CREATE DATABASE <snapshot_name, sysname, sample_snapshot>
            ON (NAME = <data_name, sysname, sample_data>, FILENAME = '<snapshot_file, nvarchar(260), /var/opt/mssql/data/sample_snapshot.ss>')
            AS SNAPSHOT OF <database_name, sysname, sample_database>;
            GO
            """),
        T("Database", "Set Recovery Model", """
            ALTER DATABASE <database_name, sysname, sample_database> SET RECOVERY <recovery_model, , FULL>;
            GO
            """),
        T("Database", "Drop Database", """
            USE master;
            GO
            DROP DATABASE IF EXISTS <database_name, sysname, sample_database>;
            GO
            """),
        T("Table", "Create Table", """
            CREATE TABLE <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
            (
                <key_column, sysname, id> int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_<table_name, sysname, sample_table> PRIMARY KEY,
                <column_name, sysname, name> <column_type, , nvarchar(100)> NULL
            );
            GO
            """),
        T("Table", "Create System-Versioned Temporal Table", """
            CREATE TABLE <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
            (
                <key_column, sysname, id> int NOT NULL PRIMARY KEY CLUSTERED,
                <column_name, sysname, name> nvarchar(100) NULL,
                valid_from datetime2 GENERATED ALWAYS AS ROW START NOT NULL,
                valid_to datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
                PERIOD FOR SYSTEM_TIME (valid_from, valid_to)
            )
            WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = <schema_name, sysname, dbo>.<table_name, sysname, sample_table>_history));
            GO
            """),
        T("Table", "Create Memory-Optimized Table", """
            CREATE TABLE <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
            (
                <key_column, sysname, id> int NOT NULL PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = <bucket_count, int, 131072>),
                <column_name, sysname, name> nvarchar(100) NULL
            )
            WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_AND_DATA);
            GO
            """),
        T("Table", "Create Graph Node and Edge Tables", """
            CREATE TABLE <schema_name, sysname, dbo>.<node_table, sysname, person> (id int PRIMARY KEY, name nvarchar(100)) AS NODE;
            CREATE TABLE <schema_name, sysname, dbo>.<edge_table, sysname, knows> (since date) AS EDGE;
            GO
            """),
        T("Table", "Add Column", """
            ALTER TABLE <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
                ADD <column_name, sysname, new_column> <column_type, , int> NULL;
            GO
            """),
        T("Table", "Drop Column", """
            ALTER TABLE <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
                DROP COLUMN IF EXISTS <column_name, sysname, old_column>;
            GO
            """),
        T("Table", "Drop Table", """
            DROP TABLE IF EXISTS <schema_name, sysname, dbo>.<table_name, sysname, sample_table>;
            GO
            """),
        T("Index", "Create Index", """
            CREATE NONCLUSTERED INDEX <index_name, sysname, ix_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<column_name, sysname, name>)
                INCLUDE (<included_column, sysname, id>);
            GO
            """),
        T("Index", "Create Unique Index", """
            CREATE UNIQUE NONCLUSTERED INDEX <index_name, sysname, ux_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<column_name, sysname, name>);
            GO
            """),
        T("Index", "Create Filtered Index", """
            CREATE NONCLUSTERED INDEX <index_name, sysname, ix_sample_filtered>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<column_name, sysname, name>)
                WHERE <filter, , name IS NOT NULL>;
            GO
            """),
        T("Index", "Create Columnstore Index", """
            CREATE NONCLUSTERED COLUMNSTORE INDEX <index_name, sysname, csi_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<column_list, , id, name>);
            GO
            """),
        T("Index", "Create Clustered Columnstore Index", """
            CREATE CLUSTERED COLUMNSTORE INDEX <index_name, sysname, cci_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table>;
            GO
            """),
        T("Index", "Create XML Index", """
            CREATE PRIMARY XML INDEX <index_name, sysname, pxml_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<xml_column, sysname, document>);
            GO
            """),
        T("Index", "Create Spatial Index", """
            CREATE SPATIAL INDEX <index_name, sysname, six_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<spatial_column, sysname, location>)
                USING GEOGRAPHY_AUTO_GRID;
            GO
            """),
        T("Index", "Create Full-Text Index", """
            CREATE FULLTEXT CATALOG <catalog_name, sysname, sample_catalog> AS DEFAULT;
            CREATE FULLTEXT INDEX ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<text_column, sysname, body>)
                KEY INDEX <key_index, sysname, PK_sample_table>;
            GO
            """),
        T("Index", "Rebuild Index", """
            ALTER INDEX <index_name, sysname, ix_sample> ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
                REBUILD WITH (ONLINE = <online, , OFF>);
            GO
            """),
        T("Index", "Drop Index", """
            DROP INDEX IF EXISTS <index_name, sysname, ix_sample> ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table>;
            GO
            """),
        T("View", "Create View", """
            CREATE OR ALTER VIEW <schema_name, sysname, dbo>.<view_name, sysname, sample_view>
            AS
            SELECT <columns, , *>
            FROM <source_schema, sysname, dbo>.<source_table, sysname, sample_table>;
            GO
            """),
        T("View", "Create Indexed View", """
            CREATE VIEW <schema_name, sysname, dbo>.<view_name, sysname, sample_view>
            WITH SCHEMABINDING
            AS
            SELECT <group_column, sysname, name>, COUNT_BIG(*) AS row_count
            FROM <source_schema, sysname, dbo>.<source_table, sysname, sample_table>
            GROUP BY <group_column, sysname, name>;
            GO
            CREATE UNIQUE CLUSTERED INDEX ucx_<view_name, sysname, sample_view> ON <schema_name, sysname, dbo>.<view_name, sysname, sample_view> (<group_column, sysname, name>);
            GO
            """),
        T("View", "Drop View", """
            DROP VIEW IF EXISTS <schema_name, sysname, dbo>.<view_name, sysname, sample_view>;
            GO
            """),
        T("Stored Procedure", "Create Procedure", """
            CREATE OR ALTER PROCEDURE <schema_name, sysname, dbo>.<procedure_name, sysname, sample_procedure>
                <parameter_name, sysname, @id> <parameter_type, , int> = <default_value, , NULL>
            AS
            BEGIN
                SET NOCOUNT ON;
                SELECT <parameter_name, sysname, @id> AS value;
            END
            GO
            """),
        T("Stored Procedure", "Create Procedure with OUTPUT Parameter", """
            CREATE OR ALTER PROCEDURE <schema_name, sysname, dbo>.<procedure_name, sysname, sample_procedure>
                <input_name, sysname, @input> int,
                <output_name, sysname, @result> int OUTPUT
            AS
            BEGIN
                SET NOCOUNT ON;
                SET <output_name, sysname, @result> = <input_name, sysname, @input> * 2;
            END
            GO
            """),
        T("Stored Procedure", "Create Natively Compiled Procedure", """
            CREATE OR ALTER PROCEDURE <schema_name, sysname, dbo>.<procedure_name, sysname, sample_native>
                <parameter_name, sysname, @id> int
            WITH NATIVE_COMPILATION, SCHEMABINDING
            AS
            BEGIN ATOMIC WITH (TRANSACTION ISOLATION LEVEL = SNAPSHOT, LANGUAGE = N'<language, sysname, us_english>')
                SELECT <parameter_name, sysname, @id> AS value;
            END
            GO
            """),
        T("Stored Procedure", "Drop Procedure", """
            DROP PROCEDURE IF EXISTS <schema_name, sysname, dbo>.<procedure_name, sysname, sample_procedure>;
            GO
            """),
        T("Function", "Create Scalar Function", """
            CREATE OR ALTER FUNCTION <schema_name, sysname, dbo>.<function_name, sysname, sample_function>
            (
                <parameter_name, sysname, @value> <parameter_type, , int>
            )
            RETURNS <return_type, , int>
            AS
            BEGIN
                RETURN <parameter_name, sysname, @value>;
            END
            GO
            """),
        T("Function", "Create Inline Table-Valued Function", """
            CREATE OR ALTER FUNCTION <schema_name, sysname, dbo>.<function_name, sysname, sample_function>
            (
                <parameter_name, sysname, @value> <parameter_type, , int>
            )
            RETURNS TABLE
            AS
            RETURN
                SELECT <parameter_name, sysname, @value> AS value;
            GO
            """),
        T("Function", "Create Multi-Statement Table-Valued Function", """
            CREATE OR ALTER FUNCTION <schema_name, sysname, dbo>.<function_name, sysname, sample_function>
            (
                <parameter_name, sysname, @value> <parameter_type, , int>
            )
            RETURNS @result TABLE (value int)
            AS
            BEGIN
                INSERT @result VALUES (<parameter_name, sysname, @value>);
                RETURN;
            END
            GO
            """),
        T("Trigger", "Create DML Trigger", """
            CREATE OR ALTER TRIGGER <schema_name, sysname, dbo>.<trigger_name, sysname, tr_sample>
            ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table>
            AFTER <events, , INSERT, UPDATE>
            AS
            BEGIN
                SET NOCOUNT ON;
                SELECT COUNT(*) AS changed FROM inserted;
            END
            GO
            """),
        T("Trigger", "Create DDL Trigger", """
            CREATE OR ALTER TRIGGER <trigger_name, sysname, tr_ddl_sample>
            ON DATABASE
            FOR <ddl_events, , CREATE_TABLE, DROP_TABLE>
            AS
                PRINT EVENTDATA().value('(/EVENT_INSTANCE/EventType)[1]', 'nvarchar(100)');
            GO
            """),
        T("Trigger", "Create Logon Trigger", """
            CREATE OR ALTER TRIGGER <trigger_name, sysname, tr_logon_sample>
            ON ALL SERVER
            FOR LOGON
            AS
                PRINT ORIGINAL_LOGIN();
            GO
            """),
        T("Security", "Create SQL Login", """
            CREATE LOGIN <login_name, sysname, sample_login> WITH PASSWORD = N'<password, sysname, Change-me-2026>', CHECK_POLICY = <check_policy, , ON>;
            GO
            """),
        T("Security", "Create User for Login", """
            CREATE USER <user_name, sysname, sample_user> FOR LOGIN <login_name, sysname, sample_login> WITH DEFAULT_SCHEMA = <default_schema, sysname, dbo>;
            GO
            """),
        T("Security", "Create Contained Database User", """
            CREATE USER <user_name, sysname, sample_user> WITH PASSWORD = N'<password, sysname, Change-me-2026>';
            GO
            """),
        T("Security", "Create Role and Add a Member", """
            CREATE ROLE <role_name, sysname, sample_role>;
            ALTER ROLE <role_name, sysname, sample_role> ADD MEMBER <user_name, sysname, sample_user>;
            GO
            """),
        T("Security", "Grant Permissions", """
            GRANT <permissions, , SELECT, INSERT> ON <schema_name, sysname, dbo>.<object_name, sysname, sample_table> TO <principal, sysname, sample_role>;
            GO
            """),
        T("Security", "Create Schema", """
            CREATE SCHEMA <schema_name, sysname, sample_schema> AUTHORIZATION <owner, sysname, dbo>;
            GO
            """),
        T("Security", "Create Database Master Key and Certificate", """
            CREATE MASTER KEY ENCRYPTION BY PASSWORD = N'<password, sysname, Change-me-2026>';
            CREATE CERTIFICATE <certificate_name, sysname, sample_certificate> WITH SUBJECT = N'<subject, nvarchar(128), Sample certificate>';
            GO
            """),
        T("Programmability", "Create Sequence", """
            CREATE SEQUENCE <schema_name, sysname, dbo>.<sequence_name, sysname, sample_sequence>
                AS <type, , bigint> START WITH <start, bigint, 1> INCREMENT BY <increment, bigint, 1>;
            GO
            """),
        T("Programmability", "Create Synonym", """
            CREATE SYNONYM <schema_name, sysname, dbo>.<synonym_name, sysname, sample_synonym> FOR <target, , other_db.dbo.sample_table>;
            GO
            """),
        T("Programmability", "Create Table Type", """
            CREATE TYPE <schema_name, sysname, dbo>.<type_name, sysname, sample_list> AS TABLE
            (
                <column_name, sysname, id> <column_type, , int> NOT NULL PRIMARY KEY
            );
            GO
            """),
        T("Statistics", "Create Statistics", """
            CREATE STATISTICS <statistics_name, sysname, st_sample>
                ON <schema_name, sysname, dbo>.<table_name, sysname, sample_table> (<column_name, sysname, name>) WITH FULLSCAN;
            GO
            """),
        T("Statistics", "Update Statistics", """
            UPDATE STATISTICS <schema_name, sysname, dbo>.<table_name, sysname, sample_table> WITH <sample, , FULLSCAN>;
            GO
            """),
        T("Backup", "Back Up Database", """
            BACKUP DATABASE <database_name, sysname, sample_database>
                TO DISK = N'<backup_file, nvarchar(260), /var/opt/mssql/backup/sample_database.bak>'
                WITH COMPRESSION, CHECKSUM, STATS = 10;
            GO
            """),
        T("Backup", "Back Up Log", """
            BACKUP LOG <database_name, sysname, sample_database>
                TO DISK = N'<backup_file, nvarchar(260), /var/opt/mssql/backup/sample_database.trn>' WITH CHECKSUM;
            GO
            """),
        T("Backup", "Restore Database", """
            RESTORE DATABASE <database_name, sysname, sample_database>
                FROM DISK = N'<backup_file, nvarchar(260), /var/opt/mssql/backup/sample_database.bak>'
                WITH RECOVERY, REPLACE, STATS = 10;
            GO
            """),
        T("Extended Events", "Create Event Session", """
            CREATE EVENT SESSION <session_name, sysname, sample_session> ON SERVER
                ADD EVENT sqlserver.sql_statement_completed (ACTION (sqlserver.sql_text) WHERE duration > <min_duration, bigint, 1000000>)
                ADD TARGET package0.ring_buffer;
            GO
            ALTER EVENT SESSION <session_name, sysname, sample_session> ON SERVER STATE = START;
            GO
            """),
        T("Query Store", "Turn On Query Store", """
            ALTER DATABASE <database_name, sysname, sample_database>
                SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = <capture_mode, , AUTO>);
            GO
            """),
        T("Agent", "Add Job", """
            USE msdb;
            GO
            EXEC dbo.sp_add_job @job_name = N'<job_name, sysname, sample_job>';
            EXEC dbo.sp_add_jobstep @job_name = N'<job_name, sysname, sample_job>', @step_name = N'<step_name, sysname, run>',
                @subsystem = N'TSQL', @command = N'<command, nvarchar(max), SELECT 1;>', @database_name = N'<database_name, sysname, master>';
            EXEC dbo.sp_add_jobserver @job_name = N'<job_name, sysname, sample_job>';
            GO
            """),
        T("AI", "Create External Model", """
            CREATE EXTERNAL MODEL <model_name, sysname, sample_embeddings>
            WITH (
                LOCATION = '<location, nvarchar(4000), https://localhost:11434/api/embed>',
                API_FORMAT = '<api_format, , Ollama>',
                MODEL_TYPE = EMBEDDINGS,
                MODEL = '<model, nvarchar(256), all-minilm>'
            );
            GO
            """),
        T("AI", "Find Nearest Vectors", """
            DECLARE @query vector(<dimensions, int, 3>) = '<query_vector, , [0.1, 0.2, 0.3]>';
            SELECT TOP (<top, int, 10>) <key_column, sysname, id>, VECTOR_DISTANCE('<metric, , cosine>', <vector_column, sysname, embedding>, @query) AS distance
            FROM <schema_name, sysname, dbo>.<table_name, sysname, documents>
            ORDER BY distance;
            GO
            """),
    ];

    /// <summary>The folders of <paramref name="templates"/> in a stable order: built-in folders first as listed, then the rest by name.</summary>
    public static IReadOnlyList<string> Folders(IEnumerable<ScriptTemplate> templates, IEnumerable<string> extra)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(extra);
        var builtIn = BuiltIn.Select(t => t.Folder).Distinct().ToList();
        var other = templates.Select(t => t.Folder).Concat(extra).Where(f => f.Length > 0 && !builtIn.Contains(f, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        return [.. builtIn.Where(f => templates.Any(t => t.Folder == f)), .. other];
    }

    [GeneratedRegex(@"<\s*([A-Za-z_@#][^<>,\r\n]*?)\s*,\s*([^<>,\r\n]*?)\s*,\s*([^<>\r\n]*?)\s*>")]
    private static partial Regex ParameterPattern();

    /// <summary>The parameters of a script, each name once (with its first type and value), in order of appearance.</summary>
    public static IReadOnlyList<TemplateParameter> Parameters(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var found = new List<TemplateParameter>();
        foreach (Match m in ParameterPattern().Matches(script))
        {
            if (found.All(p => !string.Equals(p.Name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
            {
                found.Add(new TemplateParameter(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
            }
        }

        return found;
    }

    /// <summary>The script with every &lt;name, type, value&gt; replaced by the value given for its name (or its own value).</summary>
    public static string Fill(string script, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(values);
        var byName = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        return ParameterPattern().Replace(script, m => byName.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Groups[3].Value);
    }

    private static SqlTemplate S(string name, string description, string body) => new(name, description, body.ReplaceLineEndings("\n")) { Dialect = Sql };

    /// <summary>
    /// The built-in T-SQL snippets: "sql…" statement skeletons (objects, indexes, security, AI), and the blocks that wrap
    /// the selection (their body holds $SELECTION$).
    /// </summary>
    public static IReadOnlyList<SqlTemplate> Snippets { get; } =
    [
        S("sqlCreateDatabase", "Create a database", "CREATE DATABASE $name$;\nGO\n$END$"),
        S("sqlCreateTable", "Create a table", "CREATE TABLE $schema$.$table$\n(\n    id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,\n    $column$ $type$ NULL$END$\n);\nGO"),
        S("sqlCreateView", "Create a view", "CREATE OR ALTER VIEW $schema$.$view$\nAS\nSELECT $columns$\nFROM $table$;$END$\nGO"),
        S("sqlCreateProcedure", "Create a stored procedure", "CREATE OR ALTER PROCEDURE $schema$.$procedure$\n    @$parameter$ int\nAS\nBEGIN\n    SET NOCOUNT ON;\n    $END$\nEND\nGO"),
        S("sqlCreateFunction", "Create a scalar function", "CREATE OR ALTER FUNCTION $schema$.$function$ (@$parameter$ int)\nRETURNS int\nAS\nBEGIN\n    RETURN $END$@$parameter$;\nEND\nGO"),
        S("sqlCreateTrigger", "Create a DML trigger", "CREATE OR ALTER TRIGGER $schema$.$trigger$ ON $schema$.$table$\nAFTER INSERT, UPDATE\nAS\nBEGIN\n    SET NOCOUNT ON;\n    $END$\nEND\nGO"),
        S("sqlCreateSchema", "Create a schema", "CREATE SCHEMA $schema$ AUTHORIZATION dbo;$END$\nGO"),
        S("sqlCreateSequence", "Create a sequence", "CREATE SEQUENCE $schema$.$sequence$ AS bigint START WITH 1 INCREMENT BY 1;$END$"),
        S("sqlAddColumn", "Add a column to a table", "ALTER TABLE $schema$.$table$ ADD $column$ $type$ NULL;$END$"),
        S("sqlDropTable", "Drop a table if it exists", "DROP TABLE IF EXISTS $schema$.$table$;$END$"),
        S("sqlCreateIndex", "Create a nonclustered index", "CREATE NONCLUSTERED INDEX $index$ ON $schema$.$table$ ($columns$);$END$"),
        S("sqlCreateUniqueIndex", "Create a unique index", "CREATE UNIQUE INDEX $index$ ON $schema$.$table$ ($columns$);$END$"),
        S("sqlCreateFilteredIndex", "Create a filtered index", "CREATE NONCLUSTERED INDEX $index$ ON $schema$.$table$ ($columns$)\nWHERE $condition$;$END$"),
        S("sqlCreateColumnstoreIndex", "Create a clustered columnstore index", "CREATE CLUSTERED COLUMNSTORE INDEX $index$ ON $schema$.$table$;$END$"),
        S("sqlCreateVectorIndex", "Create a vector index (SQL Server 2025)", "CREATE VECTOR INDEX $index$ ON $schema$.$table$ ($column$)\nWITH (METRIC = 'cosine', TYPE = 'diskann');$END$"),
        S("sqlCreateLogin", "Create a SQL Server login", "CREATE LOGIN $login$ WITH PASSWORD = N'$password$';$END$"),
        S("sqlCreateUser", "Create a database user for a login", "CREATE USER $user$ FOR LOGIN $login$ WITH DEFAULT_SCHEMA = dbo;$END$"),
        S("sqlCreateRole", "Create a role and add a member", "CREATE ROLE $role$;\nALTER ROLE $role$ ADD MEMBER $user$;$END$"),
        S("sqlGrant", "Grant permissions", "GRANT $permissions$ ON $schema$.$object$ TO $principal$;$END$"),
        S("sqlCreateExternalModel", "Create an external AI model (SQL Server 2025)", "CREATE EXTERNAL MODEL $model$\nWITH (LOCATION = '$location$', API_FORMAT = '$format$', MODEL_TYPE = EMBEDDINGS, MODEL = '$name$');$END$"),
        S("sqlGenerateEmbeddings", "Embeddings from an external model (SQL Server 2025)", "SELECT AI_GENERATE_EMBEDDINGS($text$ USE MODEL $model$) AS embedding;$END$"),
        S("sqlVectorDistance", "Nearest rows by vector distance", "SELECT TOP (10) *, VECTOR_DISTANCE('cosine', $column$, $vector$) AS distance\nFROM $table$\nORDER BY distance;$END$"),
        S("sqlTryCatch", "TRY…CATCH block", "BEGIN TRY\n    $END$\nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH"),
        S("sqlCursor", "Cursor loop", "DECLARE $cursor$ CURSOR LOCAL FAST_FORWARD FOR\n    SELECT $column$ FROM $table$;\nOPEN $cursor$;\nFETCH NEXT FROM $cursor$ INTO @$variable$;\nWHILE @@FETCH_STATUS = 0\nBEGIN\n    $END$\n    FETCH NEXT FROM $cursor$ INTO @$variable$;\nEND\nCLOSE $cursor$;\nDEALLOCATE $cursor$;"),
        S("begin", "Surround with BEGIN…END", "BEGIN\n    $SELECTION$$END$\nEND"),
        S("if", "Surround with IF", "IF $condition$\nBEGIN\n    $SELECTION$$END$\nEND"),
        S("while", "Surround with WHILE", "WHILE $condition$\nBEGIN\n    $SELECTION$$END$\nEND"),
        S("try", "Surround with TRY…CATCH", "BEGIN TRY\n    $SELECTION$$END$\nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH"),
        S("tran", "Surround with a transaction", "BEGIN TRANSACTION;\n$SELECTION$$END$\nCOMMIT TRANSACTION;"),
    ];

    /// <summary>Whether a snippet wraps the selection (its body holds $SELECTION$).</summary>
    public static bool Surrounds(SqlTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Body.Contains("$SELECTION$", StringComparison.Ordinal);
    }

    private static readonly XNamespace SnippetNs = "http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet";

    /// <summary>
    /// The snippets of a Visual Studio code snippet file (.snippet XML): the shortcut (or title) names each, its literals
    /// become fields shown as their default, $end$ and $selected$ the caret and the selection; SQL snippets are for SQL
    /// Server. Not a snippet file: none.
    /// </summary>
    public static IReadOnlyList<SqlTemplate> ImportSnippetXml(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }

        var found = new List<SqlTemplate>();
        foreach (var snippet in document.Descendants(SnippetNs + "CodeSnippet"))
        {
            var header = snippet.Element(SnippetNs + "Header");
            var name = header?.Element(SnippetNs + "Shortcut")?.Value is { Length: > 0 } shortcut ? shortcut : header?.Element(SnippetNs + "Title")?.Value;
            var code = snippet.Element(SnippetNs + "Snippet")?.Element(SnippetNs + "Code");
            if (string.IsNullOrWhiteSpace(name) || code is null)
            {
                continue;
            }

            var body = code.Value.Replace("$end$", "$END$", StringComparison.Ordinal).Replace("$selected$", "$SELECTION$", StringComparison.Ordinal);
            foreach (var literal in snippet.Descendants(SnippetNs + "Literal"))
            {
                if (literal.Element(SnippetNs + "ID")?.Value is { Length: > 0 } id && literal.Element(SnippetNs + "Default")?.Value is { Length: > 0 } shown)
                {
                    body = body.Replace("$" + id + "$", "$" + shown.Replace("$", string.Empty, StringComparison.Ordinal) + "$", StringComparison.Ordinal);
                }
            }

            var language = (string?)code.Attribute("Language");
            found.Add(new SqlTemplate(name.Trim(), header?.Element(SnippetNs + "Description")?.Value.Trim() ?? string.Empty, body.Trim('\r', '\n').ReplaceLineEndings("\n"))
            {
                Dialect = string.Equals(language, "SQL", StringComparison.OrdinalIgnoreCase) ? Sql : null,
            });
        }

        return found;
    }
}
