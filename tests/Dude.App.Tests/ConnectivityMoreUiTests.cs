using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>A second driver, so a data source can move to another one.</summary>
internal sealed class FakeDriver : IDriver
{
    public DriverInfo Info { get; } = new() { Id = "fakedb", Name = "Fake DB", DefaultPort = 1234, UrlSchemes = ["fakedb"] };

    public SqlDialect Dialect { get; } = new() { Name = "fake" };

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = "fakedb" };

    public string BuildUrl(ConnectionSettings settings) => "fakedb://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
        throw new ConnectionException("The fake driver does not connect.");
}

/// <summary>Data sources and drivers, templates, names in tabs, projects, team folders, certificates and files folders.</summary>
public class ConnectivityMoreUiTests
{
    private static ListBox List(User u, string key) => u.Find<ListBox>(T(key));

    [AvaloniaFact]
    [Feature("CONN-0043", "CONN-0078", "CONN-0079")]
    public void Data_sources_and_drivers_edits_data_sources_changes_their_driver_and_shows_driver_usages()
    {
        using var h = new Harness(s => s.Drivers.Register(new FakeDriver()));
        var u = new User(h);
        var alpha = h.Services.DataSources.Save(new DataSource { Name = "Alpha", Host = "alpha.internal" });
        h.Services.DataSources.Save(new DataSource { Name = "Beta", Host = "beta.internal" });
        u.RunCommand("Cmd.DataSourcesManager");
        var manager = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourcesManagerViewModel>();
        u.Find<TextBlock>(T("Manager.Choose")).ShouldNotBeNull();

        // A data source opens in the full editor, which can move it to another driver.
        u.ClickRow(List(u, "Manager.DataSources"), "Alpha");
        manager.Detail.ShouldBeOfType<DataSourceEditorViewModel>().Name.ShouldBe("Alpha");
        u.Pick(T("DataSource.Driver"), "Fake DB");
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.Find(alpha.Id)!.DriverId.ShouldBe("fakedb");
        h.Screenshot("92-data-sources-and-drivers");

        // A driver shows what it is and which data sources use it; a usage opens its data source.
        u.ClickRow(List(u, "Manager.Drivers"), "Fake DB");
        var driver = manager.Detail.ShouldBeOfType<DriverDetail>();
        driver.Usages.Select(d => d.Name).ShouldBe(["Alpha"]);
        u.Find<TextBlock>("1234").ShouldNotBeNull();
        h.Screenshot("93-driver-usages");
        u.Click(u.Find<Button>("Alpha"));
        manager.Detail.ShouldBeOfType<DataSourceEditorViewModel>().DataSourceId.ShouldBe(alpha.Id);
        u.ClickRow(List(u, "Manager.Drivers"), "PostgreSQL");
        manager.Detail.ShouldBeOfType<DriverDetail>().Usages.Select(d => d.Name).ShouldBe(["Beta"]);
    }

