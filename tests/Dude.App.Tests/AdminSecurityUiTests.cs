using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>What an administrator and a security-minded user set up: trusted commands, restrictions, encrypted and supplied data sources.</summary>
public class AdminSecurityUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    /// <summary>A harness whose machine-wide folder holds <paramref name="policy"/> (and the given administrator files).</summary>
    internal static Harness WithPolicy(string policy, Action<AppServices>? before = null, Action<string>? admin = null) =>
        new(paths: p => p with { SystemConfig = Path.Combine(p.Config, "..", "system") }, configure: s =>
        {
            before?.Invoke(s);
            var folder = Path.GetDirectoryName(s.Paths.AdminPolicyFile!)!;
            Directory.CreateDirectory(folder);
            File.WriteAllText(s.Paths.AdminPolicyFile!, policy);
            admin?.Invoke(folder);
            s.Settings.Load();
            s.DataSources.LoadProvisioned(s.Paths.ProvisionedDataSources);
        });

    /// <summary>Selects the data source in the explorer, opens a console on it and types the SQL.</summary>
    private static QueryConsoleViewModel Console(User u, Harness h, string source, string sql)
    {
        u.Click(u.TreeRow(source));
        u.Press(PhysicalKey.Q, Ctrl | RawInputModifiers.Shift);
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.Click(h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.DataContext == console));
        u.SelectAllAndType(sql);
        return console;
    }

    [AvaloniaFact]
    [Feature("ADMN-0018")]
    public async Task A_shell_command_runs_only_once_the_user_trusts_it_and_the_list_stays_editable()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "Scripted", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.Command, PasswordCommand = "echo dude-test-pw" });
        h.ViewModel.Factory.Explorer.Rebuild();
        u.OpenSettingsPage(T("Settings.Page.Passwords"));
        u.Check(T("Settings.ConfirmShellCommands"));
        h.Services.Settings.Current.Security.ConfirmShellCommands.ShouldBeTrue();

        // Refused: the command does not run and the connection says why.
        var console = Console(u, h, "Scripted", "select 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the command question");
        h.ViewModel.Confirm.Title.ShouldBe(T("Trust.CommandTitle"));
        h.ViewModel.Confirm.Message.ShouldBe(Loc.Instance.Format("Trust.Command", "echo dude-test-pw"));
        h.Screenshot("90-trust-command");
        u.Click(u.Find<Button>(T("Common.No")));
        await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains("not trusted", StringComparison.Ordinal)), "the refused command");
        h.Services.TrustedCommands.All.ShouldBeEmpty();

        // Trusted: it runs (the server is not there, so the connection fails after it) and is remembered.
        var lines = console.Output.Count;
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question again");
        u.Click(u.Find<Button>(T("Common.Yes")));
        await Until(() => !console.IsRunning && console.Output.Count > lines, "the connection after the command");
        h.Services.TrustedCommands.All.ShouldBe(["echo dude-test-pw"]);
        lines = console.Output.Count;
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Output.Count > lines, "the connection without a question");
        h.ViewModel.Confirm.IsOpen.ShouldBeFalse();

        // The list is a file the user edits in Settings.
        u.OpenSettingsPage(T("Settings.Page.Network"));
        u.OpenSettingsPage(T("Settings.Page.Passwords"));
        u.Find<TextBox>(T("Settings.TrustedCommands")).Text.ShouldNotBeNull().ShouldContain("echo dude-test-pw");
        u.Fill(T("Settings.TrustedCommands"), "# nothing trusted");
        u.Click(T("Settings.SaveTrustedCommands"));
        h.Services.TrustedCommands.All.ShouldBeEmpty();
        File.ReadAllText(h.Services.TrustedCommands.File).ShouldStartWith("# nothing trusted");
        h.Services.Notifications.History[0].Message.ShouldBe(T("Settings.TrustedCommandsSaved"));
    }

    [AvaloniaFact]
    [Feature("ADMN-0028")]
    public async Task Administrator_restrictions_stop_features_and_say_why()
    {
        using var h = WithPolicy("""{ "restrictions": ["scriptExecution", "dataSourceEditing", "savePasswords"] }""",
            before: s => s.DataSources.Save(new DataSource { Name = "Kept", Host = "127.0.0.1", Port = 1 }));
        var u = new User(h);
        h.ViewModel.Factory.Explorer.Rebuild();

        // Settings lists what is restricted.
        u.OpenSettingsPage(T("Settings.Page.Passwords"));
        var list = h.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RestrictionList");
        list.Text.ShouldBe(string.Join(", ", T("Policy.Restriction.ScriptExecution"), T("Policy.Restriction.SavePasswords"), T("Policy.Restriction.DataSourceEditing")));
        h.Screenshot("91-restrictions");

        // Data sources cannot be changed or deleted, but they open read-only.
        u.ChooseFromMenu(u.TreeRow("Kept"), T("Explorer.Edit"));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        editor.IsReadOnly.ShouldBeTrue();
        h.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ReadOnlyBanner").IsVisible.ShouldBeTrue();
        u.Find<Button>(T("DataSource.Save")).IsEnabled.ShouldBeFalse();
        editor.Save(); // a shortcut or a script would still be refused
        editor.Status.ShouldBe(T("Policy.DataSourceEditing"));
        u.ChooseFromMenu(u.TreeRow("Kept"), T("Explorer.Delete"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the delete question");
        u.Click(u.Find<Button>(T("Common.Yes")));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Policy.DataSourceEditing")), "the refusal");
        u.TreeRow("Kept").ShouldNotBeNull();

        // SQL does not run: the console says so before connecting.
        var console = Console(u, h, "Kept", "select 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.Output.Contains(Loc.Instance.Format("Policy.Blocked", T("Policy.Restriction.ScriptExecution"))), "the blocked run");
        h.Services.Connections.Open.ShouldBeEmpty();

        // Passwords are not saved.
        h.Services.Secrets.Set("anything", "secret");
        h.Services.Secrets.Get("anything").ShouldBeNull();
        h.Services.Secrets.Persists.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("ADMN-0026")]
    public async Task Encrypted_data_sources_ask_for_their_password_when_dude_starts()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                h.Services.DataSources.Save(new DataSource { Name = "Secretive", Host = "db.internal" });
                u.OpenSettingsPage(T("Settings.Page.Passwords"));
                u.Click(T("Settings.SetDataSourcesPassword"));
                h.ViewModel.Prompt.Title.ShouldBe(T("Settings.EncryptDataSourcesAsk"));
                u.Press(PhysicalKey.Escape); // cancelled: nothing changes
                h.Services.DataSources.IsEncrypted.ShouldBeFalse();
                u.Click(T("Settings.SetDataSourcesPassword"));
                u.Answer("open sesame");
                h.Services.DataSources.IsEncrypted.ShouldBeTrue();
                u.Find<TextBlock>(T("Settings.DataSourcesEncrypted")).IsVisible.ShouldBeTrue();
                File.ReadAllText(h.Services.DataSources.File).ShouldNotContain("db.internal");
                h.Screenshot("92-encrypted-data-sources");
            }

            // The next start asks; a wrong password asks again; cancelling leaves them locked, with a way back.
            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                await Until(() => h.ViewModel.Prompt.IsOpen, "the password question");
                h.ViewModel.Prompt.Title.ShouldBe(T("DataSources.Unlock"));
                h.Services.DataSources.All.ShouldBeEmpty();
                u.Answer("wrong");
                await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("DataSources.WrongPassword")), "the wrong password");
                await Until(() => h.ViewModel.Prompt.IsOpen, "the question again");
                u.Press(PhysicalKey.Escape);
                await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("DataSources.Locked")), "the locked notice");
                u.Click(u.Find<Button>(T("DataSources.UnlockAction")));
                await Until(() => h.ViewModel.Prompt.IsOpen, "the question from the notice");
                u.Answer("open sesame");
                await Until(() => !h.Services.DataSources.IsLocked, "the unlocked data sources");
                u.TreeRow("Secretive").ShouldNotBeNull();

                // An empty password stores them in plain JSON again.
                u.OpenSettingsPage(T("Settings.Page.Passwords"));
                u.Click(T("Settings.SetDataSourcesPassword"));
                u.Click(u.Find<Button>(T("Common.Ok")));
                h.Services.DataSources.IsEncrypted.ShouldBeFalse();
                File.ReadAllText(h.Services.DataSources.File).ShouldContain("db.internal");
            }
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
    [Feature("ADMN-0027")]
    public async Task Data_sources_supplied_by_the_administrator_are_listed_but_read_only()
    {
        using var h = WithPolicy("{}", admin: folder =>
        {
            Directory.CreateDirectory(Path.Combine(folder, "data-sources"));
            File.WriteAllText(Path.Combine(folder, "data-sources", "company.json"), """
                { "dataSources": [ { "name": "Warehouse", "folder": "Company", "host": "${env:DUDE_WAREHOUSE_HOST}", "database": "dw", "passwordSource": "Prompt" } ] }
                """);
            File.WriteAllText(Path.Combine(folder, "data-sources", "broken.json"), "{ nope");
        });
        var u = new User(h);
        h.ViewModel.Factory.Explorer.Rebuild();
        u.Open("Company");
        u.TreeRow("Warehouse").ShouldNotBeNull();
        h.Services.ProvisioningProblems.ShouldBeEmpty(); // loaded by the test after start: the start found none

        u.ChooseFromMenu(u.TreeRow("Warehouse"), T("Explorer.Edit"));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        editor.ReadOnlyReason.ShouldBe(T("DataSource.Managed"));
        u.Find<Button>(T("DataSource.Save")).IsEnabled.ShouldBeFalse();
        h.Screenshot("93-managed-data-source");

        u.ChooseFromMenu(u.TreeRow("Warehouse"), T("Explorer.Delete"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the delete question");
        u.Click(u.Find<Button>(T("Common.Yes")));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == Loc.Instance.Format("Policy.Managed", "Warehouse")), "the refusal");
        u.TreeRow("Warehouse").ShouldNotBeNull();
        File.Exists(h.Services.DataSources.File).ShouldBeFalse("nothing of the administrator's is saved as the user's");

        // A restart reads the folder again and reports the file it could not read.
        using var again = new Harness(root: h.Root, paths: p => p with { SystemConfig = h.Services.Paths.SystemConfig });
        again.Services.ProvisioningProblems.ShouldHaveSingleItem().ShouldStartWith("broken.json");
        again.Services.Notifications.History.ShouldContain(n => n.Title == T("Policy.Provisioned"));
        again.Services.DataSources.FindByName("Warehouse").ShouldNotBeNull().Managed.ShouldBeTrue();
    }

    private sealed class Nameless
    {
        public override string? ToString() => null;
    }

    [AvaloniaFact]
    [Feature("ADMN-0039", "ADMN-0028")]
    public void The_runner_checks_every_statement_first_and_prints_values_plainly()
    {
        var dialect = Dude.Drivers.PostgreSql.PostgresDriver.Instance.Dialect;
        var read = new Dude.Core.Cli.RunRequest("Shop", "-");
        ScriptCommand.Refusal("select 1; @echo hi", dialect, read).ShouldBeNull();
        ScriptCommand.Refusal("select 1; drop table t", dialect, read).ShouldNotBeNull().ShouldContain("DROP");
        ScriptCommand.Refusal("drop table t", dialect, read with { AllowWrites = true }).ShouldNotBeNull().ShouldContain("--allow-ddl");
        ScriptCommand.Refusal("drop table t; delete from t", dialect, read with { AllowDdl = true }).ShouldBeNull();
        ScriptCommand.Refusal("delete from t", dialect, read).ShouldNotBeNull().ShouldContain("DELETE");
        ScriptCommand.Refusal("delete from t", dialect, read with { AllowWrites = true }).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ScriptCommand.Refusal("select 1", dialect, null!));

        ScriptCommand.Text(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1))).ShouldBe("2026-01-02T03:04:05.0000000+01:00");
        ScriptCommand.Text(new Nameless()).ShouldBeEmpty();
        ScriptCommand.Text(1.5m).ShouldBe("1.5");
        ScriptCommand.Text("text").ShouldBe("text");
        ScriptCommand.Text(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)).ShouldBe("2026-01-02T03:04:05.0000000Z");
        ScriptCommand.Text(new byte[] { 0xAB, 0x01 }).ShouldBe("\\xab01");

        using var h = new Harness();
        var source = new DataSource { Name = "Mine", Restrictions = new ConnectionRestrictions { NoImport = true } };
        h.Services.Refusal(Restriction.Export, source).ShouldBeNull();
        h.Services.Refusal(Restriction.Import, source).ShouldBe(Loc.Instance.Format("Policy.SourceBlocked", "Mine", T("Policy.Restriction.Import")));
        h.Services.Allows(Restriction.Copy).ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => PolicyGuard.Refusal(null!, Restriction.Copy, source));
        Should.Throw<ArgumentNullException>(() => PolicyGuard.Allows(null!, Restriction.Copy));
    }
}
