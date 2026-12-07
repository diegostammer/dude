using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Testcontainers.PostgreSql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A PostgreSQL server that only a web server with PHP reaches (both on Docker's default bridge; the database's port is
/// not used from the host), for DUDE's HTTP tunnel. The web server's own script (<see cref="Token"/>) allows the
/// database; the tests also put the scripts the user saves on it.
/// </summary>
public sealed class HttpTunnelUi : IAsyncLifetime
{
    public const string Password = "dude-http";
    public const string Token = "http-ui-fixture-token-0123456789";

    private PostgreSqlContainer _db = null!;

    public PhpTunnelServer Php { get; private set; } = null!;

    /// <summary>The database's address on the bridge, as the web server reaches it.</summary>
    public string DbAddress => _db.IpAddress;

    public async ValueTask InitializeAsync()
    {
        _db = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-uihttp-{Guid.NewGuid():N}"[..26])
            .WithDatabase("shop").WithUsername("dude").WithPassword(Password)
            .WithCommand("-c", "fsync=off")
            .Build();
        await _db.StartAsync();
        Php = await PhpTunnelServer.StartAsync(HttpTunnels.Script(Token, [HttpTunnels.Allowed(DbAddress, 5432)]));
    }

    public async ValueTask DisposeAsync() => await Task.WhenAll(_db.DisposeAsync().AsTask(), Php.DisposeAsync().AsTask());

    /// <summary>A data source of the database through the web server's own script.</summary>
    public DataSource Add(Harness h, string name = "Behind the web")
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            Host = DbAddress,
            Database = "shop",
            User = "dude",
            Tls = new TlsSettings { Mode = TlsMode.Disable },
            HttpTunnel = new HttpTunnelSettings { Enabled = true, Url = Php.Url },
        });
        h.Services.Secrets.Set(source.SecretKey, Password);
        h.Services.Secrets.Set(ConnectionManager.HttpTunnelTokenKey(source), Token);
        return source;
    }
}

[CollectionDefinition(Name)]
public sealed class HttpTunnelUiCollection : ICollectionFixture<HttpTunnelUi>
{
    public const string Name = "http-tunnel-ui";
}

/// <summary>The HTTP tunnel from the data source editor: the script saved, put on the web server, tested and used.</summary>
[Collection(HttpTunnelUiCollection.Name)]
public class HttpTunnelUiTests(HttpTunnelUi web)
{
    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    private static async Task Done(DataSourceEditorViewModel editor, string busy) =>
        await Until(() => !editor.IsBusy && editor.Status != busy, "the editor", 120);