    [AvaloniaFact]
    [Feature("CONN-0053", "CONN-0043")]
    public async Task Templates_saved_without_credentials_start_data_sources_on_another_machine()
    {
        var shared = Directory.CreateTempSubdirectory("dude-templates").FullName;
        try
        {
            using (var h = new Harness())
            {
                var u = new User(h);
                u.OpenSettingsPage(T("Settings.Page.Connections"));
                u.FillField(T("Settings.TemplatesFolder"), shared);
                h.Services.Settings.Current.Connectivity.TemplatesFolder.ShouldBe(shared);
                u.NewDataSource(h);
                u.FillField(T("DataSource.Host"), "crm-replica.internal");
                u.FillField(T("DataSource.Port"), "6543");
                u.FillField(T("DataSource.Database"), "crm");
                u.FillField(T("DataSource.User"), "ada");
                u.Click(T("DataSource.SaveAsTemplate"));
                await Until(() => h.ViewModel.Prompt.IsOpen, "the template name");
                u.AnswerPrompt("CRM replica");
                var template = new DataSourceTemplates(shared).All.Single();
                template.Name.ShouldBe("CRM replica");
                template.Host.ShouldBe("crm-replica.internal");
                template.User.ShouldBeNull("templates keep no credentials");

                u.RunCommand("Cmd.DataSourcesManager");
                u.ClickRow(List(u, "Manager.Templates"), "CRM replica");
                h.Screenshot("94-template");
                u.Click(T("Manager.UseTemplate"));
                var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
                editor.Host.ShouldBe("crm-replica.internal");
                editor.Name.ShouldBe("CRM replica");
                u.OpenSettingsPage(T("Settings.Page.Connections"));
                u.FillField(T("Settings.TemplatesFolder"), string.Empty);
                h.Services.Settings.Current.Connectivity.TemplatesFolder.ShouldBeNull();
                h.Services.TemplatesFolder.ShouldBe(h.Services.Paths.Config);
            }

            // Another machine with the same templates folder (here a second start) finds the template in the catalog.
            using (var other = new Harness())
            {
                var u = new User(other);
                u.OpenSettingsPage(T("Settings.Page.Connections"));
                u.Click(T("Settings.BrowseTemplates"));
                await Until(() => other.ViewModel.Prompt.IsOpen, "the folder question");
                u.AnswerPrompt(shared);
                u.TextOf(T("Settings.TemplatesFolder")).ShouldBe(shared);
                u.RunCommand("Cmd.ConnectionCatalog");
                u.Find<TextBlock>(T("Catalog.MyTemplates")).ShouldNotBeNull();
                u.Click(u.Find<Button>("CRM replica"));
                var editor = other.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
                editor.Host.ShouldBe("crm-replica.internal");
                editor.Port.ShouldBe("6543");
                editor.User.ShouldBeNull();

                u.RunCommand("Cmd.DataSourcesManager");
                u.ClickRow(List(u, "Manager.Templates"), "CRM replica");
                u.Click(T("Manager.RemoveTemplate"));
                new DataSourceTemplates(shared).All.ShouldBeEmpty();
                u.Find<TextBlock>(T("Manager.NoTemplates")).ShouldNotBeNull();
            }
        }
        finally
        {
            Directory.Delete(shared, recursive: true);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0111", "CONN-0122")]
    public void Names_fill_in_variables_long_names_are_shortened_in_tabs_and_projects_choose_where_data_sources_show()
    {
        using var h = new Harness(s => s.Settings.Current.RecentWorkspaces.Add(Path.Combine(Path.GetTempPath(), "crm-project")));
        var u = new User(h);
        u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "${database} on ${host}");
        u.FillField(T("DataSource.Host"), "warehouse-primary.internal.example.com");
        u.FillField(T("DataSource.Database"), "analytics");
        u.FillField(T("DataSource.Comment"), "Nightly copy of the warehouse");
        u.Click(T("DataSource.Save"));
        const string label = "analytics on warehouse-primary.internal.example.com";
        u.TreeRow(label).ShouldNotBeNull();

        // Console tabs shorten long names in the middle, unless full names are asked for.
        u.Click(u.TreeRow(label));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        var shortened = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        shortened.Title.ShouldBe("analytics o…example.com");
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Check(T("Settings.FullDataSourceNames"));
        h.Services.Settings.Current.Tabs.FullDataSourceNames.ShouldBeTrue();
        u.Click(u.TreeRow(label));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Title.ShouldBe(label);

        // A data source of another project does not show in this one; "every project" brings it back.
        u.ChooseFromMenu(u.TreeRow(label), T("Explorer.Edit"));
        u.Pick(T("DataSource.Project"), "crm-project — " + Path.Combine(Path.GetTempPath(), "crm-project"));
        u.Click(T("DataSource.Save"));
        h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().ShouldBeEmpty();
        u.Pick(T("DataSource.Project"), T("DataSource.AllProjects"));
        u.Click(T("DataSource.Save"));
        u.TreeRow(label).ShouldNotBeNull();

        // Without session templates, the template console says where to add them.
        u.ChooseFromMenu(u.TreeRow(label), T("Explorer.ConsoleWithTemplate"));
        h.ViewModel.Choice.Message.ShouldBe(T("Explorer.NoSessionTemplates"));
        u.Answer(h, T("Common.Cancel"));
    }

    [AvaloniaFact]
    [Feature("CONN-0191")]
    public async Task A_shared_folder_lists_a_teams_data_sources_and_keeps_their_changes_in_the_shared_file()
    {
        var team = Directory.CreateTempSubdirectory("dude-team").FullName;
        try
        {
            var id = Guid.NewGuid();
            await File.WriteAllTextAsync(Path.Combine(team, DataSourceStore.SharedFileName),
                $$"""{"dataSources":[{"id":"{{id}}","name":"Orders DB","host":"orders.internal","folder":"EU"}]}""", TestContext.Current.CancellationToken);
            using var h = new Harness();
            var u = new User(h);
            u.OpenSettingsPage(T("Settings.Page.Connections"));
            u.Click(T("Settings.AddSharedFolder"));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
            u.AnswerPrompt(team);
            var label = DataSourceStore.SharedLabel(team);
            u.TreeRow(label).ShouldNotBeNull();
            u.TreeRow("Orders DB").ShouldNotBeNull();
            h.Services.DataSources.Find(id)!.SharedFolder.ShouldBe(Path.TrimEndingDirectorySeparator(Path.GetFullPath(team)));

            // Changes go to the team's file, not the user's own list.
            u.ChooseFromMenu(u.TreeRow("Orders DB"), T("Explorer.Edit"));
            u.FillField(T("DataSource.Comment"), "Owned by the orders team");
            u.Click(T("DataSource.Save"));
            (await File.ReadAllTextAsync(Path.Combine(team, DataSourceStore.SharedFileName), TestContext.Current.CancellationToken)).ShouldContain("Owned by the orders team");
            (await File.ReadAllTextAsync(h.Services.DataSources.File, TestContext.Current.CancellationToken)).ShouldNotContain("Orders DB");

            // Without the folder, its data sources go.
            u.OpenSettingsPage(T("Settings.Page.Connections"));
            u.FillField(T("Settings.SharedFolders"), string.Empty);
            h.Services.DataSources.Find(id).ShouldBeNull();
        }
        finally
        {
            Directory.Delete(team, recursive: true);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0155", "CONN-0178")]
    public async Task Certificates_are_imported_under_an_alias_inspected_and_removed_and_the_system_store_can_be_left_out()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "corp-root.crt");
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var request = new CertificateRequest("CN=Corp Root CA", key, HashAlgorithmName.SHA256);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
            await File.WriteAllTextAsync(file, certificate.ExportCertificatePem(), TestContext.Current.CancellationToken);
        }

        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Network"));
        u.Click(T("Certificates.Import"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the file question");
        u.AnswerPrompt(file);
        await Until(() => h.ViewModel.Prompt.IsOpen && h.ViewModel.Prompt.Title == T("Certificates.Alias"), "the alias question");
        u.AnswerPrompt("Corp root");
        var imported = h.Services.Settings.Current.Security.TrustedCertificateFiles.Single();
        imported.ShouldEndWith(Path.Combine("certificates", "Corp root.crt"));
        File.Exists(imported).ShouldBeTrue();
        u.Find<TextBlock>("Corp root").ShouldNotBeNull();
        u.Find<SelectableTextBlock>("CN=Corp Root CA").ShouldNotBeNull();
        h.Screenshot("95-certificates");

        u.Check(T("Settings.SystemCertificates"), false);
        h.Services.Settings.Current.Security.UseSystemCertificates.ShouldBeFalse();

        u.Click(T("Certificates.Remove"));
        h.Services.Settings.Current.Security.TrustedCertificateFiles.ShouldBeEmpty();
        File.Exists(imported).ShouldBeFalse();

        // Cancelled, a file that is not there, and no alias: nothing is imported.
        u.Click(T("Certificates.Import"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the file question again");
        u.Press(PhysicalKey.Escape);
        u.Click(T("Certificates.Import"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the file question once more");
        u.AnswerPrompt(Path.Combine(h.Root, "missing.crt"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message.Contains("missing.crt", StringComparison.Ordinal)), "the missing file");
        u.Click(T("Certificates.Import"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the file question a last time");
        u.AnswerPrompt(file);
        await Until(() => h.ViewModel.Prompt.IsOpen && h.ViewModel.Prompt.Title == T("Certificates.Alias"), "the alias question again");
        u.AnswerPrompt("   ");
        h.Services.Settings.Current.Security.TrustedCertificateFiles.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("CONN-0259")]
    public async Task Each_data_source_has_a_files_folder_that_moves_with_its_files()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ledger" });
        var before = h.Services.FilesFolderOf(source);
        Directory.CreateDirectory(Path.Combine(before, "queries"));
        await File.WriteAllTextAsync(Path.Combine(before, "queries", "month-end.sql"), "SELECT 1;", TestContext.Current.CancellationToken);

        u.ChooseFromMenu(u.TreeRow("Ledger"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.Find<TextBox>(T("DataSource.FilesFolder")).PlaceholderText.ShouldBe(before);
        var moved = Path.Combine(h.Root, "ledger-files");
        u.Click(T("DataSource.BrowseFiles"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        u.AnswerPrompt(moved);
        u.TextOf(T("DataSource.FilesFolder")).ShouldBe(moved);
        u.FillField(T("DataSource.FilesFolder"), moved); // typed in, as well
        u.Click(T("DataSource.Save"));
        File.ReadAllText(Path.Combine(moved, "queries", "month-end.sql")).ShouldBe("SELECT 1;");
        Directory.Exists(before).ShouldBeFalse();
        h.Services.FilesFolderOf(h.Services.DataSources.Find(source.Id)!).ShouldBe(moved);
    }

    [AvaloniaFact]
    [Feature("CONN-0326")]
    public async Task A_server_that_is_not_there_fails_at_once_without_asking_for_a_password()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = Tunnels.FreePort(), Database = "none", User = "nobody", PasswordSource = PasswordSource.Prompt });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        u.ChooseFromMenu(u.TreeRow("Gone"), T("Explorer.Connect"));
        var node = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single();
        await Until(() => node.Error is not null, "the connection to fail", 10);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse("nobody is asked for a password of a server that is not there");
        node.Error.ShouldNotBeNull().ShouldContain("Cannot reach 127.0.0.1");
    }
}
