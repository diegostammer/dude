using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;
using Npgsql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Sessions, session templates, cloud sign-in and generated names end to end against the PostgreSQL test server.</summary>
[Collection(PostgresUiCollection.Name)]
public class ConnectivityMoreDatabaseUiTests(PostgresUi pg)
{
    private static readonly DateTimeOffset Moment = new(2026, 11, 20, 10, 30, 0, TimeSpan.Zero);

    private async Task SqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Database=shop;Username=dude;Password={PostgresUi.Password};Pooling=false");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A login role whose password is <paramref name="password"/> (a cloud token stands in for it).</summary>
    private async Task<string> RoleAsync(string prefix, string password)
    {
        var role = prefix + Guid.NewGuid().ToString("N")[..8];
        await SqlAsync($"CREATE ROLE {role} LOGIN PASSWORD '{password.Replace("'", "''", StringComparison.Ordinal)}'");
        return role;
    }

    /// <summary>Opens a console on a data source and returns what a statement gives back.</summary>
    private static async Task<object?> ScalarInNewConsole(User u, Harness h, string source, string sql)
    {
        u.Click(u.TreeRow(source));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        return (await u.RunInConsole(h, sql)).Results.Last().Rows.Single()[0];
    }

    private static int SessionsOf(Harness h, string name) => h.Services.Connections.Open.Count(c => c.Source.Name == name);

    [AvaloniaFact]
    [Feature("CONN-0063", "CONN-0181")]
    public async Task Tabs_share_one_session_or_keep_their_own_as_the_data_source_says()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Pooled");

        // By default every console has a session of its own.
        var first = await ScalarInNewConsole(u, h, "Pooled", "SELECT pg_backend_pid();");
        (await ScalarInNewConsole(u, h, "Pooled", "SELECT pg_backend_pid();")).ShouldNotBe(first);
        await h.Services.Connections.DisconnectAllAsync();

        // One shared session: consoles and the explorer use one physical connection.
        u.ChooseFromMenu(u.TreeRow("Pooled"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.Pick(T("DataSource.SessionMode"), T("SessionMode.Shared"));
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().SessionMode.ShouldBe(SessionMode.Shared);
        var shared = await ScalarInNewConsole(u, h, "Pooled", "SELECT pg_backend_pid();");
        (await ScalarInNewConsole(u, h, "Pooled", "SELECT pg_backend_pid();")).ShouldBe(shared);
        u.ChooseFromMenu(u.TreeRow("Pooled"), T("Explorer.Refresh"));
        await Until(() => h.SourceNode("Pooled") is { IsLoading: false, Model: not null }, "the explorer to load");
        SessionsOf(h, "Pooled").ShouldBe(1);
        h.Services.Connections.Open.Single().Users.ShouldBe(3);
        await h.Services.Connections.DisconnectAllAsync();

        // Shared by the tabs, with the explorer reading metadata on its own.
        u.ChooseFromMenu(u.TreeRow("Pooled"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.Pick(T("DataSource.SessionMode"), T("SessionMode.SharedWithIntrospection"));
        u.Click(T("DataSource.Save"));
        var tabs = await ScalarInNewConsole(u, h, "Pooled", "SELECT pg_backend_pid();");
        (await ScalarInNewConsole(u, h, "Pooled", "SELECT pg_backend_pid();")).ShouldBe(tabs);
        u.ChooseFromMenu(u.TreeRow("Pooled"), T("Explorer.Refresh"));
        await Until(() => SessionsOf(h, "Pooled") == 2, "the explorer's own session");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0064")]
    public async Task A_session_template_opens_a_console_as_another_user_read_only_with_its_startup_sql()
    {
        var reader = await RoleAsync("tmpl_", "reader-pass");
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Templated");
        u.ChooseFromMenu(u.TreeRow("Templated"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.Click(T("SessionTemplate.Add"));
        u.Click(T("SessionTemplate.Add"));
        u.Click(u.Find<Button>(T("SessionTemplate.Remove")));
        u.FillField(T("SessionTemplate.Name"), "Reader");
        u.FillField(T("SessionTemplate.User"), reader);
        u.Pick(T("SessionTemplate.PasswordSource"), T("PasswordSource.Prompt"));
        u.FillField(T("SessionTemplate.Startup"), "SET application_name = 'reader-tab'");
        u.Check(T("SessionTemplate.ReadOnly"));
        h.Screenshot("90-session-templates");
        u.Click(T("DataSource.Save"));
        var template = h.Services.DataSources.All.Single().SessionTemplates.Single();
        template.ShouldBe(new SessionTemplate { Name = "Reader", User = reader, PasswordSource = PasswordSource.Prompt, ReadOnly = true, StartupScript = "SET application_name = 'reader-tab'" });

        // The console opens with the template: its own title, user, password prompt and startup SQL.
        u.Click(u.TreeRow("Templated"));
        u.ChooseFromMenu(u.TreeRow("Templated"), T("Explorer.ConsoleWithTemplate"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the template question");
        u.Answer(h, "Reader");
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Title.ShouldBe("Templated (Reader)");
        console.Source.ReadOnly.ShouldBeTrue();
        u.TypeInto(u.Find<Control>(T("Console.Editor")), "SELECT current_user || '/' || current_setting('application_name');");
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the template user's password prompt");
        u.AnswerPrompt("reader-pass");
        await Until(() => !console.IsRunning && console.Results.Count > 0, "the statement");
        console.Results.Last().Rows.Single()[0].ShouldBe($"{reader}/reader-tab");
        console.CaptureState()["template"].ShouldBe("Reader");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0193")]
    public async Task Generated_names_are_quoted_and_qualified_as_the_data_source_says()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Names");
        u.ChooseFromMenu(u.TreeRow("Names"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.QuoteAll"));
        u.Pick(T("DataSource.Qualification"), T("Qualification.Never"));
        u.Find<TextBlock>("SELECT * FROM \"Orders\";").ShouldNotBeNull("the preview shows the style");
        u.Click(T("DataSource.Save"));

        await u.ExpandSource(h, "Names");
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.ChooseFromMenu(u.TreeRow("orders"), T("Explorer.QueryInConsole"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe("SELECT * FROM \"orders\";");

        u.ChooseFromMenu(u.TreeRow("Names"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.QuoteAll"), false);
        u.Pick(T("DataSource.Qualification"), T("Qualification.ExceptDefault"));
        u.Click(T("DataSource.Save"));
        u.ChooseFromMenu(u.TreeRow("orders"), T("Explorer.QueryInConsole"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe("SELECT * FROM sales.orders;");
        await h.Services.Connections.DisconnectAllAsync();
    }

    /// <summary>Starts a new data source for the test server with a cloud password source and a user.</summary>
    private DataSourceEditorViewModel NewCloudSource(User u, Harness h, string name, string user, string passwordSource)
    {
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), name);
        u.FillField(T("DataSource.Host"), pg.Host);
        u.FillField(T("DataSource.Port"), pg.Port.ToString(CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), user);
        u.Pick(T("DataSource.PasswordSource"), T(passwordSource));
        return editor;
    }

    private static async Task TestConnection(User u, DataSourceEditorViewModel editor, Func<Task>? whileTesting = null)
    {
        u.Click(T("DataSource.Test"));
        if (whileTesting is not null)
        {
            await whileTesting();
        }

        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
    }

    [AvaloniaFact]
    [Feature("CONN-0319", "CONN-0085")]
    public async Task An_aws_iam_token_signed_with_an_access_key_signs_in()
    {
        var keys = new AwsCredentials("AKIADUDETEST", "dude/secret+key");
        using var h = new Harness(s => s.Cloud.Clock = new FixedClock(Moment));
        var user = "iam_" + Guid.NewGuid().ToString("N")[..8];
        await SqlAsync($"CREATE ROLE {user} LOGIN PASSWORD '{AwsSigner.RdsToken(keys, "eu-west-1", pg.Host, pg.Port, user, Moment)}'");
        var u = new User(h);
        var editor = NewCloudSource(u, h, "Aurora", user, "PasswordSource.AwsIam");
        u.Pick(T("Aws.Credentials"), T("Aws.Credentials.Keys"));
        u.FillField(T("Aws.AccessKeyId"), keys.AccessKeyId);
        u.FillField(T("Aws.SecretKey"), keys.SecretAccessKey);
        u.FillField(T("Aws.Region"), "eu-west-1");
        h.Screenshot("91-aws-iam");
        await TestConnection(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.All.Single();
        saved.Cloud.AwsAccessKeyId.ShouldBe(keys.AccessKeyId);
        h.Services.Secrets.Get(saved.AwsSecretKey).ShouldBe(keys.SecretAccessKey);

        // Another region signs another token: the server refuses it.
        u.FillField(T("Aws.Region"), "us-east-1");
        await TestConnection(u, editor);
        editor.StatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("CONN-0319", "CONN-0180", "CONN-0085")]
    public async Task An_aws_profile_assumes_its_role_with_an_mfa_code_and_signs_in()
    {
        var role = new AwsCredentials("ASIAROLE", "role-secret", "role-session-token");
        using var sts = new FakeHttpServer((_, _) => (200, $"""
            <AssumeRoleResponse xmlns="https://sts.amazonaws.com/doc/2011-06-15/"><AssumeRoleResult><Credentials>
            <AccessKeyId>{role.AccessKeyId}</AccessKeyId><SecretAccessKey>{role.SecretAccessKey}</SecretAccessKey><SessionToken>{role.SessionToken}</SessionToken>
            <Expiration>2026-11-20T11:30:00Z</Expiration></Credentials></AssumeRoleResult></AssumeRoleResponse>
            """));
        var folder = Directory.CreateTempSubdirectory("dude-aws").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "config"), """
            [profile analyst]
            role_arn = arn:aws:iam::123456789012:role/db-reader
            source_profile = base
            mfa_serial = arn:aws:iam::123456789012:mfa/ada
            region = eu-west-1
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "credentials"), "[base]\naws_access_key_id = AKIABASE\naws_secret_access_key = base-secret\n", TestContext.Current.CancellationToken);
        var variables = new Dictionary<string, string> { ["AWS_CONFIG_FILE"] = Path.Combine(folder, "config"), ["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(folder, "credentials"), ["AWS_ENDPOINT_URL_STS"] = sts.Url };
        foreach (var (name, value) in variables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        try
        {
            using var h = new Harness(s => s.Cloud.Clock = new FixedClock(Moment));
            var user = "iam_" + Guid.NewGuid().ToString("N")[..8];
            await SqlAsync($"CREATE ROLE {user} LOGIN PASSWORD '{AwsSigner.RdsToken(role, "eu-west-1", pg.Host, pg.Port, user, Moment)}'");
            var u = new User(h);
            var editor = NewCloudSource(u, h, "Analytics", user, "PasswordSource.AwsIam");
            u.Pick(T("Aws.Credentials"), T("Aws.Credentials.Profile"));
            u.FillField(T("Aws.Profile"), "analyst");
            u.Press(Avalonia.Input.PhysicalKey.Escape); // closes the profile suggestions
            u.FillField(T("Aws.Region"), "eu-west-1");
            await TestConnection(u, editor, async () =>
            {
                await Until(() => h.ViewModel.Prompt.IsOpen, "the MFA code prompt");
                u.AnswerPrompt("123456");
            });
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            var request = sts.Requests.Single().Body;
            request.ShouldContain("TokenCode=123456");
            request.ShouldContain("RoleArn=arn%3Aaws%3Aiam%3A%3A123456789012%3Arole%2Fdb-reader");

            // A role named in the data source is assumed with the profile's credentials.
            u.FillField(T("Aws.Role"), "arn:aws:iam::123456789012:role/other");
            await TestConnection(u, editor, async () =>
            {
                await Until(() => h.ViewModel.Prompt.IsOpen, "the MFA code prompt");
                u.AnswerPrompt("654321");
            });
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            sts.Requests.Count.ShouldBe(3);
            sts.Requests[^1].Body.ShouldContain("RoleArn=arn%3Aaws%3Aiam%3A%3A123456789012%3Arole%2Fother");
        }
        finally
        {
            foreach (var name in variables.Keys)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0319", "CONN-0180")]
    public async Task A_microsoft_entra_token_signs_in_to_azure_database_for_postgresql()
    {
        var credential = new FakeAzureCredential("eyJ0eXAiOiJKV1QifQ.entra-token");
        CloudSignIn? asked = null;
        using var h = new Harness(s => s.Cloud.AzureCredential = settings =>
        {
            asked = settings;
            return credential;
        });
        var user = await RoleAsync("entra_", "eyJ0eXAiOiJKV1QifQ.entra-token");
        var u = new User(h);
        var editor = NewCloudSource(u, h, "Azure", user, "PasswordSource.AzureEntra");
        u.FillField(T("Azure.Tenant"), "contoso.onmicrosoft.com");
        u.FillField(T("Azure.Client"), "00000000-0000-0000-0000-000000000001");
        u.Check(T("Azure.Browser"));
        await TestConnection(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        credential.Scopes.ShouldBe([CloudTokens.AzureScope]);
        asked.ShouldBe(new CloudSignIn { AzureTenantId = "contoso.onmicrosoft.com", AzureClientId = "00000000-0000-0000-0000-000000000001", AzureBrowser = true });
    }

    [AvaloniaFact]
    [Feature("CONN-0319")]
    public async Task A_google_access_token_from_application_default_credentials_signs_in_to_cloud_sql()
    {
        using var google = new FakeHttpServer((_, _) => (200, """{"access_token":"ya29.cloud-sql-token","expires_in":3599,"token_type":"Bearer"}"""));
        using var h = new Harness();
        var file = Path.Combine(h.Root, "adc.json");
        await File.WriteAllTextAsync(file, $$"""{"type":"authorized_user","client_id":"id","client_secret":"secret","refresh_token":"refresh","token_uri":"{{google.Url}}token"}""", TestContext.Current.CancellationToken);
        var user = await RoleAsync("gcp_", "ya29.cloud-sql-token");
        var u = new User(h);
        var editor = NewCloudSource(u, h, "Cloud SQL", user, "PasswordSource.GoogleCloud");
        u.Click(T("DataSource.BrowseGoogle"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the file question");
        u.AnswerPrompt(file);
        u.TextOf(T("DataSource.GoogleFile")).ShouldBe(file);
        u.FillField(T("DataSource.GoogleFile"), file); // typed in, as well
        await TestConnection(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        google.Requests.Single().Body.ShouldContain("grant_type=refresh_token");
    }

    [AvaloniaFact]
    [Feature("EXPL-0133")]
    public async Task Data_sources_and_objects_carry_coloured_tags_that_the_filter_finds()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Tagged");
        pg.Add(h, "Plain");

        // A data source's tags: typed comma-separated (a leading # is dropped), shown on their colours.
        u.Click(u.TreeRow("Tagged"));
        u.ChooseFromSubmenu(u.TreeRow("Tagged"), T("Explorer.TagsMenu"), T("Explorer.Tags"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the tags question");
        u.AnswerPrompt("prod, #billing, prod");
        h.Services.DataSources.FindByName("Tagged")!.Tags.ShouldBe(["prod", "billing"]);
        h.SourceNode("Tagged").TagChips.Select(c => c.Name).ShouldBe(["prod", "billing"]);

        // An object's tag, and its colour.
        await u.ExpandSource(h, "Plain");
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.Click(u.TreeRow("orders"));
        u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.TagsMenu"), T("Explorer.Tags"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the object's tags question");
        u.AnswerPrompt("billing");
        h.Services.Settings.Current.Explorer.ObjectTags.Single().Tags.ShouldBe(["billing"]);
        u.Click(u.TreeRow("orders"));
        u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.TagsMenu"), T("Explorer.TagColor"));
        await Until(() => h.ViewModel.Appearance.IsOpen, "the colour question");
        u.TypeInto("AppearanceColor", "#a371f7");
        u.Click("AppearanceOk");
        h.Services.Settings.Current.Explorer.TagColors["billing"].ShouldBe("#A371F7");
        h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "orders").TagChips.Single().ShouldBe(new TagChip("billing", "#A371F7"));
        h.Screenshot("98-explorer-tags");

        // With several tags, the colour question asks which tag first.
        u.Click(u.TreeRow("Tagged"));
        u.ChooseFromSubmenu(u.TreeRow("Tagged"), T("Explorer.TagsMenu"), T("Explorer.TagColor"));
        await Until(() => h.ViewModel.Choice.IsOpen, "which tag");
        u.Answer(h, "prod");
        await Until(() => h.ViewModel.Appearance.IsOpen, "the colour of prod");
        u.TypeInto("AppearanceColor", "#f85149");
        u.Click("AppearanceOk");
        h.SourceNode("Tagged").TagChips[0].Color.ShouldBe("#F85149");

        // "#tag" in the filter keeps what carries the tag: a tagged data source whole, the tagged objects of another.
        u.FillField(T("Explorer.Filter"), "#billing");
        await Until(() => h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Count() == 2, "both data sources with billing");
        u.FillField(T("Explorer.Filter"), "#prod");
        await Until(() => h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Select(n => n.Label).SequenceEqual(["Tagged"]), "only the prod data source");
        u.FillField(T("Explorer.Filter"), "#billing");
        await u.ExpandSource(h, "Plain"); // it left the tree with the last filter, so it loads again
        await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == "orders"), "the tagged table");
        h.Nodes().OfType<ObjectNode>().Where(n => n.Source.Source.Name == "Plain" && n.Model.Kind == Sdk.Metadata.ObjectKind.Table).Select(n => n.Label).ShouldBe(["orders"]);

        // Clearing an object's tags removes them.
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.Click(u.TreeRow("orders"));
        u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.TagsMenu"), T("Explorer.Tags"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the tags question again");
        u.AnswerPrompt(string.Empty);
        h.Services.Settings.Current.Explorer.ObjectTags.ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }
}
