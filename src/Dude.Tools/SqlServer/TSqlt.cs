using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Dude.Tools.SqlServer;

/// <summary>The scripts of a tSQLt release (its zip from tsqlt.org): the server preparation and the framework itself.</summary>
public sealed record TSqltPackage(string PrepareServer, string Framework)
{
    /// <summary>Reads PrepareServer.sql and tSQLt.class.sql from a release zip.</summary>
    public static TSqltPackage Read(Stream zip)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        string Script(string name)
        {
            var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName.Split('/', '\\')[^1], name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"The tSQLt package has no {name}.");
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        return new TSqltPackage(Script("PrepareServer.sql"), Script("tSQLt.class.sql"));
    }
}

/// <summary>A test of a tSQLt test class.</summary>
public sealed record TSqltTest(string Class, string Name);

/// <summary>A test's outcome from tSQLt.TestResult: Success, Failure, Error or Skipped.</summary>
public sealed record TSqltResult(string Class, string Test, string Result, string Message, long? DurationMs)
{
    public bool Passed => Result == "Success";
}

/// <summary>
/// The tSQLt unit test framework (Apache 2.0, downloaded by the user from tsqlt.org, not shipped): installed into a
/// database, its test classes and tests listed, run, and their results read.
/// </summary>
public static partial class TSqlt
{
    /// <summary>The public download of the latest tSQLt release.</summary>
    public static readonly Uri DownloadUri = new("https://tsqlt.org/download/tsqlt/");

    /// <summary>The installed version, one row: NULL when the database has no tSQLt.</summary>
    public const string VersionQuery = "IF OBJECT_ID(N'tSQLt.Info') IS NULL SELECT CAST(NULL AS nvarchar(100)) ELSE EXEC (N'SELECT CAST(Version AS nvarchar(100)) FROM tSQLt.Info()')";

    public const string ClassesQuery = "SELECT Name FROM tSQLt.TestClasses ORDER BY Name";

    public const string TestsQuery = "SELECT TestClassName, Name FROM tSQLt.Tests ORDER BY TestClassName, Name";

    public const string ResultsQuery = "SELECT Class, TestCase, Result, Msg, DATEDIFF(millisecond, TestStartTime, TestEndTime) FROM tSQLt.TestResult ORDER BY Id";

    public const string Uninstall = "EXEC tSQLt.Uninstall";

    /// <summary>
    /// The batches of a script, split at its GO lines as sqlcmd splits them: a GO inside a block comment, a string or a
    /// quoted name does not end a batch.
    /// </summary>
    public static IReadOnlyList<string> Batches(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var batches = new List<string>();
        var batch = new System.Text.StringBuilder();
        var comments = 0; // block comments nest in T-SQL
        char? quote = null; // ', " or ] while inside a string or a quoted name
        foreach (var line in LineEnd().Split(script))
        {
            if (comments == 0 && quote is null && line.Trim().Equals("GO", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                continue;
            }

            batch.Append(line);
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                var next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (quote is { } closing)
                {
                    if (c == closing)
                    {
                        if (next == closing)
                        {
                            i++; // doubled: part of the text
                        }
                        else
                        {
                            quote = null;
                        }
                    }
                }
                else if (comments > 0)
                {
                    if (c == '/' && next == '*' || c == '*' && next == '/')
                    {
                        comments += c == '/' ? 1 : -1;
                        i++;
                    }
                }
                else if (c == '-' && next == '-')
                {
                    while (i + 1 < line.Length && line[i + 1] != '\n')
                    {
                        i++; // the rest of the line is a comment
                    }
                }
                else if (c == '/' && next == '*')
                {
                    comments++;
                    i++;
                }
                else if (c is '\'' or '"' or '[')
                {
                    quote = c == '[' ? ']' : c;
                }
            }
        }

        Flush();
        return batches;

        void Flush()
        {
            if (batch.ToString().Trim().Length > 0)
            {
                batches.Add(batch.ToString());
            }

            batch.Clear();
        }
    }

    /// <summary>
    /// The batches that install tSQLt into a database: the server prepared in master (CLR enabled and the tSQLt assembly
    /// key trusted), then the framework made in the database. Run them in order on one session.
    /// </summary>
    public static IReadOnlyList<string> Install(TSqltPackage package, string database)
    {
        ArgumentNullException.ThrowIfNull(package);
        return ["USE master", .. Batches(package.PrepareServer), "USE " + TSql.Name(database), .. Batches(package.Framework)];
    }

    /// <summary>Runs a test, a test class, or (with neither) every test; failing tests do not make it fail.</summary>
    public static string Run(string? testClass, string? test)
    {
        var run = testClass is null ? "EXEC tSQLt.RunAll;"
            : $"EXEC tSQLt.Run @TestName = {TSql.Literal(test is null ? TSql.Name(testClass) : TSql.Name(testClass) + "." + TSql.Name(test))}, @TestResultFormatter = N'tSQLt.NullTestResultFormatter';";
        return $"BEGIN TRY\n  {run}\nEND TRY\nBEGIN CATCH\n  IF ERROR_MESSAGE() NOT LIKE N'Test Case Summary:%' THROW;\nEND CATCH";
    }

    public static TSqltTest Test(object?[] row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new TSqltTest(TSql.Text(row[0])!, TSql.Text(row[1])!);
    }

    public static TSqltResult Result(object?[] row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new TSqltResult(TSql.Text(row[0])!, TSql.Text(row[1])!, TSql.Text(row[2]) ?? string.Empty, TSql.Text(row[3]) ?? string.Empty, TSql.Number(row[4]));
    }

    public static string NewTestClass(string name) => $"EXEC tSQLt.NewTestClass @ClassName = {TSql.Literal(name)}";

    /// <summary>A new test, to finish in a console (tSQLt runs the procedures whose names start with "test").</summary>
    public static string NewTest(string testClass, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var test = name.StartsWith("test", StringComparison.OrdinalIgnoreCase) ? name : "test " + name;
        return $"""
            CREATE PROCEDURE {TSql.Name(testClass)}.{TSql.Name(test)}
            AS
            BEGIN
              -- Assemble: EXEC tSQLt.FakeTable @TableName = N'dbo.SomeTable'; INSERT ...
              -- Act
              -- Assert: EXEC tSQLt.AssertEquals @Expected = 1, @Actual = 1;
              EXEC tSQLt.Fail N'Not written yet';
            END;
            """;
    }

    /// <summary>The code of a test, as CREATE PROCEDURE.</summary>
    public static string DefinitionQuery(TSqltTest test)
    {
        ArgumentNullException.ThrowIfNull(test);
        return $"SELECT OBJECT_DEFINITION(OBJECT_ID({TSql.Literal(TSql.Name(test.Class) + "." + TSql.Name(test.Name))}))";
    }

    /// <summary>Splits after each line feed, keeping it with its line.</summary>
    [GeneratedRegex(@"(?<=\n)")]
    private static partial Regex LineEnd();
}
