using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// Both sides of the data source editor's small decisions: a pasted URL with or without a socket path, a port or an
/// application name; copying and testing with or without a listener or a valid form; renaming the active variant or
/// another; saving as a template at each step; properties carried to another driver; a password from the environment.
/// </summary>
public class ConnectionEditorEdgeTests
{
    /// <summary>Reads URLs the way the test says: "socket" without a path, "socketpath", a port, an application name.</summary>
    private sealed class UrlDriver : IDriver
    {
        public DriverInfo Info { get; } = new() { Id = "urltest", Name = "URL test", DefaultPort = 4323, UrlSchemes = ["urltest"] };

        public SqlDialect Dialect { get; } = new() { Name = "urltest" };

        public ConnectionSettings ParseUrl(string url) => new()
        {
            DriverId = "urltest",
            Host = "parsed-host",
            Transport = url.Contains("socket", StringComparison.Ordinal) ? Transport.Socket : Transport.Tcp,
            SocketPath = url.Contains("socketpath", StringComparison.Ordinal) ? "/run/db.sock" : null,
            Port = url.Contains("port", StringComparison.Ordinal) ? 6000 : null,
            ApplicationName = url.Contains("app", StringComparison.Ordinal) ? "reporting" : new ConnectionSettings { DriverId = "urltest" }.ApplicationName,
        };

        public string BuildUrl(ConnectionSettings settings) => "urltest://" + settings.Host;

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
            throw new ConnectionException("The URL test driver does not connect.");
    }

    [AvaloniaFact]
    [Feature("CONN-0043")]
    public void A_pasted_url_fills_the_form_from_what_it_holds()
    {
        using var h = new Harness(s => s.Drivers.Register(new UrlDriver()));
        var editor = new DataSourceEditorViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "u", DriverId = "urltest", Host = "typed-host" }));

        // A socket without a path keeps the host typed; no port leaves the port empty; DUDE's own application name is no property.
        editor.Url = "urltest://socket";
        (editor.Host, editor.Port).ShouldBe(("typed-host", string.Empty));
        editor.Properties.ShouldNotContain("application_name");

        // A socket path, a port and an application name of its own.
        editor.Url = "urltest://socketpath-port-app";
        (editor.Host, editor.Port).ShouldBe(("/run/db.sock", "6000"));
        editor.Properties.ShouldContain("application_name=reporting");

        // TCP: the URL's host.
        editor.Url = "urltest://tcp";
        editor.Host.ShouldBe("parsed-host");
    }

    [AvaloniaFact]
    [Feature("CONN-0043")]
    public async Task Copying_testing_and_templates_with_or_without_a_listener_a_valid_form_or_an_answer()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "e", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var editor = new DataSourceEditorViewModel(h.Services, source);

        // The URL copied: nobody listening, then a listener.
        editor.CopyUrl();
        editor.Status.ShouldBe(T("DataSource.UrlCopied"));
        var copied = new List<string>();
        editor.CopyRequested += (_, url) => copied.Add(url);
        editor.CopyUrl();
        copied.ShouldHaveSingleItem();

        // Testing a form that does not build reports why and connects nowhere.
        editor.Port = "not a port";
        await editor.TestAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Port = "1";
        await editor.TestAsync();
        editor.StatusIsError.ShouldBeTrue("nothing listens on port 1");

        // Saved as a template: no question to ask, a form that does not build, no answer, a blank one, then a name.
        await editor.SaveAsTemplate();
        var answers = new Queue<string?>([null, "  ", "kept"]);
        editor.AskText = (_, _) => Task.FromResult(answers.Dequeue());
        editor.Port = "not a port";
        await editor.SaveAsTemplate();
        answers.Count.ShouldBe(3, "a form that does not build asks nothing");
        editor.Port = "1";
        await editor.SaveAsTemplate();
        await editor.SaveAsTemplate();
        h.Services.Templates.All.ShouldBeEmpty();
        await editor.SaveAsTemplate();
        h.Services.Templates.All.ShouldHaveSingleItem().Name.ShouldBe("kept");
    }

    [AvaloniaFact]
    [Feature("CONN-0239")]
    public async Task Renaming_the_active_variant_moves_the_active_one_and_renaming_another_does_not()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "v",
            Host = "primary",
            Port = 5432,
            ActiveVariant = "first",
            Variants = [new ConnectionVariant { Name = "first", Host = "one" }, new ConnectionVariant { Name = "second", Host = "two" }],
        });
        var answers = new Queue<string?>(["renamed", "other"]);
        var editor = new DataSourceEditorViewModel(h.Services, source) { AskText = (_, _) => Task.FromResult(answers.Dequeue()) };
        editor.ActiveVariant.ShouldBe("first");
        editor.EditedVariant = editor.VariantChoices.Single(c => c.Value == "first");
        await editor.RenameVariant();
        editor.ActiveVariant.ShouldBe("renamed");
        editor.EditedVariant = editor.VariantChoices.Single(c => c.Value == "second");
        await editor.RenameVariant();
        editor.ActiveVariant.ShouldBe("renamed");
        editor.VariantChoices.Select(c => c.Value).ShouldContain("other");
    }

    [AvaloniaFact]
    [Feature("CONN-0043")]
    public void Properties_move_to_another_driver_without_nameless_lines_and_an_environment_password_is_checked_when_owned()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "p", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var editor = new DataSourceEditorViewModel(h.Services, source)
        {
            Properties = "=nameless\nkept=yes\nno equals sign",
        };
        editor.DriverChoice = editor.Drivers.First(d => d.Value == "mysql");
        editor.Properties.ShouldContain("kept=yes");
        editor.Properties.ShouldNotContain("nameless");

        // A password from an environment variable: checked when the data source has its own credentials, not with a profile.
        editor.PasswordSourceChoice = editor.PasswordSources.Single(p => p.Value == PasswordSource.Environment);
        editor.PasswordCommand = string.Empty;
        editor.Problems.ShouldContain(p => p.Text == T("Problem.NoVariable"));
        var profile = h.Services.DataSources.SaveCredentialProfile(new CredentialProfile { Name = "shared", User = "ro" });
        editor.CredentialProfile = editor.CredentialProfiles.Single(c => c.Value == profile.Id);
        editor.Problems.ShouldNotContain(p => p.Text == T("Problem.NoVariable"));
    }

    private static string T(string key) => Dude.App.Localization.Loc.Instance[key];
}
