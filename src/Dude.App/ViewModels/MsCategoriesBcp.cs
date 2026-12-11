using Dude.App.Localization;
using Dude.Sdk.Backup;
using Dude.Tools.Backup;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// The bcp utility from the administration tab: a table (or view) exported to a data file, a query's rows exported, and
/// a data file imported into a table, with bcp's data formats, format files (used, or written first as XML or not),
/// terminators, row ranges, an error file, batch size, load hints and the identity and NULL options. bcp runs where the
/// other native tools run: on this computer, in a Docker container (the file copied out of or into it when asked) or in
/// WSL. The form shows the command lines; the password goes to bcp's standard input, never onto them.
/// </summary>
public static partial class MsCategories
{
    /// <summary>Where bcp runs, as the user reads it.</summary>
    private static IReadOnlyList<(ToolHost Host, string Label)> BcpHosts =>
        [(ToolHost.Local, Loc.Instance["Backup.Host.Local"]), (ToolHost.Docker, Loc.Instance["Backup.Host.Docker"]), (ToolHost.Wsl, Loc.Instance["Backup.Host.Wsl"])];

    /// <summary>The form of a bcp run: a table exported (Out) or imported (In), or a query exported (QueryOut).</summary>
    internal static MsTask BcpForm(MsAdminViewModel vm, BcpDirection direction, string? table)
    {
        var host = vm.Source.Host is { Length: > 0 } name ? SqlServerTools.ServerOf(name, vm.Source.Port) : "localhost";
        var database = vm.Database ?? "master";
        var file = direction == BcpDirection.QueryOut ? "query.dat" : $"{table}.dat";
        var export = direction != BcpDirection.In;
        bool Docker(MsTask t) => t["run_in"] == BcpHosts[1].Label;
        bool Character(MsTask t) => t["format"] is "-c" or "-w" && t["format_file"].Length == 0;
        return new MsTask(string.Empty, database, t => BcpPlan(t, direction, table, database, vm.OnWindows, user: vm.Source.User ?? string.Empty, password: null).Select(p => p.Text),
        [
            Choice("run_in", "Backup.RunIn", BcpHosts.Select(h => h.Label)),
            Text("folder", "Backup.ToolsFolder"),
            Text("container", "Backup.Container").When(Docker),
            Text("distribution", "Backup.Distribution").When(t => t["run_in"] == BcpHosts[2].Label),
            Text("server", "Backup.ToolHost", host),
            Check("trust", "-u", true),
            .. direction == BcpDirection.QueryOut ? [Lines("query", "Ms.F.Query", $"SELECT * FROM {Qualified(table ?? "dbo.t")}")] : Array.Empty<MsField>(),
            Text("file", "Backup.File", file),
            Text("copy", export ? "Backup.CopyOut" : "Restore.CopyIn").When(Docker),
            Choice("format", "Ms.F.BcpFormat", Bcp.Formats).When(t => t["format_file"].Length == 0 || (direction == BcpDirection.Out && t.On("make_format"))),
            Text("format_file", "-f format_file"),
            .. direction == BcpDirection.Out ? [Check("make_format", "Ms.F.BcpMakeFormat").When(t => t["format_file"].Length > 0), Check("xml", "-x").When(t => t.On("make_format") && t["format_file"].Length > 0)] : Array.Empty<MsField>(),
            Text("field_term", "-t field_term").When(Character),
            Text("row_term", "-r row_term").When(Character),
            Text("first", "-F first_row"),
            Text("last", "-L last_row"),
            Text("max_errors", "-m max_errors"),
            Text("error_file", "-e err_file"),
            .. export ? Array.Empty<MsField>() :
            [
                Text("batch", "-b batch_size"),
                Check("identity", "-E"),
                Check("nulls", "-k"),
                Text("hints", "-h \"load hints\""),
            ],
            Text("code_page", "-C code_page"),
        ])
        {
            Hint = Loc.Instance["Ms.H.Bcp"],
            Execute = admin => RunBcpAsync(admin, direction, table, database),
        };
    }

    /// <summary>A step of a bcp run: the process, and its line as the form shows it.</summary>
    internal sealed record BcpStep(ProcessPlan Plan, string Text, string Program);

