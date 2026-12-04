using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Dude.App.ViewModels;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Bundled system catalog metadata and the psql client in a tab, end to end on a real server.</summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerCatalogUiTests(PostgresUi pg)
{
    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            Harness.Pump();
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    private static Task Reloaded(Harness h, DataSourceNode source) =>
        Until(() => source is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "sales"), "the reload");

    [AvaloniaFact]
    [Feature("EXPL-0036")]
    public async Task System_catalogs_can_come_from_the_bundled_metadata()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        var source = await u.ExpandSource(h, "Shop");
        source.Model!.Find(ObjectKind.Schema, "pg_catalog").ShouldBeNull("system schemas are not read while hidden");

        // Hidden, the bundled catalog is still known (completion uses it).
        ViewOption(u, T("Explorer.Advanced"), T("Explorer.Bundled"), "pg_catalog");
        h.Services.Settings.Current.Explorer.BundledCatalogs.ShouldBe(["pg_catalog"]);
        await Reloaded(h, source);
        var catalog = source.Model!.Find(ObjectKind.Schema, "pg_catalog").ShouldNotBeNull();
        catalog.Properties[BundledCatalogs.Marker].ShouldBe(BundledCatalogs.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        catalog.Find(ObjectKind.Table, "pg_class")!.Find(ObjectKind.Column, "relname").ShouldNotBeNull();
        catalog.Find(ObjectKind.Function, "now").ShouldNotBeNull();
        h.Nodes().Any(n => n.Label == "pg_catalog").ShouldBeFalse();

        // Shown, the bundled one replaces what the server would tell; the other catalog is read.
        u.Click(u.Find<ToggleButton>(T("Explorer.ShowSystem")));
        await Until(() => source is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "pg_catalog"), "the system schemas");
        source.Model!.Find(ObjectKind.Schema, "pg_catalog")!.Properties.ContainsKey(BundledCatalogs.Marker).ShouldBeTrue();
        source.Model.Find(ObjectKind.Schema, "pg_catalog")!.Find(ObjectKind.Table, "pg_class")!.Id.ShouldBeNull();
        var information = source.Model.Find(ObjectKind.Schema, "information_schema")!;
        information.Properties.ContainsKey(BundledCatalogs.Marker).ShouldBeFalse();
        information.Find(ObjectKind.View, "tables")!.Id.ShouldNotBeNull();
        h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "pg_catalog").ToolTip.ShouldContain(Dude.App.Localization.Loc.Instance.Format("Explorer.BundledFrom", BundledCatalogs.Version));
        h.Screenshot("explorer-bundled-catalog");

        ViewOption(u, T("Explorer.Advanced"), T("Explorer.Bundled"), "information_schema");
        await Until(() => source is { IsLoading: false } && source.Model?.Find(ObjectKind.Schema, "information_schema")?.Properties.ContainsKey(BundledCatalogs.Marker) == true, "both bundled");
        ViewOption(u, T("Explorer.Advanced"), T("Explorer.Bundled"), "information_schema");
        await Until(() => source is { IsLoading: false } && source.Model?.Find(ObjectKind.Schema, "information_schema")?.Properties.ContainsKey(BundledCatalogs.Marker) == false, "one bundled");
        ViewOption(u, T("Explorer.Advanced"), T("Explorer.Bundled"), "pg_catalog");
        await Until(() => source is { IsLoading: false } && source.Model?.Find(ObjectKind.Schema, "pg_catalog")?.Find(ObjectKind.Table, "pg_class")?.Id is not null, "the catalog read from the server");
        h.Services.Settings.Current.Explorer.BundledCatalogs.ShouldBeEmpty();
        u.Click(u.Find<ToggleButton>(T("Explorer.ShowSystem")));
        await Until(() => source is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "pg_catalog"), "system schemas hidden again");
    }

    [AvaloniaFact]
    [Feature("EXPL-0183")]
    public async Task Psql_runs_for_a_data_source_in_a_tab()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "the stand-in for psql is a shell script");
        // A stand-in for psql: it notes how it was started and runs the server's own psql in its container.
        var container = (await Run("docker", "ps", "--format", "{{.Names}} {{.Ports}}")).Split('\n')
            .First(l => l.Contains($":{pg.Port}->", StringComparison.Ordinal)).Split(' ')[0];
        container.ShouldStartWith("dude-test-");
        var dir = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "psql", Guid.NewGuid().ToString("N"))).FullName;
        var script = Path.Combine(dir, "psql");
        await File.WriteAllTextAsync(script, $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{dir}/args.txt"
            printf '%s' "$PGPASSWORD" > "{dir}/password.txt"
            exec docker exec -i {container} psql -X -U dude -d shop
            """.Replace("\r", string.Empty, StringComparison.Ordinal), TestContext.Current.CancellationToken);
#pragma warning disable CA1416 // skipped on Windows above
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416

        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        h.Services.Settings.Current.Explorer.PsqlPath = Path.Combine(dir, "missing");

        // A program that is not there says so; the tab asks for the right one.
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Cli.Open"));
        var cli = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CliConsoleViewModel>();
        cli.IsRunning.ShouldBeFalse();
        cli.Output.ShouldContain(Path.Combine(dir, "missing"));
        u.Click(u.Find<Button>(T("Cli.Program")));
        u.Answer(script);
        h.Services.Settings.Current.Explorer.PsqlPath.ShouldBe(script);
        u.Click(u.Find<Button>(T("Cli.Start")));
        await Until(() => cli.IsRunning, "psql to start");
        u.TypeInto(u.Find<TextBox>(T("Cli.Input")), "select 40 + 2 as answer;");
        u.Press(PhysicalKey.Enter);
        await Until(() => cli.Output.Contains("42", StringComparison.Ordinal), "the answer");
        (await File.ReadAllLinesAsync(Path.Combine(dir, "args.txt"), TestContext.Current.CancellationToken))
            .ShouldBe(["-X", "-h", pg.Host, "-p", pg.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "-U", "dude", "-d", "shop"]);
        (await File.ReadAllTextAsync(Path.Combine(dir, "password.txt"), TestContext.Current.CancellationToken)).ShouldBe(PostgresUi.Password);
        h.Screenshot("explorer-psql");
        u.Click(u.Find<TextBox>(T("Cli.Output")));
        u.Press(PhysicalKey.A, RawInputModifiers.Control);
        u.Find<TextBox>(T("Cli.Output")).SelectedText.ShouldContain("42", customMessage: "the output can be selected and copied");

        u.Click(u.Find<Button>(T("Cli.Stop")));
        await Until(() => !cli.IsRunning, "psql to end");
        cli.Output.ShouldContain(Dude.App.Localization.Loc.Instance.Format("Cli.Exited", 0));
        u.Click(u.Find<Button>(T("Cli.Clear")));
        cli.Output.ShouldBeEmpty();

        Directory.Delete(dir, recursive: true);
    }

    private static async Task<string> Run(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return output.Trim();
    }
}
