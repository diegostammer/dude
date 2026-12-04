using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>Connection actions of the explorer: connect or disconnect several data sources, reconnect, new window, change password.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>Asks a question with several answers; returns the index of the answer (the last one cancels).</summary>
    public Func<string, string, IReadOnlyList<string>, Task<int>>? Choose { get; set; }

    /// <summary>Raised to open a data source in a window of its own.</summary>
    public event EventHandler<DataSource>? NewWindowRequested;

    /// <summary>Raised to open the catalog of products a new connection can start from.</summary>
    public event EventHandler? CatalogRequested;

    [RelayCommand]
    public void OpenCatalog() => CatalogRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The selected data source nodes, or the one the selection is in.</summary>
    private IReadOnlyList<DataSourceNode> TargetSources => SelectedSourceNodes is { Count: > 0 } many ? many : SelectedSource is { } one ? [one] : [];

    /// <summary>Connects every selected data source (and shows its objects).</summary>
    [RelayCommand]
    public async Task Connect()
    {
        foreach (var node in TargetSources.Where(n => !n.IsConnected))
        {
            node.IsExpanded = true;
            await node.LoadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Disconnects every selected data source, asking what to do with open transactions first.</summary>
    [RelayCommand]
    public async Task Disconnect()
    {
        foreach (var node in TargetSources)
        {
            if (!await SettleTransactionsAsync(node).ConfigureAwait(true))
            {
                return;
            }

            await DisconnectAsync(node).ConfigureAwait(true);
        }
    }

    /// <summary>Closes and opens the connections of the selected data source again (invalidate and reconnect).</summary>
    [RelayCommand]
    public async Task Reconnect()
    {
        if (SelectedSource is { } node && await SettleTransactionsAsync(node).ConfigureAwait(true))
        {
            await DisconnectAsync(node).ConfigureAwait(true);
            await node.RefreshAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public void OpenInNewWindow()
    {
        if (SelectedSource is { } node)
        {
            NewWindowRequested?.Invoke(this, node.Source);
        }
    }

    /// <summary>
    /// Before closing connections that hold an uncommitted transaction: asks whether to commit or roll it back, or
    /// to keep the connection. False when the user cancelled.
    /// </summary>
    private async Task<bool> SettleTransactionsAsync(DataSourceNode node)
    {
        var open = Services.Connections.Open
            .Where(c => c.Source.Id == node.Source.Id && c.Session.IsOpen && c.Session.TransactionStatus != TransactionStatus.Idle)
            .ToList();
        if (open.Count == 0)
        {
            return true;
        }

        var choice = Choose is null ? 1 : await Choose(
            Loc.Instance["Explorer.OpenTransaction"],
            Loc.Instance.Format("Explorer.OpenTransactionBody", node.Source.Name),
            [Loc.Instance["Console.Commit"], Loc.Instance["Console.Rollback"], Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
        if (choice is not (0 or 1))
        {
            return false;
        }

        foreach (var connection in open)
        {
            await (choice == 0 ? connection.Session.CommitAsync() : connection.Session.RollbackAsync()).ConfigureAwait(true);
        }

        return true;
    }

    /// <summary>Changes the database password of the selected data source's user, and the saved password with it.</summary>
    [RelayCommand]
    public async Task ChangePassword()
    {
        if (SelectedSource is not { } node || AskSecret is null)
        {
            return;
        }

        var title = Loc.Instance["Explorer.ChangePassword"];
        if (await AskSecret(Loc.Instance["Explorer.NewPassword"]).ConfigureAwait(true) is not { Length: > 0 } password
            || await AskSecret(Loc.Instance["Explorer.RepeatPassword"]).ConfigureAwait(true) is not { } repeated)
        {
            return;
        }

        if (repeated != password)
        {
            Services.Notifications.Post(title, Loc.Instance["Explorer.PasswordsDiffer"], NotificationSeverity.Warning, "connections");
            return;
        }

        try
        {
            var connection = await MetadataConnectionAsync(node.Source).ConfigureAwait(true);
            var dialect = Services.Drivers.Get(node.Source.DriverId).Dialect;
            await foreach (var e in connection.Session.ExecuteAsync($"ALTER ROLE CURRENT_USER PASSWORD {dialect.StringLiteral(password)}").ConfigureAwait(true))
            {
                if (e is RequestCompleted { Error: { } error })
                {
                    throw new ConnectionException(error.Text);
                }
            }
        }
        catch (Exception e) when (e is ConnectionException or InvalidOperationException or IOException or System.Data.Common.DbException)
        {
            Services.Notifications.Post(title, e.Message, NotificationSeverity.Error, "connections");
            return;
        }

        // The next connection must use the new password: remember it where this data source keeps passwords.
        var source = ConnectionManager.Effective(node.Source, Services.DataSources);
        if (source.PasswordSource == PasswordSource.Saved && source.PasswordStorage != PasswordStorage.Never)
        {
            (source.PasswordStorage == PasswordStorage.UntilRestart ? Services.SessionSecrets : Services.Secrets).Set(node.Source.SecretKey, password);
        }

        Services.Notifications.Post(title, Loc.Instance.Format("Explorer.PasswordChanged", node.Source.Name), NotificationSeverity.Success, "connections");
    }
}
