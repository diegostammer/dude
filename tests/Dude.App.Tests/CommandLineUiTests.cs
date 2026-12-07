using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Cli;
using Dude.Core.Instance;
using Dude.Core.Platform;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The command line end to end: a second launch of DUDE hands its arguments to the running window (through the real
/// single-instance channel), which connects ad hoc or saved data sources, opens consoles, files and dude:// links, closes
/// tabs, disconnects, comes to the front and exits.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class CommandLineUiTests(PostgresUi pg)
{
    /// <summary>Launches "dude" again with <paramref name="args"/>: they reach the running instance.</summary>
    private static void Launch(string folder, params string[] args)
    {
        using var second = SingleInstance.Acquire(folder, args);
        second.IsPrimary.ShouldBeFalse("DUDE is already running");
    }

    [AvaloniaFact]
    [Feature("PLAT-0025", "PLAT-0026", "PLAT-0023", "PLAT-0040")]
    public async Task A_second_launch_controls_the_running_window()
    {
        using var h = new Harness();
        var folder = Path.Combine(h.Root, "instance");
        using var primary = SingleInstance.Acquire(folder, []);
        primary.IsPrimary.ShouldBeTrue();
        var focused = 0;
        h.ViewModel.FocusRequested += (_, _) => focused++;
        h.ViewModel.AttachCommandLine(new CommandLineOptions(), primary);
        var shop = pg.Add(h);

        // An ad-hoc connection, not saved, with a console.
        Launch(folder, "--connect", $"host={pg.Host}|port={pg.Port}|database=shop|user=dude|password={PostgresUi.Password}|ssl=disable|name=CLI Shop|console=true");
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { Source.Name: "CLI Shop" }, "the console of the ad-hoc connection");
        var temporary = h.Services.DataSources.All.Single(s => s.Name == "CLI Shop");
        temporary.Tags.ShouldContain(CommandLineConnections.TemporaryTag);
        await Until(() => h.Services.Connections.IsConnected(temporary.Id), "the connection");

        // A saved data source with a switch that changes it: a copy for this run, connected to another database.
        Launch(folder, "--data-source", "shop", "--database", "postgres", "--console");
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { Source.Name: "Shop (command line)" }, "the console of the changed copy");
        h.Services.DataSources.All.Single(s => s.Name == "Shop (command line)").Database.ShouldBe("postgres");
        Launch(folder, "--data-source", "Shop");
        await Until(() => h.Services.Connections.IsConnected(shop.Id), "the saved data source to connect");

        // Links and files.
        var file = Path.Combine(h.Root, "query.sql");
        await File.WriteAllTextAsync(file, "SELECT 1;", TestContext.Current.CancellationToken);
        Launch(folder, "dude://open?path=" + Uri.EscapeDataString(file));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: var p } && p == file, "the file from the link");
        Launch(folder, "dude://connect?host=" + pg.Host + "&port=" + pg.Port + "&database=shop&user=dude&ssl=disable&name=Linked&save=true");
        await Until(() => h.Services.DataSources.All.Any(s => s.Name == "Linked"), "the data source from the link");
        h.Services.DataSources.All.Single(s => s.Name == "Linked").Tags.ShouldNotContain(CommandLineConnections.TemporaryTag);

        // Window control: front, close tabs, disconnect; mistakes are reported.
        Launch(folder, "--focus");
        Launch(folder);
        await Until(() => focused == 2, "the window to come forward twice");
        Launch(folder, "--close-tabs");
        await Until(() => h.ViewModel.Factory.OpenDocuments.Count == 0, "every tab to close");
        Launch(folder, "--disconnect-all");
        await Until(() => h.Services.Connections.Open.Count == 0, "every connection to close");
        Launch(folder, "--bogus");
        Launch(folder, "--data-source", "Nowhere");
        Launch(folder, "dude://nowhere");
        await Until(() => h.Services.Notifications.History.Count(n => n.Group == "command-line") >= 3, "the errors");

        // The next start forgets the ad-hoc data source that was not saved.
        using (var next = new Harness(paths: _ => AppPaths.Resolve(new HostPlatform(), h.Root)))
        {
            next.Services.DataSources.All.Select(s => s.Name).ShouldBe(["Shop", "Linked"], ignoreOrder: true);
        }

        // Exiting.
        var closed = false;
        h.Window.Closed += (_, _) => closed = true;
        Launch(folder, "--quit");
        await Until(() => closed, "the window to close");
    }

    [AvaloniaFact]
    [Feature("PLAT-0025")]
    public async Task The_start_up_command_line_is_carried_out_too()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "start.sql");
        await File.WriteAllTextAsync(file, "SELECT 2;", TestContext.Current.CancellationToken);
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse([file]).Options, null);
        await Until(() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: var p } && p == file, "the start-up file");
    }
    [AvaloniaFact]
    [Feature("PLAT-0025")]
    public async Task A_connection_asked_for_on_the_command_line_can_be_confirmed_first()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Path.Combine(h.Root, "instance");
        using var primary = SingleInstance.Acquire(folder, []);
        h.ViewModel.AttachCommandLine(new CommandLineOptions(), primary);
        var shop = pg.Add(h);
        h.Services.Settings.Current.Connectivity.ConfirmCommandLineConnections = true;

        // Declined: nothing connects.
        Launch(folder, "--data-source", "Shop");
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        h.ViewModel.Confirm.Message.ShouldBe(Loc.Instance.Format("CommandLine.ConfirmConnect", "Shop", Dude.App.ViewModels.ConnectionTiles.Detail(shop), "shop"));
        u.Click(u.Find<Avalonia.Controls.Button>("ConfirmNo"));
        await Until(() => !h.ViewModel.Confirm.IsOpen, "the answer");
        h.Services.Connections.IsConnected(shop.Id).ShouldBeFalse();

        // Accepted: it connects.
        Launch(folder, "--data-source", "Shop");
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question again");
        u.Click(u.Find<Avalonia.Controls.Button>("ConfirmYes"));
        await Until(() => h.Services.Connections.IsConnected(shop.Id), "the confirmed connection");

        // A data source with no database of its own is asked about too.
        var bare = h.Services.DataSources.Save(shop with { Id = Guid.NewGuid(), Name = "Bare", Database = null });
        Launch(folder, "--data-source", "Bare");
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about the bare data source");
        h.ViewModel.Confirm.Message.ShouldBe(Loc.Instance.Format("CommandLine.ConfirmConnect", "Bare", Dude.App.ViewModels.ConnectionTiles.Detail(bare), string.Empty));
        u.Click(u.Find<Avalonia.Controls.Button>("ConfirmNo"));
        await Until(() => !h.ViewModel.Confirm.IsOpen, "the second answer");
    }

    [AvaloniaFact]
    public async Task A_window_model_without_a_window_takes_focus_and_disconnect_requests_quietly()
    {
        using var h = new Harness();
        var lone = new MainWindowViewModel(h.Services);
        lone.AttachCommandLine(CommandLineParser.Parse(["--focus", "--disconnect-all"]).Options, null);
        await Until(() => true, "the request");
        lone.Factory.Explorer.Roots.ShouldBeEmpty();

        // Twice more, with data sources in the explorer: each is marked disconnected.
        h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "One", DriverId = "postgresql", Host = "127.0.0.1", Port = 1 });
        var options = CommandLineParser.Parse(["--disconnect-all"]).Options!;
        await h.ViewModel.HandleCommandLineAsync(options);
        await h.ViewModel.HandleCommandLineAsync(options);
        h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().ShouldAllBe(n => !n.IsConnected);
    }
}
