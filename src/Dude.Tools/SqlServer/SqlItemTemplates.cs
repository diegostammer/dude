namespace Dude.Tools.SqlServer;

/// <summary>What an item template adds to a project and how the build treats it.</summary>
public enum SqlItemRole
{
    /// <summary>An object of the database model (built into the dacpac).</summary>
    Object,

    /// <summary>A script kept in the project but not built.</summary>
    Script,

    /// <summary>The pre-deployment script (run before the schema changes).</summary>
    PreDeploy,

    /// <summary>The post-deployment script (run after the schema changes).</summary>
    PostDeploy,
}

/// <summary>An item template: its id (also the key of its display name), default folder and text.</summary>
public sealed record SqlItemTemplate(string Id, string Folder, SqlItemRole Role, string Text)
{
    /// <summary>The template's text for an object called <paramref name="name"/> in <paramref name="schema"/>.</summary>
    public string Expand(string schema, string name) => Text.Replace("$schema$", schema, StringComparison.Ordinal).Replace("$name$", name, StringComparison.Ordinal);
}

/// <summary>DUDE's item templates for SQL projects: the common objects of a database, scripts and deployment scripts.</summary>
public static class SqlItemTemplates
{
    public static IReadOnlyList<SqlItemTemplate> All { get; } =
    [
        new("Table", "Tables", SqlItemRole.Object, """
            CREATE TABLE [$schema$].[$name$]
            (
                [Id] INT NOT NULL PRIMARY KEY
            );
            """),
        new("View", "Views", SqlItemRole.Object, """
            CREATE VIEW [$schema$].[$name$]
            AS
            SELECT 1 AS [Value];
            """),
        new("Procedure", "StoredProcedures", SqlItemRole.Object, """
            CREATE PROCEDURE [$schema$].[$name$]
                @param1 INT = 0
            AS
            BEGIN
                SET NOCOUNT ON;
                SELECT @param1 AS [Value];
            END;
            """),
        new("ScalarFunction", "Functions", SqlItemRole.Object, """
            CREATE FUNCTION [$schema$].[$name$] (@param1 INT)
            RETURNS INT
            AS
            BEGIN
                RETURN @param1;
            END;
            """),
        new("InlineFunction", "Functions", SqlItemRole.Object, """
            CREATE FUNCTION [$schema$].[$name$] (@param1 INT)
            RETURNS TABLE
            AS
            RETURN (SELECT @param1 AS [Value]);
            """),
        new("TableFunction", "Functions", SqlItemRole.Object, """
            CREATE FUNCTION [$schema$].[$name$] (@param1 INT)
            RETURNS @result TABLE ([Value] INT)
            AS
            BEGIN
                INSERT INTO @result VALUES (@param1);
                RETURN;
            END;
            """),
        new("Trigger", "Triggers", SqlItemRole.Object, """
            CREATE TRIGGER [$schema$].[$name$]
            ON [$schema$].[TableName]
            AFTER INSERT, UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
            END;
            """),
        new("Index", "Indexes", SqlItemRole.Object, """
            CREATE NONCLUSTERED INDEX [$name$]
            ON [$schema$].[TableName] ([ColumnName]);
            """),
        new("Schema", "Security", SqlItemRole.Object, """
            CREATE SCHEMA [$name$];
            """),
        new("Sequence", "Sequences", SqlItemRole.Object, """
            CREATE SEQUENCE [$schema$].[$name$]
                AS BIGINT
                START WITH 1
                INCREMENT BY 1;
            """),
        new("Synonym", "Synonyms", SqlItemRole.Object, """
            CREATE SYNONYM [$schema$].[$name$] FOR [$schema$].[ObjectName];
            """),
        new("TableType", "Types", SqlItemRole.Object, """
            CREATE TYPE [$schema$].[$name$] AS TABLE
            (
                [Id] INT NOT NULL
            );
            """),
        new("User", "Security", SqlItemRole.Object, """
            CREATE USER [$name$] WITHOUT LOGIN;
            """),
        new("Role", "Security", SqlItemRole.Object, """
            CREATE ROLE [$name$];
            """),
        new("Script", "Scripts", SqlItemRole.Script, """
            -- $name$: a script kept with the project; it is not built into the database model.
            """),
        new("PreDeploy", "Scripts", SqlItemRole.PreDeploy, """
            -- Pre-deployment script: runs before the schema changes. SQLCMD syntax ($(Variable), :r file.sql) works here.
            """),
        new("PostDeploy", "Scripts", SqlItemRole.PostDeploy, """
            -- Post-deployment script: runs after the schema changes, e.g. to load reference data.
            """),
    ];

    /// <summary>The template with this id.</summary>
    public static SqlItemTemplate Get(string id) => All.First(t => t.Id == id);

    /// <summary>
    /// Adds an item to the project: writes "&lt;folder&gt;/&lt;name&gt;.sql" (the template's folder when none is given)
    /// from the template, marks scripts as not built and deployment scripts as such, and saves the project. Returns the
    /// file's path relative to the project.
    /// </summary>
    public static string Add(SqlProject project, SqlItemTemplate template, string name, string schema = "dbo", string? folder = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{name}\" cannot be a file name.", nameof(name));
        }

        var relative = $"{(folder ?? template.Folder).Trim('/')}/{name}.sql".TrimStart('/');
        var path = project.PathOf(relative);
        if (File.Exists(path))
        {
            throw new IOException($"{relative} already exists.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, template.Expand(schema, name) + Environment.NewLine);
        switch (template.Role)
        {
            case SqlItemRole.Script:
                project.SetExcluded(relative, true);
                break;
            case SqlItemRole.PreDeploy:
                project.PreDeploy = relative;
                break;
            case SqlItemRole.PostDeploy:
                project.PostDeploy = relative;
                break;
        }

        project.Save();
        return relative;
    }
}
