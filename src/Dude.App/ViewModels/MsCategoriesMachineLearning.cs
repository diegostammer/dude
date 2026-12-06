using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Machine Learning Services and language extensions in the SQL Server administration tab: the packages (external
/// libraries) and language extensions of a database, external scripts switched on or off, a script run in Python, R or
/// another language with a query's rows as input, the runtimes' statistics, model files kept in a table, and rows
/// scored by a model with PREDICT.
/// </summary>
public static partial class MsCategories
{
    /// <summary>The languages of the database: R and Python before 2019 (which has no sys.external_languages).</summary>
    private const string LanguagesQuery = """
        IF OBJECT_ID(N'sys.external_languages') IS NULL SELECT l FROM (VALUES (1, N'R'), (2, N'Python')) AS v(n, l) ORDER BY n
        ELSE EXEC (N'SELECT language FROM sys.external_languages ORDER BY external_language_id')
        """;

    private static Task<List<string>> LanguagesAsync(MsAdminViewModel vm) => vm.NamesAsync(LanguagesQuery, vm.Database);

    private static IEnumerable<MsCategory> MachineLearningCategories() =>
    [
        new("external-libraries", true, """
            SELECT l.name, l.language, l.scope_desc AS scope, ISNULL(USER_NAME(l.principal_id), '') AS owner,
              ISNULL((SELECT STRING_AGG(f.platform_desc, ', ') FROM sys.external_library_files f WHERE f.external_library_id = l.external_library_id), '') AS platforms
            FROM sys.external_libraries l ORDER BY l.name
            """)
        {
            MinMajor = 14,
            New = Library,
            Actions =
            [
                new("Ms.A.EditSubplan") { Form = (vm, r) => Task.FromResult(LibraryContent(vm, r)) },
                Drop with { Run = (_, r) => [MachineLearning.DropLibrary(r.Name, r["owner"])] },
            ],
            Tools =
            [
                new MsTool("Ms.A.ExternalScripts") { Form = ExternalScripts },
                new MsTool("Ms.A.RunScript") { Form = RunScript },
                new MsTool("Ms.A.ScriptStats") { Query = _ => MachineLearning.StatisticsQuery },
                new MsTool("Ms.A.ImportModel") { Form = vm => Task.FromResult(ImportModel(vm)) },
                new MsTool("Ms.A.Predict") { Form = vm => Task.FromResult(Predict(vm)) },
            ],
        },
        new("external-languages", true, """
            SELECT l.language AS name, CASE WHEN l.external_language_id < 65536 THEN 'BUILT-IN' ELSE 'EXTENSION' END AS kind,
              ISNULL((SELECT STRING_AGG(CONCAT(f.platform_desc COLLATE DATABASE_DEFAULT, ' ', f.file_name COLLATE DATABASE_DEFAULT), ', ') FROM sys.external_language_files f
                WHERE f.external_language_id = l.external_language_id), '') AS files
            FROM sys.external_languages l ORDER BY l.external_language_id
            """)
        {
            MinMajor = 15,
            New = vm => Task.FromResult(Language(vm, null)),
            Actions =
            [
                new("Ms.A.EditSubplan") { When = r => Is(r, "kind", "EXTENSION"), Form = (vm, r) => Task.FromResult(Language(vm, r.Name)) },
                Drop with { When = r => Is(r, "kind", "EXTENSION"), Run = (_, r) => [MachineLearning.DropLanguage(r.Name)] },
            ],
        },
    ];

    /// <summary>The file fields of a library, language or model: a file the server reads or one of this computer.</summary>
    private static MsField[] FileFields(bool platform) =>
    [
        Text("path", "Ms.F.ServerFile"),
        Text("local", "Ms.F.LocalFile"),
        .. platform ? new[] { Choice("platform", "PLATFORM", MachineLearning.Platforms) } : [],
    ];

    /// <summary>The file the form names (the local one when both are given), or null with neither.</summary>
    private static ExternalContent? FileOf(MsTask t, bool platform = true)
    {
        var p = platform ? t["platform"] : string.Empty;
        return t["local"].Length > 0 ? new ExternalContent(null, null, p, t["local"])
            : t["path"].Length > 0 ? new ExternalContent(t["path"], null, p)
            : null;
    }

    /// <summary>Runs a file form: a local file is read and its bytes sent in place of the name the script shows.</summary>
    private static async Task WithFile(MsAdminViewModel admin, Func<MsTask, ExternalContent, IEnumerable<string>> statements, bool platform = true)
    {
        var task = admin.Task!;
        await admin.ExecuteAsync(statements(task, await FileOf(task, platform)!.ReadAsync().ConfigureAwait(true)), task.Database).ConfigureAwait(true);
    }

    private static async Task<MsTask> Library(MsAdminViewModel vm)
    {
        var languages = await LanguagesAsync(vm).ConfigureAwait(true);
        var users = await vm.NamesAsync(Users, vm.Database).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => t["name"].Length == 0 || FileOf(t) is not { } file ? []
            : [MachineLearning.AddLibrary(t["name"], t["language"], file, t["owner"])],
            [Text("name", "DataSource.Name"), Choice("language", "LANGUAGE", languages, "Python"), .. FileFields(true), Choice("owner", "AUTHORIZATION", ["", .. users])])
        {
            Hint = Loc.Instance["Ms.H.ExternalFile"],
            Execute = admin => WithFile(admin, (t, f) => [MachineLearning.AddLibrary(t["name"], t["language"], f, t["owner"])]),
        };
    }

    private static MsTask LibraryContent(MsAdminViewModel vm, MsRow row)
    {
        return new MsTask(string.Empty, vm.Database, t => FileOf(t) is { } file ? [MachineLearning.UpdateLibrary(row.Name, row["language"], file, row["owner"])] : [], FileFields(true))
        {
            Hint = Loc.Instance["Ms.H.ExternalFile"],
            Execute = admin => WithFile(admin, (_, f) => [MachineLearning.UpdateLibrary(row.Name, row["language"], f, row["owner"])]),
        };
    }

    /// <summary>A new language extension (name null) or a new file of one.</summary>
    private static MsTask Language(MsAdminViewModel vm, string? name)
    {
        IEnumerable<string> Build(MsTask t, ExternalContent file)
        {
            var language = name ?? t["name"];
            return [name is null ? MachineLearning.AddLanguage(language, file, t["file"], t["parameters"], t["environment"])
                : MachineLearning.UpdateLanguage(language, file, t["file"], t["parameters"], t["environment"])];
        }

        MsField[] fields = [.. name is null ? new[] { Text("name", "DataSource.Name") } : [], .. FileFields(true),
            Text("file", "FILE_NAME"), Text("parameters", "PARAMETERS"), Text("environment", "ENVIRONMENT_VARIABLES")];
        return new MsTask(string.Empty, vm.Database, t => (name ?? t["name"]).Length == 0 || t["file"].Length == 0 || FileOf(t) is not { } file ? [] : Build(t, file), fields)
        {
            Hint = Loc.Instance["Ms.H.ExternalLanguage"],
            Execute = admin => WithFile(admin, Build),
        };
    }

    /// <summary>External scripts switched on or off for the server.</summary>
    private static async Task<MsTask> ExternalScripts(MsAdminViewModel vm)
    {
        var on = await vm.ValueAsync(MachineLearning.SettingQuery, "master").ConfigureAwait(true) == "1";
        return new MsTask(string.Empty, "master", t => t.On("enabled") == on ? [] : [MachineLearning.Enable(t.On("enabled"))], Check("enabled", "Ms.F.ExternalScripts", on))
        {
            Hint = Loc.Instance["Ms.H.ExternalScripts"],
        };
    }

    /// <summary>A script run in a language's runtime with a query's rows as its input; its output rows are shown.</summary>
    private static async Task<MsTask> RunScript(MsAdminViewModel vm)
    {
        var languages = await LanguagesAsync(vm).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => t["script"].Length == 0 ? []
            : [MachineLearning.Execute(t["language"], t["script"], t["input"], t["inputName"], t["outputName"], t["columns"])],
            Choice("language", "@language", languages, "Python"),
            Lines("script", "@script", "OutputDataSet = InputDataSet"),
            Lines("input", "@input_data_1", "SELECT 1 AS x"),
            Text("inputName", "@input_data_1_name", "InputDataSet"),
            Text("outputName", "@output_data_1_name", "OutputDataSet"),
            Text("columns", "WITH RESULT SETS", "x int"))
        {
            IsQuery = true,
            Hint = Loc.Instance["Ms.H.RunScript"],
        };
    }

    private const string ModelTable = "dbo.models";

    /// <summary>A model file kept in a table of models, by name.</summary>
    private static MsTask ImportModel(MsAdminViewModel vm)
    {
        return new MsTask(string.Empty, vm.Database, t => t["table"].Length == 0 || t["name"].Length == 0 || FileOf(t, platform: false) is not { } file ? []
            : MachineLearning.ImportModel(Qualified(t["table"]), t["name"], file),
            [Text("table", "Ms.F.ModelTable", ModelTable), Text("name", "DataSource.Name"), .. FileFields(false)])
        {
            Hint = Loc.Instance["Ms.H.ImportModel"],
            Execute = admin => WithFile(admin, (t, f) => MachineLearning.ImportModel(Qualified(t["table"]), t["name"], f), platform: false),
        };
    }

    /// <summary>The rows of a query scored by a model of a table of models.</summary>
    private static MsTask Predict(MsAdminViewModel vm) =>
        new(string.Empty, vm.Database, t => t["table"].Length == 0 || t["name"].Length == 0 || t["data"].Length == 0 || t["outputs"].Length == 0 ? []
            : [MachineLearning.Predict($"SELECT model FROM {Qualified(t["table"])} WHERE name = {S(t["name"])}", t["data"], t["outputs"], t["runtime"])],
            Text("table", "Ms.F.ModelTable", ModelTable),
            Text("name", "DataSource.Name"),
            Lines("data", "DATA"),
            Text("outputs", "WITH", "score float"),
            Choice("runtime", "RUNTIME", MachineLearning.Runtimes))
        {
            IsQuery = true,
            Hint = Loc.Instance["Ms.H.Predict"],
        };
}