    [AvaloniaFact]
    [Feature("CONN-0204", "CONN-0248")]
    public async Task The_tunnel_script_is_saved_put_on_the_web_server_tested_and_used()
    {
        using var h = new Harness();
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "Behind the web server");
        u.FillField(T("DataSource.Host"), web.DbAddress);
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        u.FillField(T("DataSource.Password"), HttpTunnelUi.Password);
        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.Disable));
        u.Tab("DataSource.TabHttpTunnel");
        u.Check(T("HttpTunnel.Use"));
        u.FillField(T("HttpTunnel.Url"), web.Php.SecureUrl.Replace("dude-tunnel.php", "saved.php", StringComparison.Ordinal));
        h.Screenshot("http-tunnel-editor");

        // Cancelled: nothing is written and no token made yet.
        u.Click(T("HttpTunnel.SaveScript"));
        dialogs.Asked.ShouldBe([T("HttpTunnel.SaveScript") + ": dude-tunnel.php"]);
        editor.Network.HttpTunnelToken.ShouldBeNull();

        // A folder that does not exist: the error shows.
        dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "no such folder", "dude-tunnel.php"));
        u.Click(T("HttpTunnel.SaveScript"));
        await Until(() => editor.StatusIsError, "the failed save");
        var token = editor.Network.HttpTunnelToken.ShouldNotBeNull();
        token.Length.ShouldBe(43);

        // Saved with the same token and the database (on its default port) on the allow-list.
        var file = Path.Combine(h.Root, "dude-tunnel.php");
        dialogs.SaveAs.Enqueue(file);
        u.Click(T("HttpTunnel.SaveScript"));
        await Until(() => !editor.StatusIsError && File.Exists(file), "the saved script");
        editor.Status.ShouldBe(Loc("HttpTunnel.ScriptSaved", file, $"{web.DbAddress}:5432"));
        u.TextOf(T("HttpTunnel.Token")).ShouldBe(token);
        var script = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        script.ShouldContain($"'{token}'");
        script.ShouldContain($"'{web.DbAddress}:5432'");
        await web.Php.CopyAsync(System.Text.Encoding.UTF8.GetBytes(script), "/var/www/html/secure/saved.php", TestContext.Current.CancellationToken);

        // Behind the web server's login: refused without it, then the script answers.
        u.Click(T("HttpTunnel.Test"));
        await Done(editor, T("HttpTunnel.Testing"));
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("HTTP 401");
        u.FillField(T("HttpTunnel.User"), PhpTunnelServer.User);
        u.FillField(T("HttpTunnel.Password"), PhpTunnelServer.Password);
        u.Check(T("HttpTunnel.Base64"));
        u.Check(T("HttpTunnel.Verify"), false);
        u.Check(T("HttpTunnel.Verify"));
        u.Click(T("HttpTunnel.Test"));
        await Done(editor, T("HttpTunnel.Testing"));
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Status.ShouldStartWith(T("HttpTunnel.Works").Split('{')[0]);

        // A form that does not build tests and saves nothing.
        u.Tab("DataSource.TabGeneral");
        u.FillField(T("DataSource.Port"), "port");
        u.Tab("DataSource.TabHttpTunnel");
        u.Click(T("HttpTunnel.Test"));
        editor.StatusIsError.ShouldBeTrue();
        u.Click(T("HttpTunnel.SaveScript"));
        dialogs.Asked.Count.ShouldBe(3, "no file was asked for");
        u.Tab("DataSource.TabGeneral");
        u.FillField(T("DataSource.Port"), "5432");

        // A port of its own goes on the allow-list as it is.
        u.Tab("DataSource.TabHttpTunnel");
        dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "again.php"));
        u.Click(T("HttpTunnel.SaveScript"));
        await Until(() => File.Exists(Path.Combine(h.Root, "again.php")), "the second script");
        editor.Status.ShouldBe(Loc("HttpTunnel.ScriptSaved", Path.Combine(h.Root, "again.php"), $"{web.DbAddress}:5432"));

        // The connection test goes through the tunnel; saved, the token and login stay in the secret store.
        u.Click(T("DataSource.Test"));
        await Done(editor, T("DataSource.Testing"));
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.All.Single(s => s.Name == "Behind the web server");
        saved.HttpTunnel.ShouldBe(new HttpTunnelSettings { Enabled = true, Url = web.Php.SecureUrl.Replace("dude-tunnel.php", "saved.php", StringComparison.Ordinal), Base64 = true, User = PhpTunnelServer.User });
        h.Services.Secrets.Get(ConnectionManager.HttpTunnelTokenKey(saved)).ShouldBe(token);
        h.Services.Secrets.Get(ConnectionManager.HttpTunnelPasswordKey(saved)).ShouldBe(PhpTunnelServer.Password);

        // A console streams many rows through the tunnel into a file.
        var console = h.ViewModel.OpenConsole(saved);
        (await u.RunInConsole(h, "SELECT 40 + 2 AS answer;")).Results.Last().Rows.Single()[0].ShouldBe(42);
        u.Write(h, console, "SELECT g, repeat('x', 200) AS filler FROM generate_series(1, 50000) g");
        var csv = Path.Combine(h.Root, "rows.csv");
        dialogs.SaveAs.Enqueue(csv);
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunToFile"));
        await Until(() => !console.IsRunning && console.Output.Any(o => o == Loc("Console.WrittenToFile", 50000, csv)), "the rows in the file", 180);
        File.ReadAllLines(csv).Length.ShouldBe(50001);
    }

    [AvaloniaFact]
    [Feature("CONN-0204")]
    public async Task The_http_tunnel_excludes_the_other_tunnels_and_each_variant_keeps_its_own()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Tab("DataSource.TabHttpTunnel");
        u.Check(T("HttpTunnel.Use"));
        u.Tab("DataSource.TabSsh");
        u.Check(T("DataSource.SshUse"));
        editor.Network.HttpTunnelEnabled.ShouldBeFalse("an SSH tunnel turns the HTTP tunnel off");
        u.Tab("DataSource.TabHttpTunnel");
        u.Check(T("HttpTunnel.Use"));
        editor.Network.SshEnabled.ShouldBeFalse();
        u.Tab("DataSource.TabProxy");
        u.Check(T("Tunnel.Use"));
        editor.Network.HttpTunnelEnabled.ShouldBeFalse("a tunnel command turns the HTTP tunnel off");
        u.Tab("DataSource.TabHttpTunnel");
        u.Check(T("HttpTunnel.Use"));
        editor.Network.TunnelEnabled.ShouldBeFalse();
        u.Check(T("HttpTunnel.Use"), false);
        (editor.Network.HttpTunnelEnabled, editor.Network.SshEnabled, editor.Network.TunnelEnabled).ShouldBe((false, false, false));

        // A variant with a script of its own: its token and login stay apart from the data source's.
        var source = web.Add(h);
        await u.ExpandSource(h, source.Name);
        u.ChooseFromMenu(u.TreeRow(source.Name), T("Explorer.Edit"));
        editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        u.Click(T("Variants.Add"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the variant's name");
        u.AnswerPrompt("elsewhere");
        await Until(() => editor.IsEditingVariant, "the new variant");
        u.Tab("DataSource.TabHttpTunnel");
        u.TextOf(T("HttpTunnel.Token")).ShouldBe(HttpTunnelUi.Token, "a new variant starts as a copy");
        u.FillField(T("HttpTunnel.Token"), "variant-token");
        u.FillField(T("HttpTunnel.User"), "variant-user");
        u.FillField(T("HttpTunnel.Password"), "variant-pass");
        u.Click(T("HttpTunnel.Test"));
        await Done(editor, T("HttpTunnel.Testing"));
        editor.Status.ShouldNotBeNull().ShouldContain("refused the token", customMessage: "the variant's own token is tested");
        u.Pick(T("Variants.Title"), T("Variants.Default"));
        (u.TextOf(T("HttpTunnel.Token")), editor.Network.HttpTunnelPassword).ShouldBe((HttpTunnelUi.Token, (string?)null));
        u.Pick(T("Variants.Title"), "elsewhere");
        (u.TextOf(T("HttpTunnel.Token")), u.TextOf(T("HttpTunnel.Password"))).ShouldBe(("variant-token", "variant-pass"));
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.Find(source.Id)!;
        var variant = saved.SelfAndVariants()[1];
        variant.HttpTunnel.User.ShouldBe("variant-user");
        h.Services.Secrets.Get(ConnectionManager.HttpTunnelTokenKey(variant)).ShouldBe("variant-token");
        h.Services.Secrets.Get(ConnectionManager.HttpTunnelPasswordKey(variant)).ShouldBe("variant-pass");
        h.Services.Secrets.Get(ConnectionManager.HttpTunnelTokenKey(saved)).ShouldBe(HttpTunnelUi.Token);
        u.ChooseFromMenu(u.TreeRow(source.Name), T("Explorer.Console"));
        (await u.RunInConsole(h, "SELECT 'through the web' AS via;")).Results.Last().Rows.Single()[0].ShouldBe("through the web");
    }

    [AvaloniaFact]
    [Feature("CONN-0204")]
    public async Task An_editor_without_a_file_dialog_saves_no_script()
    {
        using var h = new Harness();
        var editor = new DataSourceEditorViewModel(h.Services, web.Add(h));
        await editor.SaveTunnelScriptCommand.ExecuteAsync(null);
        editor.Status.ShouldBeNull();
    }
}
