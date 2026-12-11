using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Data virtualization (PolyBase) in the SQL Server administration tab: the external data sources, file formats,
/// external tables and database scoped credentials of a database; the data virtualization wizard (a source over object
/// storage or another database, the credential it signs in with, and a first external table with its file format),
/// its script shown before it runs; external tables previewed and files queried in place; PolyBase switched on or off.
/// </summary>
public static partial class MsCategories
{
    private const string FileSources = "SELECT name FROM sys.external_data_sources WHERE location LIKE 's3://%' OR location LIKE 'abs://%' OR location LIKE 'adls://%' ORDER BY name";

    private const string ScopedCredentials = "SELECT name FROM sys.database_scoped_credentials ORDER BY name";

    private const string FileFormats = "SELECT name FROM sys.external_file_formats ORDER BY name";

    private const string HasMasterKey = "SELECT COUNT(*) FROM sys.symmetric_keys WHERE name = N'##MS_DatabaseMasterKey##'";

    private static IEnumerable<MsCategory> VirtualizationCategories() =>
    [
        new("external-data-sources", true, """
            SELECT s.name, s.location, ISNULL(c.name, '') AS credential
            FROM sys.external_data_sources s LEFT JOIN sys.database_scoped_credentials c ON c.credential_id = s.credential_id ORDER BY s.name
            """)
        {
            MinMajor = 15,
            New = VirtualizationWizard,
            Actions =
            [
                new("Ms.A.NewExternalTable") { Form = ExternalTable },
                Drop with { Run = (_, r) => [DataVirtualization.DropDataSource(r.Name)] },
            ],
            Tools =
            [
                new MsTool("Ms.A.PolyBase") { Form = PolyBase },
                new MsTool("Ms.A.QueryFiles") { Form = QueryFiles },
            ],
        },
        new("external-tables", true, """
            SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name) AS name, s.name AS source, t.location, ISNULL(f.name, '') AS file_format
            FROM sys.external_tables t JOIN sys.external_data_sources s ON s.data_source_id = t.data_source_id
            LEFT JOIN sys.external_file_formats f ON f.file_format_id = t.file_format_id ORDER BY 1
            """)
        {
            MinMajor = 15,
            Actions =
            [
                new("Ms.A.Preview") { Query = (_, r) => DataVirtualization.Preview(Qualified(r.Name)) },
                Drop with { Run = (_, r) => [DataVirtualization.DropTable(Qualified(r.Name))] },
            ],
        },
        new("external-file-formats", true, """
            SELECT name, format_type, ISNULL(field_terminator, '') AS field_terminator, ISNULL(string_delimiter, '') AS string_delimiter,
              CASE WHEN first_row > 1 THEN CONCAT('FIRST_ROW ', first_row) ELSE '' END AS first_row
            FROM sys.external_file_formats ORDER BY name
            """)
        {
            MinMajor = 15,
            New = vm => Task.FromResult(new MsTask(string.Empty, vm.Database, t => t["name"].Length == 0 ? [] : [FormatOf(t, t["name"])],
                [Text("name", "DataSource.Name"), .. FormatFields(t => true)])),
            Actions = [Drop with { Run = (_, r) => [DataVirtualization.DropFileFormat(r.Name)] }],
        },
        new("database-credentials", true, "SELECT name, credential_identity AS [identity] FROM sys.database_scoped_credentials ORDER BY name")
        {
            MinMajor = 15,
            Actions = [Drop with { Run = (_, r) => [DataVirtualization.DropCredential(r.Name)] }],
        },
    ];

    /// <summary>The fields of a new delimited text or Parquet file format, shown when <paramref name="shown"/> holds.</summary>
    private static MsField[] FormatFields(Func<MsTask, bool> shown) =>
    [
        Choice("formatType", "FORMAT_TYPE", DataVirtualization.FormatTypes).When(shown),
        Text("terminator", "FIELD_TERMINATOR", ",").When(t => shown(t) && t["formatType"] == "DELIMITEDTEXT"),
        Text("delimiter", "STRING_DELIMITER").When(t => shown(t) && t["formatType"] == "DELIMITEDTEXT"),
        Text("firstRow", "FIRST_ROW", "1").When(t => shown(t) && t["formatType"] == "DELIMITEDTEXT"),
    ];

    private static string FormatOf(MsTask t, string name) =>
        DataVirtualization.FileFormat(name, t["formatType"], t.Field("terminator").Text, t["delimiter"], Number(t["firstRow"], 1));

    /// <summary>The table fields: its name, columns and place in the source, and over files the format (one of the database's or a new one).</summary>
    private static MsField[] TableFields(Func<MsTask, bool> files, IEnumerable<string> formats, bool optional)
    {
        Func<MsTask, bool> table = optional ? t => t["table"].Length > 0 : _ => true;
        return
        [
            Text("table", "Ms.F.ExternalTable"),
            Text("columns", "Ms.F.Columns", "id int, name nvarchar(100)").When(table),
            Text("location", "Ms.F.RemoteLocation").When(table),
            Choice("format", "FILE_FORMAT", [Loc.Instance["Ms.F.NewFileFormat"], .. formats]).When(t => table(t) && files(t)),
            .. FormatFields(t => table(t) && files(t) && t["format"] == Loc.Instance["Ms.F.NewFileFormat"]),
        ];
    }

