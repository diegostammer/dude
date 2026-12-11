using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Connectivity features end to end, without a database server.</summary>
public class ConnectivityUiTests
{
    [AvaloniaFact]
    [Feature("UIUX-0127")]
    public void Closing_a_second_window_gives_the_keyboard_back_to_the_first()
    {
        using var h = new Harness();
        var u = new User(h);
        u.Press(PhysicalKey.W, RawInputModifiers.Control | RawInputModifiers.Shift);
        var windows = h.ViewModel.Windows!;
        windows.Windows.Count.ShouldBe(2);
        windows.Windows[1].Activate();
        Harness.Pump();
        u.Click(u.Find<Button>(T("Cmd.OpenSettings")));
        windows.Windows[1].Close();
        Harness.Pump();
        windows.Active.ShouldBe(h.ViewModel);

        // The same after a window restored from the saved session.
        windows.SaveSession();
        var restored = windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        restored.Close();
        Harness.Pump();
        windows.Active.ShouldBe(h.ViewModel);
        u.Click(u.Find<Button>(T("Cmd.OpenSettings")));

        // Shortcuts reach the remaining window again.
        u.Press(PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("CONN-0083")]
    public void The_editor_lists_configuration_problems_and_fixes_them()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        editor.HasProblems.ShouldBeFalse();
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
        bool Shows(string text) => u.TryFind<TextBlock>(text) is not null;

        u.FillField(T("DataSource.Host"), string.Empty);
        Shows(T("Problem.NoHost")).ShouldBeTrue();
        u.FillField(T("DataSource.Host"), "db");
        Shows(T("Problem.NoHost")).ShouldBeFalse();

        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Command"));
        Shows(T("Problem.NoCommand")).ShouldBeTrue();
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Environment"));
        Shows(T("Problem.NoVariable")).ShouldBeTrue();
        u.FillField(T("DataSource.PasswordVariable"), "DUDE_SURELY_UNSET_VARIABLE");
        Shows(Dude.App.Localization.Loc.Instance.Format("Problem.VariableNotSet", "DUDE_SURELY_UNSET_VARIABLE")).ShouldBeTrue();
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));

        // TLS that nothing can verify, fixed with one click; a certificate file that does not exist.
        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.VerifyFull));
        u.Check(T("DataSource.SystemTrust"), false);
        u.FillField(T("DataSource.ClientCertificate"), "/no/such/client.crt");
        u.Tab("DataSource.TabGeneral");
        Shows(T("Problem.NothingTrusted")).ShouldBeTrue();
        Shows(Dude.App.Localization.Loc.Instance.Format("Problem.FileNotFound", "/no/such/client.crt")).ShouldBeTrue();
        h.Screenshot("81-data-source-problems");
        u.Click(T("Problem.TrustSystem"));
        editor.UseSystemTrustStore.ShouldBeTrue();
        Shows(T("Problem.NothingTrusted")).ShouldBeFalse();

        // SSH without a hop, an empty tunnel command, a proxy without host: each fixed from the panel.
        u.Tab("DataSource.TabSsh");
        u.Check(T("DataSource.SshUse"));
        u.Tab("DataSource.TabGeneral");
        u.Click(T("Ssh.AddHop"));
        editor.Network.Hops.Count.ShouldBe(1);
        u.Tab("DataSource.TabSsh");
        u.FillField(T("Ssh.Host"), "bastion");
        u.Press(PhysicalKey.Escape);
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.KeyFile));
        u.FillField(T("DataSource.SshKey"), "~/.ssh/no-such-key");
        u.Tab("DataSource.TabProxy");
        u.Check(T("Tunnel.Use"));
        u.Pick(T("Proxy.Kind"), nameof(ProxyKind.Socks5));
        u.Tab("DataSource.TabGeneral");
        Shows(Dude.App.Localization.Loc.Instance.Format("Problem.FileNotFound", "~/.ssh/no-such-key")).ShouldBeFalse("the SSH tunnel was turned off by the tunnel command");
        u.Click(T("Problem.TurnOff"));
        editor.Network.TunnelEnabled.ShouldBeFalse();
        u.Click(T("Problem.NoProxy"));
        editor.Network.ProxyKind.ShouldBe(ProxyKind.None);
        u.Tab("DataSource.TabSsh");
        u.Check(T("DataSource.SshUse"));
        u.Tab("DataSource.TabGeneral");
        Shows(Dude.App.Localization.Loc.Instance.Format("Problem.FileNotFound", "~/.ssh/no-such-key")).ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("CONN-0249")]
    public void An_ssh_tunnel_and_a_tunnel_command_exclude_each_other()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Tab("DataSource.TabSsh");
        u.Check(T("DataSource.SshUse"));
        u.Tab("DataSource.TabProxy");
        u.Check(T("Tunnel.Use"));
        editor.Network.SshEnabled.ShouldBeFalse();
        u.Tab("DataSource.TabSsh");
        u.Check(T("DataSource.SshUse"));
        editor.Network.TunnelEnabled.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("CONN-0045", "CONN-0168")]
    public void A_url_only_data_source_keeps_its_url_and_moves_the_password_out_of_it()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "by url");
        u.Pick(T("DataSource.ConnectBy"), T("DataSource.ByUrl"));
        u.TryFind<TextBox>(T("DataSource.Host")).ShouldBeNull("the server fields give way to the URL");
        u.Find<TextBlock>(T("Problem.NoUrl")).ShouldNotBeNull();
        u.FillField(T("DataSource.DatabaseUrl"), "postgresql://host:notaport/db");
        u.Find<TextBlock>(Dude.App.Localization.Loc.Instance.Format("Problem.BadUrl", editor.Problems.Single().Text[(T("Problem.BadUrl").IndexOf('{', StringComparison.Ordinal))..])).ShouldNotBeNull();
        u.FillField(T("DataSource.DatabaseUrl"), "postgresql://app:s3cret@db.example.com:6543/shop?sslmode=require&password=other&application_name=etl");
        editor.HasProblems.ShouldBeFalse();
        u.FillField(T("DataSource.User"), "app");
        u.Tab("DataSource.TabTls");
        u.Find<TextBlock>(T("DataSource.TlsFromUrl")).ShouldNotBeNull();
        u.Tab("DataSource.TabGeneral");
        h.Screenshot("82-data-source-url-only");
        u.Click(T("DataSource.Save"));

        var saved = h.Services.DataSources.All.Single();
        saved.Url.ShouldBe("postgresql://app@db.example.com:6543/shop?sslmode=require&application_name=etl");
        h.Services.Secrets.Get(saved.SecretKey).ShouldBe("other", "the password parameter wins over the user info");
        u.Click(T("DataSource.CopyUrl"));
        editor.Status.ShouldBe(T("DataSource.UrlCopied"));

        // Back to the fields: the URL is dropped.
        u.Pick(T("DataSource.ConnectBy"), T("DataSource.ByFields"));
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().Url.ShouldBeNull();
        DataSourceEditorViewModel.WithoutPassword("postgresql://h/db?password=x").ShouldBe("postgresql://h/db");
        DataSourceEditorViewModel.WithoutPassword("postgresql://h/db?password=x&a=1").ShouldBe("postgresql://h/db?a=1");
        DataSourceEditorViewModel.WithoutPassword("postgresql://h/db?a=1&password=x&b=2").ShouldBe("postgresql://h/db?a=1&b=2");
    }

    [AvaloniaFact]
    [Feature("CONN-0119", "CONN-0167", "CONN-0246", "CONN-0247", "CONN-0166")]
    public void The_catalog_finds_products_and_presets_new_connections()
    {
        using var h = new Harness();
        var u = new User(h);
        u.RunCommand("Cmd.ConnectionCatalog");
        var catalog = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionCatalogViewModel>();
        catalog.Groups.Select(g => g.Title).ShouldBe([T("Catalog.Databases"), T("Catalog.Compatible"), T("Catalog.Cloud")]);
        catalog.Groups[2].Presets[0].Name.ShouldBe("Amazon RDS for PostgreSQL", "most popular first");
        h.Screenshot("83-connection-catalog");

        // Sorted by name; searched by name or section.
        u.Pick(T("Catalog.SortBy"), T("Catalog.ByName"));
        catalog.Groups[2].Presets[0].Name.ShouldBe("AlloyDB");
        u.FillField(T("Catalog.Search"), "gauss");
        catalog.Groups.Single().Presets.Single().Name.ShouldBe("openGauss");
        u.FillField(T("Catalog.Search"), "cloud aurora");
        catalog.Groups.Single().Presets.Single().Name.ShouldBe("Amazon Aurora PostgreSQL");
        u.FillField(T("Catalog.Search"), "mainframe");
        u.Find<TextBlock>(T("Catalog.NothingFound")).ShouldNotBeNull();
        u.FillField(T("Catalog.Search"), string.Empty);

        // A cloud service: its endpoint, port and encryption are filled in.
        u.Click(u.Find<Button>("Amazon Redshift"));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        editor.IsNew.ShouldBeTrue();
        u.TextOf(T("DataSource.Host")).ShouldBe("cluster.abcdefghijkl.eu-west-1.redshift.amazonaws.com");
        u.TextOf(T("DataSource.Port")).ShouldBe("5439");
        u.TextOf(T("DataSource.User")).ShouldBe("awsuser");
        u.Tab("DataSource.TabTls");
        u.Find<ComboBox>(T("DataSource.Ssl")).SelectedItem.ShouldBe(TlsMode.Require);
        u.Tab("DataSource.TabGeneral");
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().ShouldSatisfyAllConditions(s => s.Port.ShouldBe(5439), s => s.Tls.Mode.ShouldBe(TlsMode.Require));

        // Azure hosts only take encrypted connections: typing one turns TLS on.
        u.ChooseFromMenu(u.TreeRow("Amazon Redshift"), T("Cmd.ConnectionCatalog"));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(catalog);
        u.Click(u.Find<Button>("PostgreSQL"));
        var plain = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        plain.Tls.ShouldBe(TlsMode.Prefer);
        u.FillField(T("DataSource.Host"), "orders.postgres.database.azure.com");
        plain.Tls.ShouldBe(TlsMode.Require);
        u.Click(T("Explorer.Appearance")); // still the same editor
        u.Click("AppearanceOk");
    }

    /// <summary>Runs the real "dude" executable with <paramref name="input"/> on standard input.</summary>
    private static (int Code, string Output) RunDude(string input, params string[] args)
    {
        var configuration = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name;
        var dll = Path.Combine(Harness.RepoRoot, "src", "Dude.Desktop", "bin", configuration, "net10.0", "dude.dll");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };

        // A clean environment: the test host's code-coverage profiler must not follow into the child process.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("COR_", StringComparison.OrdinalIgnoreCase) || k.Contains("Coverage", StringComparison.OrdinalIgnoreCase)
            || k.Contains("Instrumentation", StringComparison.OrdinalIgnoreCase) || k.StartsWith("DOTNET_STARTUP_HOOKS", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }
        // The test host ships its own ICU for SqlClient and may run with globalization on; the app's command line does not
        // need culture data, and the machine may have no ICU, so the child runs invariant.
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        start.ArgumentList.Add(dll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [AvaloniaFact]
    [Feature("CONN-0088", "CONN-0089")]
    public void Data_sources_are_scripted_from_the_command_line_and_show_up_in_the_window()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var (code, output) = RunDude(
                """[{"action":"create","dataSource":{"name":"from-cli","host":"db.example.com","port":6543,"folder":"Scripted"}},{"action":"create","dataSource":{"name":"temp"}}]""",
                "datasources", "apply", "--config-dir", root);
            code.ShouldBe(0, output);
            output.ShouldContain("\"ok\": true");
            RunDude("""[{"action":"modify","name":"from-cli","set":{"database":"orders"}},{"action":"delete","name":"temp"}]""", "datasources", "apply", "--config-dir", root).Code.ShouldBe(0);
            (code, output) = RunDude(string.Empty, "datasources", "list", "--config-dir", root);
            code.ShouldBe(0);
            output.ShouldContain("\"database\": \"orders\"");
            output.ShouldNotContain("\"name\": \"temp\"");
            RunDude("[{\"action\":\"delete\",\"name\":\"nobody\"}]", "datasources", "apply", "--config-dir", root).Code.ShouldBe(1);

            // The window started on the same folder shows what the script made.
            using var h = new Harness(root: root);
            var u = new User(h);
            u.TreeRow("from-cli").ShouldNotBeNull();
            h.Services.DataSources.All.Single().ShouldSatisfyAllConditions(s => s.Folder.ShouldBe("Scripted"), s => s.Database.ShouldBe("orders"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0066")]
    public void A_data_source_formats_its_sql_in_its_own_code_style()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "styled");
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.OwnCodeStyle"));
        u.Pick(T("DataSource.KeywordCase"), nameof(Dude.Sql.Formatting.WordCase.Lower));
        u.Pick(T("DataSource.IdentifierCase"), nameof(Dude.Sql.Formatting.WordCase.Upper));
        u.FillField(T("DataSource.IndentSize"), "2");
        u.Check(T("DataSource.LeadingCommas"));
        u.Check(T("DataSource.OneItemPerLine"), false);
        u.Check(T("DataSource.OneItemPerLine"));
        h.Screenshot("84-data-source-code-style");
        u.Click(T("DataSource.Save"));
        var style = h.Services.DataSources.All.Single().CodeStyle.ShouldNotBeNull();
        style.KeywordCase.ShouldBe(Dude.Sql.Formatting.WordCase.Lower);
        style.IndentSize.ShouldBe(2);

        u.Click(u.TreeRow("styled"));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.TypeInto(u.Find<Control>(T("Console.Editor")), "SELECT a, b FROM t WHERE x = 1");
        u.Click(u.Find<Button>(T("Console.Format")));
        console.Text.ShouldStartWith("select");
        console.Text.ShouldContain("  , B");

        // A bad indent is refused; without its own style the default applies again.
        h.ViewModel.Factory.Show(editor);
        u.Tab("DataSource.TabOptions");
        u.FillField(T("DataSource.IndentSize"), "wide");
        u.Click(T("DataSource.Save"));
        editor.Status!.ShouldContain(T("DataSource.IndentSize"));
        u.FillField(T("DataSource.IndentSize"), "2");
        u.Check(T("DataSource.OwnCodeStyle"), false);
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().CodeStyle.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("CONN-0315", "CONN-0160")]
    public void Databases_found_in_a_project_and_in_other_tools_become_data_sources()
    {
        using var h = new Harness();
        var u = new User(h);
        var project = Path.Combine(h.Root, "project");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "docker-compose.yml"), "services:\n  db:\n    image: postgres:17\n    ports:\n      - \"5544:5432\"\n    environment:\n      POSTGRES_PASSWORD: compose-pw\n");
        File.WriteAllText(Path.Combine(project, ".env"), "DATABASE_URL=postgresql://app@db.example.com/orders\n");

        // No workspace open: the folder is asked for.
        u.RunCommand("Cmd.FindDatabases");
        u.AnswerPrompt(project);
        var found = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FoundDatabasesViewModel>();
        found.Items.Select(i => i.Name).ShouldBe(["DATABASE_URL", "db"]);
        h.Screenshot("85-found-databases");
        u.Click(u.Find<CheckBox>("DATABASE_URL"));
        u.Click(T("Found.Add"));
        found.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Found.Added", 1));
        var added = h.Services.DataSources.All.Single();
        added.ShouldSatisfyAllConditions(s => s.Name.ShouldBe("db"), s => s.Port.ShouldBe(5544));
        h.Services.Secrets.Get(added.SecretKey).ShouldBe("compose-pw");

        // The list reopens with the session, searched again.
        h.ViewModel.Windows!.SaveSession();
        var restored = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<FoundDatabasesViewModel>().Single().Items.Count.ShouldBe(2);
        restored.Close();

        // pgAdmin's servers.json.
        var servers = Path.Combine(h.Root, "servers.json");
        File.WriteAllText(servers, """{"Servers": {"1": {"Name": "Billing", "Group": "Imported", "Host": "billing.example.com", "Port": 5433, "MaintenanceDB": "billing", "Username": "ops"}}}""");
        u.RunCommand("Cmd.ImportConnections");
        u.AnswerPrompt(servers);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FoundDatabasesViewModel>().Items.Single().Name.ShouldBe("Billing");
        u.Click(T("Found.Add"));
        h.Services.DataSources.FindByName("Billing")!.Folder.ShouldBe("Imported");

        // That list reopens with the session too, read again from its file.
        h.ViewModel.Windows!.SaveSession();
        var again = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        ((MainWindowViewModel)again.DataContext!).Factory.OpenDocuments.OfType<FoundDatabasesViewModel>().ShouldContain(f => f.Items.Any(i => i.Name == "Billing"));
        again.Close();

        // A folder that does not exist is reported; an empty one shows that nothing was found.
        u.RunCommand("Cmd.FindDatabases");
        u.AnswerPrompt(Path.Combine(h.Root, "nowhere"));
        h.ViewModel.Toasts.ShouldContain(t => t.Title == T("Cmd.FindDatabases"));
        var empty = Directory.CreateDirectory(Path.Combine(h.Root, "empty")).FullName;
        u.RunCommand("Cmd.FindDatabases");
        u.AnswerPrompt(empty);
        u.Find<TextBlock>(T("Found.None")).ShouldNotBeNull();
    }

    [AvaloniaFact]
    public void A_problem_without_a_fix_no_connect_by_choice_and_no_usage_change_nothing()
    {
        using var h = new Harness();
        var problem = new ProblemItem("text");
        problem.HasFix.ShouldBeFalse();
        problem.Fix();
        var editor = new DataSourceEditorViewModel(h.Services, null) { UsesUrl = true };
        editor.ConnectBy = null!;
        editor.UsesUrl.ShouldBeFalse("no choice connects by the fields");
        var shown = h.Services.DataSources.Save(new DataSource { Name = "Shown" });
        var manager = new DataSourcesManagerViewModel(h.Services, x => new DataSourceEditorViewModel(h.Services, x));
        manager.SelectedSource = manager.Sources.Single(x => x.Id == shown.Id);
        manager.OpenUsage(null);
        manager.SelectedSource.ShouldNotBeNull().Id.ShouldBe(shown.Id);
    }
}
