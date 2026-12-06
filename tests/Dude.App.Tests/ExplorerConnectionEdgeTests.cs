using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>
/// The explorer's connection commands at their edges on PostgreSQL: nothing selected or nobody to ask, a session
/// template chosen with nobody to open its console, a variant switched while the explorer holds its own connection, and
/// a disconnect with a transaction open and nobody to ask (rolled back).
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerConnectionEdgeTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("CONN-0064", "CONN-0126", "CONN-0125")]
    public async Task Templates_variants_and_open_transactions_are_handled_with_or_without_anybody_to_ask()
    {
        using var h = new Harness();
        var added = pg.Add(h);
        var saved = h.Services.DataSources.Save(added with
        {
            SessionTemplates = [new SessionTemplate { Name = "reader", ReadOnly = true }],
            Variants = [new ConnectionVariant { Name = "again", Host = added.Host, Port = added.Port }],
        });
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == saved.Id);

        // Nothing selected, then nobody to ask: nothing happens.
        await explorer.OpenConsoleWithTemplateCommand.ExecuteAsync(null);
        await explorer.SwitchVariantCommand.ExecuteAsync(null);
        explorer.Selected = node;
        await explorer.OpenConsoleWithTemplateCommand.ExecuteAsync(null);
        await explorer.SwitchVariantCommand.ExecuteAsync(null);

        // The template chosen: its console is asked for, by nobody, then by a listener.
        explorer.Choose = (_, _, _) => Task.FromResult(0);
        await explorer.OpenConsoleWithTemplateCommand.ExecuteAsync(null);
        DataSource? console = null;
        explorer.ConsoleRequested += (_, source) => console = source;
        await explorer.OpenConsoleWithTemplateCommand.ExecuteAsync(null);
        console.ShouldNotBeNull().ReadOnly.ShouldBeTrue();

        // Loaded, the explorer holds its own connection; switching the variant closes it and reconnects with the variant.
        await node.LoadAsync();
        node.IsConnected.ShouldBeTrue();
        explorer.Choose = (_, _, _) => Task.FromResult(1);
        await explorer.SwitchVariantCommand.ExecuteAsync(null);
        h.Services.DataSources.Find(saved.Id)!.ActiveVariant.ShouldBe("again");
        node.IsConnected.ShouldBeFalse();

        // A transaction left open, nobody to ask: disconnecting rolls it back.
        explorer.Choose = null;
        var connection = await h.Services.Connections.OpenAsync(saved, h.Services.DataSources); // the default route: its password is known
        await foreach (var _ in connection.Session.ExecuteAsync("BEGIN; CREATE TEMP TABLE pending (id int)"))
        {
        }

        connection.Session.TransactionStatus.ShouldNotBe(Sdk.Sessions.TransactionStatus.Idle);
        explorer.Selected = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == saved.Id);
        await explorer.DisconnectCommand.ExecuteAsync(null);
        connection.Session.TransactionStatus.ShouldBe(Sdk.Sessions.TransactionStatus.Idle);

        // Asked: cancelled keeps the transaction open, a commit ends it.
        connection = await h.Services.Connections.OpenAsync(saved, h.Services.DataSources);
        await foreach (var _ in connection.Session.ExecuteAsync("BEGIN; CREATE TEMP TABLE kept (id int)"))
        {
        }

        explorer.Choose = (_, _, answers) => Task.FromResult(answers.Count - 1);
        await explorer.DisconnectCommand.ExecuteAsync(null);
        connection.Session.TransactionStatus.ShouldNotBe(Sdk.Sessions.TransactionStatus.Idle);
        explorer.Choose = (_, _, _) => Task.FromResult(0);
        await explorer.DisconnectCommand.ExecuteAsync(null);
        connection.Session.TransactionStatus.ShouldBe(Sdk.Sessions.TransactionStatus.Idle);
        await h.Services.Connections.DisconnectAllAsync();
    }
}