    /// <summary>The CREATE EXTERNAL TABLE of the form (with its new file format first), or nothing while a part is missing.</summary>
    private static IEnumerable<string> TableOf(MsTask t, string source, bool files)
    {
        if (t["table"].Length == 0 || t["columns"].Length == 0 || t["location"].Length == 0)
        {
            return [];
        }

        var newFormat = files && t["format"] == Loc.Instance["Ms.F.NewFileFormat"];
        var format = !files ? null : newFormat ? source + "_format" : t["format"];
        return [.. newFormat ? [FormatOf(t, format!)] : Array.Empty<string>(), DataVirtualization.Table(Qualified(t["table"]), t["columns"], t["location"], source, format)];
    }

    /// <summary>
    /// The data virtualization wizard: the kind of source and its address, the credential (one of the database's, a
    /// new one with the master key it needs, or none), a database source's connection options and pushdown, and a first
    /// external table.
    /// </summary>
    private static async Task<MsTask> VirtualizationWizard(MsAdminViewModel vm)
    {
        var kinds = DataVirtualization.KindsFor(vm.Major).Select(k => k.Name).ToList();
        var credentials = await vm.NamesAsync(ScopedCredentials, vm.Database).ConfigureAwait(true);
        var formats = await vm.NamesAsync(FileFormats, vm.Database).ConfigureAwait(true);
        var hasKey = await vm.ValueAsync(HasMasterKey, vm.Database).ConfigureAwait(true) != "0";
        var newCredential = Loc.Instance["Ms.F.NewCredential"];
        bool Files(MsTask t) => DataVirtualization.Kind(t["kind"]).Files;
        bool NewCredential(MsTask t) => t["credential"] == newCredential;
        return new MsTask(string.Empty, vm.Database, t =>
        {
            var name = t["name"];
            if (name.Length == 0 || t["address"].Length == 0 || (NewCredential(t) && (t["identity"].Length == 0 || t["secret"].Length == 0 || (!hasKey && t["masterKey"].Length == 0))))
            {
                return [];
            }

            var kind = DataVirtualization.Kind(t["kind"]);
            var credential = NewCredential(t) ? name + "_credential" : t["credential"];
            return
            [
                .. NewCredential(t) && !hasKey ? [DataVirtualization.MasterKey(t.Field("masterKey").Text)] : Array.Empty<string>(),
                .. NewCredential(t) ? [DataVirtualization.Credential(credential, t["identity"], t.Field("secret").Text)] : Array.Empty<string>(),
                DataVirtualization.DataSource(name, kind, t["address"], credential, t["options"], t.On("pushdown")),
                .. TableOf(t, name, kind.Files),
            ];
        },
        [
            Choice("kind", "Ms.F.SourceKind", kinds),
            Text("name", "DataSource.Name"),
            Text("address", "Ms.F.Address"),
            Choice("credential", "CREDENTIAL", [newCredential, .. credentials, string.Empty], newCredential),
            Text("identity", "IDENTITY", DataVirtualization.Kinds[0].Identity).When(NewCredential),
            Secret("secret", "SECRET").When(NewCredential),
            Secret("masterKey", "Ms.F.MasterKeyPassword").When(t => NewCredential(t) && !hasKey),
            Text("options", "CONNECTION_OPTIONS").When(t => !Files(t)),
            Check("pushdown", "PUSHDOWN", true).When(t => !Files(t)),
            .. TableFields(Files, formats, optional: true),
        ])
        {
            Hint = Loc.Instance["Ms.H.Virtualization"],
        };
    }

    /// <summary>A new external table over an existing source.</summary>
    private static async Task<MsTask> ExternalTable(MsAdminViewModel vm, MsRow row)
    {
        var formats = await vm.NamesAsync(FileFormats, vm.Database).ConfigureAwait(true);
        var files = DataVirtualization.Kinds.Any(k => k.Files && row["location"].StartsWith(k.Prefix, StringComparison.OrdinalIgnoreCase));
        return new MsTask(string.Empty, vm.Database, t => TableOf(t, row.Name, files), TableFields(_ => files, formats, optional: false))
        {
            Hint = Loc.Instance["Ms.H.Virtualization"],
        };
    }

    /// <summary>PolyBase switched on or off for the server.</summary>
    private static async Task<MsTask> PolyBase(MsAdminViewModel vm)
    {
        var state = await vm.TableAsync(DataVirtualization.StateQuery, "master").ConfigureAwait(true);
        var on = state.Rows[0][1] == "1";
        return new MsTask(string.Empty, "master", t => t.On("enabled") == on ? [] : [DataVirtualization.Enable(t.On("enabled"))], Check("enabled", "Ms.F.PolyBaseEnabled", on))
        {
            Hint = Loc.Instance.Format("Ms.H.PolyBase", Loc.Instance["Common." + state.Rows[0][0]]),
        };
    }

    /// <summary>Files of an object storage source read in place with OPENROWSET.</summary>
    private static async Task<MsTask> QueryFiles(MsAdminViewModel vm)
    {
        var sources = await vm.NamesAsync(FileSources, vm.Database).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => t["source"].Length == 0 || t["path"].Length == 0 ? []
            : [DataVirtualization.OpenRowset(t["source"], t["path"], t["format"], Number(t["firstRow"], 1), t["columns"])],
            Choice("source", "DATA_SOURCE", sources),
            Text("path", "BULK"),
            Choice("format", "FORMAT", ["CSV", "PARQUET"]),
            Text("firstRow", "FIRSTROW", "1").When(t => t["format"] == "CSV"),
            Text("columns", "WITH"))
        {
            IsQuery = true,
            Hint = Loc.Instance["Ms.H.QueryFiles"],
        };
    }
}
