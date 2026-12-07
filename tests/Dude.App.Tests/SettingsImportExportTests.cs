using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sql.Editing;

namespace Dude.App.Tests;

/// <summary>Code styles and templates written to and read from files: no file dialog, a dialog cancelled, JSON, snippet XML and a file that is neither.</summary>
public class SettingsImportExportTests
{
    [AvaloniaFact]
    public async Task Code_styles_and_templates_go_to_files_and_come_back()
    {
        using var h = new Harness();
        var console = new ConsoleSettingsViewModel(h.Services);

        // No window to show a file dialog: nothing happens.
        await console.ExportCodeStyleCommand.ExecuteAsync(null);
        await console.ImportCodeStyleCommand.ExecuteAsync(null);
        await console.ExportTemplatesCommand.ExecuteAsync(null);
        await console.ImportTemplatesCommand.ExecuteAsync(null);

        // The dialogs cancelled: nothing either.
        var dialogs = new FakeFileDialogs();
        console.Dialogs = () => dialogs;
        await console.ExportCodeStyleCommand.ExecuteAsync(null);
        await console.ImportCodeStyleCommand.ExecuteAsync(null);
        await console.ExportTemplatesCommand.ExecuteAsync(null);
        await console.ImportTemplatesCommand.ExecuteAsync(null);
        dialogs.Asked.Count.ShouldBe(4);

        // Written and read back.
        var style = Path.Combine(h.Root, "codestyle.json");
        dialogs.SaveAs.Enqueue(style);
        await console.ExportCodeStyleCommand.ExecuteAsync(null);
        File.Exists(style).ShouldBeTrue();
        dialogs.Files.Enqueue([style]);
        await console.ImportCodeStyleCommand.ExecuteAsync(null);

        // A file that is no code style changes nothing and says so.
        var broken = Path.Combine(h.Root, "broken.json");
        await File.WriteAllTextAsync(broken, "{ not json", TestContext.Current.CancellationToken);
        dialogs.Files.Enqueue([broken]);
        await console.ImportCodeStyleCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldContain(n => n.Severity == Core.Notifications.NotificationSeverity.Error);

        // Templates: one of the user's, exported and imported again (replacing it), then a code snippet file.
        console.Templates.Add(new TemplateRow(new SqlTemplate("mine", "My template", "SELECT 1"), () => { }));
        var templates = Path.Combine(h.Root, "templates.json");
        dialogs.SaveAs.Enqueue(templates);
        await console.ExportTemplatesCommand.ExecuteAsync(null);
        dialogs.Files.Enqueue([templates]);
        await console.ImportTemplatesCommand.ExecuteAsync(null);
        console.Templates.Count(t => t.Name == "mine").ShouldBe(1);
        var snippet = Path.Combine(h.Root, "top.snippet");
        await File.WriteAllTextAsync(snippet, """
            <?xml version="1.0" encoding="utf-8"?>
            <CodeSnippets xmlns="http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet">
              <CodeSnippet Format="1.0.0">
                <Header><Title>Top rows</Title><Shortcut>top</Shortcut></Header>
                <Snippet><Code Language="SQL"><![CDATA[SELECT TOP 10 * FROM t]]></Code></Snippet>
              </CodeSnippet>
            </CodeSnippets>
            """, TestContext.Current.CancellationToken);
        dialogs.Files.Enqueue([snippet]);
        await console.ImportTemplatesCommand.ExecuteAsync(null);
        console.Templates.ShouldContain(t => t.Name == "top");
        h.Services.Settings.Current.Templates.ShouldContain(t => t.Name == "top");
    }

    [AvaloniaFact]
    public void Permissions_quick_list_clashes_saved_secrets_and_restored_pages_at_their_edges()
    {
        using var h = new Harness();
        var settings = h.ViewModel.Settings;

        // A permission chosen as nothing keeps the rule's action.
        settings.PermissionType = Core.Connections.ConnectionTypes.Production;
        settings.QueryPermission = null!;
        settings.DataChangePermission = null!;
        settings.StructurePermission = null!;
        settings.OtherPermission = null!;
        var rule = h.Services.Settings.Current.Permissions.Rules.ShouldHaveSingleItem();
        rule.ConnectionType.ShouldBe(Core.Connections.ConnectionTypes.Production);

        // A permission chosen sets the rule's action.
        var refuse = settings.PermissionActions[^1];
        settings.QueryPermission = refuse;
        settings.DataChangePermission = refuse;
        settings.StructurePermission = refuse;
        settings.OtherPermission = refuse;
        rule = h.Services.Settings.Current.Permissions.Rules.ShouldHaveSingleItem(); // each change is saved, and read back
        (rule.Query, rule.DataChange, rule.Structure, rule.Other).ShouldBe((refuse.Value, refuse.Value, refuse.Value, refuse.Value));

        // A quick list's shortcut taken by a command, and by a binding of a command that no longer exists.
        h.Services.Settings.Current.Shortcuts["no.such.command"] = ["Ctrl+Alt+Shift+F9"];
        var commandId = h.Services.Commands.All.First().Id;
        h.Services.Settings.Current.Shortcuts[commandId] = ["Ctrl+Alt+Shift+F9"];
        settings.AddQuickList();
        var row = settings.QuickLists[^1];
        row.Shortcut = "Ctrl+Alt+Shift+F9";
        row.Conflict.ShouldNotBeNull().ShouldContain("no.such.command");
        row.Conflict.ShouldContain(h.Services.Commands.All.First().Title);

        // An SSH password saved without its hop number is the first hop's.
        var source = h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Tunnelled" });
        h.Services.Secrets.Set($"datasource:{source.Id:N}:ssh", "hop");
        settings.RefreshSavedSecrets();
        settings.SavedSecrets.ShouldContain(r => r.Label == Dude.App.Localization.Loc.Instance.Format("Settings.SecretSsh", "Tunnelled", 1));
        h.Services.Secrets.Set(source.SshSecretKey(1), "second hop");
        settings.RefreshSavedSecrets();
        settings.SavedSecrets.ShouldContain(r => r.Label == Dude.App.Localization.Loc.Instance.Format("Settings.SecretSsh", "Tunnelled", 2));

        // Run configurations: a name cleared, a data source chosen and cleared; changes register the commands with or without windows.
        var runs = settings.RunConfigurations;
        runs.Add();
        var run = runs.Rows[^1];
        run.Name = null!;
        run.Name.ShouldBeEmpty();
        run.Source = null;
        run.Source.ShouldBeNull();
        run.Source = source;
        run.Source.ShouldBe(source);
        run.Source = null;
        run.Source.ShouldBeNull();
        runs.Changed!();
        new MainWindowViewModel(h.Services).Settings.RunConfigurations.Changed!();

        // A restored tab without a page, or with one that no longer exists, stays where it is.
        var page = settings.SelectedPage;
        settings.RestoreState(new Dictionary<string, string>());
        settings.RestoreState(new Dictionary<string, string> { ["page"] = "no-such-page" });
        settings.SelectedPage.ShouldBe(page);
    }
}
