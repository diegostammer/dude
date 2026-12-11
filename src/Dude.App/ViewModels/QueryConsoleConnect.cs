using System.Globalization;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>
/// sqlcmd's ":connect server[\instance][,port] [-l seconds] [-U login [-P password]]" in a SQL Server console: the
/// batches after it run on that server. The server is a saved data source of the same driver when one has that name or
/// host (its credentials are used), otherwise the console's data source pointed at that server; -U and -P give the
/// login. The sessions opened are closed when the script ends.
/// </summary>
public sealed partial class QueryConsoleViewModel
{
    private readonly List<Connection> _scriptConnections = [];

    /// <summary>What a ":connect" line asks for.</summary>
    internal sealed record ConnectTarget(string Server, string Host, int? Port, string? Instance, string? Login, string? Password, int? Timeout);

    /// <summary>Reads the arguments of ":connect"; null without a server.</summary>
    internal static ConnectTarget? ParseConnect(string arguments)
    {
        var words = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words[0].StartsWith('-'))
        {
            return null;
        }

        string? login = null, password = null;
        int? timeout = null;
        for (var i = 1; i + 1 < words.Length; i++)
        {
            switch (words[i])
            {
                case "-U":
                    login = words[++i];
                    break;
                case "-P":
                    password = words[++i];
                    break;
                case "-l" when int.TryParse(words[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds):
                    timeout = seconds;
                    i++;
                    break;
            }
        }

        var server = words[0].Trim('"');
        var (address, port) = server.Split(',') is [var a, var p] && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? (a, (int?)number) : (server, null);
        var (host, instance) = address.Split('\\') is [var h, var n] ? (h, n) : (address, null);
        return new ConnectTarget(server, host, port, instance, login, password, timeout);
    }

    /// <summary>The data source a ":connect" reaches: a saved one with that name or address, else this console's moved there.</summary>
    internal DataSource ConnectSource(ConnectTarget target)
    {
        var same = _services.DataSources.All.Where(s => s.DriverId == Source.DriverId).ToList();
        var source = same.FirstOrDefault(s => s.Name.Equals(target.Server, StringComparison.OrdinalIgnoreCase))
            ?? same.FirstOrDefault(s => s.Host.Equals(target.Host, StringComparison.OrdinalIgnoreCase) && (target.Port is null || s.Port == target.Port))
            ?? Source with { Id = Guid.NewGuid(), Name = target.Server, Host = target.Host, Port = target.Port, Properties = new(Source.Properties, StringComparer.OrdinalIgnoreCase) };
        if (target.Instance is not null)
        {
            source = source with { Properties = new(source.Properties, StringComparer.OrdinalIgnoreCase) { ["instance"] = target.Instance } };
        }

        if (target.Timeout is { } timeout)
        {
            source = source with { ConnectTimeoutSeconds = timeout };
        }

        return target.Login is null ? source : source with { Id = Guid.NewGuid(), User = target.Login, PasswordSource = target.Password is null ? PasswordSource.Prompt : PasswordSource.Saved };
    }

    async Task<IDbSession?> IScriptHost.ConnectAsync(string arguments, CancellationToken cancellationToken)
    {
        if (ParseConnect(arguments) is not { } target)
        {
            return null;
        }

        var source = ConnectSource(target);
        if (target.Password is not null)
        {
            _services.Secrets.Set(source.SecretKey, target.Password);
        }

        try
        {
            var connection = await _services.Connections.OpenAsync(source, _services.DataSources, cancellationToken: cancellationToken).ConfigureAwait(true);
            _scriptConnections.Add(connection);
            return connection.Session;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
            return null;
        }
        finally
        {
            if (target.Password is not null)
            {
                _services.Secrets.Delete(source.SecretKey);
            }
        }
    }

    /// <summary>The script ended: the sessions its ":connect" lines opened are closed.</summary>
    private async Task CloseScriptConnectionsAsync()
    {
        foreach (var connection in _scriptConnections)
        {
            await connection.DisposeAsync().ConfigureAwait(true);
        }

        _scriptConnections.Clear();
    }
}
