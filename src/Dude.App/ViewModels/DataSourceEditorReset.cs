using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The data source editor's reset: one button clears the connection's fields (server, credentials, TLS, driver properties).</summary>
public sealed partial class DataSourceEditorViewModel
{
    /// <summary>Clears the server, database, credentials, TLS files and driver properties; the name, folder and look stay.</summary>
    [RelayCommand]
    public void ResetConnection()
    {
        var blank = new DataSource();
        UsesUrl = false;
        DatabaseUrl = string.Empty;
        Url = string.Empty;
        Host = string.Empty;
        Port = string.Empty;
        Database = null;
        User = null;
        Password = null;
        Tls = blank.Tls.Mode;
        RootCertificate = null;
        ClientCertificate = null;
        ClientKey = null;
        ConnectTimeout = blank.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        LoadProperties(blank.Properties);
        Status = Loc.Instance["DataSource.ResetDone"];
        StatusIsError = false;
    }
}