    /// <summary>
    /// The processes of a run, in order: a format file written first (when asked), bcp itself, and a docker cp of the
    /// data file out of the container after an export or into it before an import (when a path on this computer is given).
    /// </summary>
    internal static IReadOnlyList<BcpStep> BcpPlan(MsTask t, BcpDirection direction, string? table, string database, bool windows, string user, string? password)
    {
        var location = new ToolLocation
        {
            Host = BcpHosts.First(h => h.Label == t["run_in"]).Host,
            Folder = t["folder"],
            Container = t["container"],
            Distribution = t["distribution"],
        };
        int? Count(string key) => t[key].Length > 0 ? Number(t[key], 0) : null;
        string? Optional(string key) => t[key].Length > 0 ? t[key] : null;
        var source = direction == BcpDirection.QueryOut ? t["query"].ReplaceLineEndings(" ") : $"{Q(database)}.{Qualified(table!)}";
        var options = new BcpOptions
        {
            Source = source,
            Direction = direction,
            DataFile = t["file"],
            Format = t["format"],
            FormatFile = Optional("format_file"),
            FieldTerminator = t.Field("field_term").IsShown ? Optional("field_term") : null,
            RowTerminator = t.Field("row_term").IsShown ? Optional("row_term") : null,
            FirstRow = Count("first"),
            LastRow = Count("last"),
            MaxErrors = Count("max_errors"),
            ErrorFile = Optional("error_file"),
            BatchSize = direction == BcpDirection.In ? Count("batch") : null,
            KeepIdentity = direction == BcpDirection.In && t.On("identity"),
            KeepNulls = direction == BcpDirection.In && t.On("nulls"),
            Hints = direction == BcpDirection.In ? Optional("hints") : null,
            CodePage = Optional("code_page"),
            Server = t["server"],
            User = user,
            Database = direction == BcpDirection.QueryOut ? database : null,
            TrustServerCertificate = t.On("trust"),
            OnWindows = windows && location.Host == ToolHost.Local,
        };
        if (t["file"].Length == 0 || t["server"].Length == 0 || source.Trim().Length == 0)
        {
            return [];
        }

        BcpStep Step(NativeCommand command) => new(NativeTools.Plan(command with { Input = password }, location, windows), NativeTools.Render(command, location, windows), command.Tool);
        BcpStep Copy(string from, string to) { var plan = NativeTools.DockerCopy(from, to); return new(plan, "docker " + CommandLine.Join(plan.Arguments, windows), "docker"); }
        var copy = location.Host == ToolHost.Docker && t["copy"].Length > 0 ? t["copy"] : null;
        var steps = new List<BcpStep>();
        if (copy is not null && direction == BcpDirection.In)
        {
            steps.Add(Copy(copy, $"{t["container"]}:{t["file"]}"));
        }

        if (direction == BcpDirection.Out && t.On("make_format") && t["format_file"].Length > 0)
        {
            steps.Add(Step(Bcp.Command(options with { Direction = BcpDirection.Format, DataFile = t["format_file"], XmlFormat = t.On("xml"), FormatFile = null, Database = null }, password)));
        }

        steps.Add(Step(Bcp.Command(options, password)));
        if (copy is not null && direction != BcpDirection.In)
        {
            steps.Add(Copy($"{t["container"]}:{t["file"]}", copy));
        }

        return steps;
    }

    /// <summary>The login bcp gives with -U: none with Windows authentication (bcp then uses -T).</summary>
    internal static string BcpUser(SqlConnectionStringBuilder login) => login.IntegratedSecurity ? string.Empty : login.UserID;

    /// <summary>Runs the steps with the data source's login, the output shown as the run's result; bcp's errors stop it.</summary>
    private static async Task RunBcpAsync(MsAdminViewModel admin, BcpDirection direction, string? table, string database)
    {
        var lines = new List<string>();
        try
        {
            await admin.WithConnectionAsync(database, async connection =>
            {
                var login = new SqlConnectionStringBuilder(connection);
                foreach (var step in BcpPlan(admin.Task!, direction, table, database, admin.OnWindows, BcpUser(login), login.Password))
                {
                    lines.Add("$ " + step.Text);
                    var code = await admin.RunProcess(step.Plan, line => lines.Add(line)).ConfigureAwait(true);
                    // bcp reports a refused login or statement, and arguments it does not take (with its usage), and still exits with 0.
                    if (code != 0 || lines.Exists(l => l.StartsWith("Error = ", StringComparison.Ordinal) || l.StartsWith("usage: ", StringComparison.Ordinal)))
                    {
                        throw new InvalidOperationException(Loc.Instance.Format("Backup.ToolFailed", step.Program, code));
                    }
                }

                return lines.Count;
            }).ConfigureAwait(true);
        }
        finally
        {
            admin.ShowOutput(lines);
        }
    }
}
