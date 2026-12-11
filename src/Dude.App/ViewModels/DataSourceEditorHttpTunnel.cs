using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// The HTTP tunnel in the editor: saving DUDE's tunnel script (with a token and the data source's server on its
/// allow-list) for the user to upload, and testing that the script answers and may reach the server.
/// </summary>
public sealed partial class DataSourceEditorViewModel
{
    /// <summary>Asks where to save a file (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>> SaveFile { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>
    /// Writes the tunnel script for the server in the form; a token is made when there is none yet (it is saved with
    /// the data source).
    /// </summary>
    [RelayCommand]
    public async Task SaveTunnelScript()
    {
        if (Build() is not { } source || await SaveFile(Loc.Instance["HttpTunnel.SaveScript"], HttpTunnels.ScriptName).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        Network.HttpTunnelToken = Network.HttpTunnelToken is { Length: > 0 } token ? token : HttpTunnels.NewToken();
        var allowed = HttpTunnels.Allowed(source.Host, source.Port ?? Driver.Info.DefaultPort);
        try
        {
            await File.WriteAllTextAsync(path, HttpTunnels.Script(Network.HttpTunnelToken, [allowed])).ConfigureAwait(true);
            Status = Loc.Instance.Format("HttpTunnel.ScriptSaved", path, allowed);
            StatusIsError = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(e.Message);
        }
    }

    /// <summary>Asks the script whether it answers and may reach the server in the form (no database login).</summary>
    [RelayCommand]
    public async Task TestTunnel()
    {
        if (Build() is not { } built)
        {
            return;
        }

        var candidate = built with { ActiveVariant = null, VariantName = IsEditingVariant ? _edited : null };
        StoreSecrets(candidate);
        IsBusy = true;
        Status = Loc.Instance["HttpTunnel.Testing"];
        StatusIsError = false;
        try
        {
            var version = await _services.Connections.CheckHttpTunnelAsync(candidate, _services.DataSources).ConfigureAwait(true);
            Status = Loc.Instance.Format("HttpTunnel.Works", version);
        }
        catch (ConnectionException e)
        {
            Fail(e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
