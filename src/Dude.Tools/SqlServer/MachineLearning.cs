using System.Globalization;
using System.Text;

namespace Dude.Tools.SqlServer;

/// <summary>
/// Where the file of an external library, language or model comes from: a path the server reads, bytes sent in the
/// statement, or a file on this computer whose bytes are sent once it is read (the script shows its name until then).
/// </summary>
/// <param name="ServerPath">A file on the server (or a share it reads).</param>
/// <param name="Bytes">The file's content, sent as a binary literal.</param>
/// <param name="Platform">WINDOWS or LINUX; empty for the server's own.</param>
/// <param name="LocalFile">A file on this computer, read by <see cref="ReadAsync"/>.</param>
public sealed record ExternalContent(string? ServerPath, byte[]? Bytes, string Platform = "", string? LocalFile = null)
{
    /// <summary>The value: a binary literal, the local file's name in a comment until it is read, or the server path.</summary>
    internal string Value() => Bytes is { } bytes ? MachineLearning.Binary(bytes)
        : LocalFile is { } file ? "0x/* " + file.Replace("*/", "* /", StringComparison.Ordinal) + " */"
        : TSql.Literal(ServerPath ?? string.Empty);

    /// <summary>CONTENT = …</summary>
    internal string Content() => "CONTENT = " + Value();

    /// <summary>", PLATFORM = …" when set.</summary>
    internal string PlatformClause() => Platform.Length == 0 ? string.Empty : $", PLATFORM = {Platform}";

    /// <summary>The local file's bytes read in (the content unchanged when it is not a local file).</summary>
    public async Task<ExternalContent> ReadAsync(CancellationToken cancellationToken = default) =>
        LocalFile is { } file ? this with { Bytes = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false), LocalFile = null } : this;
}

/// <summary>
/// SQL Server Machine Learning Services and language extensions as T-SQL: the 'external scripts enabled' setting,
/// scripts run in an external runtime (sp_execute_external_script), external languages and libraries, models kept in a
/// table and scored with PREDICT (native models; ONNX where the server takes them, Azure SQL Managed Instance).
/// </summary>
public static class MachineLearning
{
    /// <summary>The platforms a library or language file is for.</summary>
    public static IReadOnlyList<string> Platforms { get; } = ["", "WINDOWS", "LINUX"];

    /// <summary>The runtimes PREDICT scores with: native (RevoScale models) or ONNX.</summary>
    public static IReadOnlyList<string> Runtimes { get; } = ["", "ONNX"];

    /// <summary>The setting that lets external scripts run, and its value in use.</summary>
    public const string SettingQuery = "SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'external scripts enabled'";

    /// <summary>External scripts on or off (SQL Server 2017 needs the service restarted to see it).</summary>
    public static string Enable(bool on) => $"EXEC sp_configure N'external scripts enabled', {(on ? 1 : 0)};\nRECONFIGURE;";

    /// <summary>A binary literal of bytes (0x…).</summary>
    public static string Binary(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return "0x" + Convert.ToHexString(bytes);
    }

    /// <summary>
    /// A script run in the language's runtime: the input query's rows come in as <paramref name="inputName"/> and the
    /// rows of <paramref name="outputName"/> come back, typed by <paramref name="resultColumns"/> ("x int, y float";
    /// empty for whatever the script returns).
    /// </summary>
    public static string Execute(string language, string script, string input, string inputName, string outputName, string resultColumns)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(inputName);
        ArgumentNullException.ThrowIfNull(outputName);
        ArgumentNullException.ThrowIfNull(resultColumns);
        var sql = new StringBuilder($"EXEC sp_execute_external_script @language = {TSql.Literal(language)},\n  @script = {TSql.Literal(script)}");
        if (input.Trim().Length > 0)
        {
            sql.Append(CultureInfo.InvariantCulture, $",\n  @input_data_1 = {TSql.Literal(input.Trim())}");
        }

        if (inputName.Length > 0 && inputName != "InputDataSet")
        {
            sql.Append(CultureInfo.InvariantCulture, $",\n  @input_data_1_name = {TSql.Literal(inputName)}");
        }

        if (outputName.Length > 0 && outputName != "OutputDataSet")
        {
            sql.Append(CultureInfo.InvariantCulture, $",\n  @output_data_1_name = {TSql.Literal(outputName)}");
        }

        sql.Append(resultColumns.Trim().Length > 0 ? $"\nWITH RESULT SETS (({resultColumns.Trim()}));" : ";");
        return sql.ToString();
    }

    /// <summary>A package for scripts in a language, from a file the server reads or one sent with the statement.</summary>
    public static string AddLibrary(string name, string language, ExternalContent content, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return $"CREATE EXTERNAL LIBRARY {TSql.Name(name)}{Owner(owner)}\nFROM ({content.Content()}{content.PlatformClause()})\nWITH (LANGUAGE = {Plain(language)});";
    }

    /// <summary>A library's content replaced (a newer version of the package); a private library is named with its owner.</summary>
    public static string UpdateLibrary(string name, string language, ExternalContent content, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return $"ALTER EXTERNAL LIBRARY {TSql.Name(name)}{Owner(owner)}\nSET ({content.Content()}{content.PlatformClause()})\nWITH (LANGUAGE = {Plain(language)});";
    }

    public static string DropLibrary(string name, string? owner = null) => $"DROP EXTERNAL LIBRARY {TSql.Name(name)}{Owner(owner)};";

    private static string Owner(string? owner) => string.IsNullOrEmpty(owner) ? string.Empty : $" AUTHORIZATION {TSql.Name(owner)}";

    /// <summary>
    /// A language extension (SQL Server 2019+): its archive, the library in it that the server loads, and what the
    /// extension is given (parameters, environment variables).
    /// </summary>
    public static string AddLanguage(string name, ExternalContent content, string fileName, string parameters = "", string environment = "") =>
        $"CREATE EXTERNAL LANGUAGE {TSql.Name(name)}\nFROM ({LanguageFile(content, fileName, parameters, environment)});";

    /// <summary>A language extension's file replaced (for its platform).</summary>
    public static string UpdateLanguage(string name, ExternalContent content, string fileName, string parameters = "", string environment = "") =>
        $"ALTER EXTERNAL LANGUAGE {TSql.Name(name)}\nSET ({LanguageFile(content, fileName, parameters, environment)});";

    public static string DropLanguage(string name) => $"DROP EXTERNAL LANGUAGE {TSql.Name(name)};";

    private static string LanguageFile(ExternalContent content, string fileName, string parameters, string environment)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(environment);
        var file = new StringBuilder($"{content.Content()}, FILE_NAME = {Plain(fileName)}{content.PlatformClause()}");
        if (parameters.Length > 0)
        {
            file.Append(CultureInfo.InvariantCulture, $", PARAMETERS = {Plain(parameters)}");
        }

        if (environment.Length > 0)
        {
            file.Append(CultureInfo.InvariantCulture, $", ENVIRONMENT_VARIABLES = {Plain(environment)}");
        }

        return file.ToString();
    }

    /// <summary>
    /// A model file kept in a table of models (name, model, when it came): the table made when it is missing, the
    /// model replaced when the name is taken. A server path is read by the server (OPENROWSET BULK).
    /// </summary>
    public static IReadOnlyList<string> ImportModel(string table, string name, ExternalContent model)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(model);
        var value = model.Bytes is null && model.LocalFile is null
            ? $"(SELECT BulkColumn FROM OPENROWSET(BULK {TSql.Literal(model.ServerPath ?? string.Empty)}, SINGLE_BLOB) AS f)"
            : model.Value();
        return
        [
            $"IF OBJECT_ID({TSql.Literal(table)}, N'U') IS NULL\n  CREATE TABLE {table} (name nvarchar(128) NOT NULL PRIMARY KEY, model varbinary(max) NOT NULL, imported datetime2 NOT NULL DEFAULT SYSUTCDATETIME());",
            $"DELETE FROM {table} WHERE name = {TSql.Literal(name)};\nINSERT INTO {table} (name, model) VALUES ({TSql.Literal(name)}, {value});",
        ];
    }

    /// <summary>
    /// Rows of a query scored by a model PREDICT runs inside the engine: the model from a query that returns it, the
    /// data's columns and the model's outputs (<paramref name="outputs"/>, "score float") side by side. PREDICT takes a
    /// table source, not a subquery, so the rows come through a common table expression. RUNTIME = ONNX is only
    /// known to Azure SQL Managed Instance and Azure SQL Edge (SQL Server rejects its syntax).
    /// </summary>
    public static string Predict(string modelQuery, string data, string outputs, string runtime = "")
    {
        ArgumentNullException.ThrowIfNull(modelQuery);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(runtime);
        var with = runtime.Length == 0 ? string.Empty : $", RUNTIME = {runtime}";
        return $"DECLARE @model varbinary(max) = ({modelQuery.Trim().TrimEnd(';')});\n" +
            $"WITH data AS ({data.Trim().TrimEnd(';')})\nSELECT d.*, p.* FROM PREDICT(MODEL = @model, DATA = data AS d{with}) WITH ({outputs}) AS p;";
    }

    /// <summary>What the external runtimes did: requests running now and the scripts run per language.</summary>
    public const string StatisticsQuery = """
        SELECT s.language, s.counter_name AS counter, s.counter_value AS value FROM sys.dm_external_script_execution_stats s
        WHERE s.counter_value > 0 ORDER BY s.language, s.counter_name
        """;

    /// <summary>A language or file name as the DDL takes it: a quoted string.</summary>
    private static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}
