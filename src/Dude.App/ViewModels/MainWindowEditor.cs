using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The SQL editor's documents: the server help browser.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Opens (or brings forward) the reference help of a MySQL or MariaDB data source, at its contents.</summary>
    public ServerHelpViewModel OpenServerHelp(DataSource source)
    {
        var document = (ServerHelpViewModel)Factory.OpenDocument(ServerHelp(source));
        if (document.Entries.Count == 0)
        {
            _ = document.ContentsAsync();
        }

        return document;
    }

    private ServerHelpViewModel ServerHelp(DataSource source, string? id = null) => new(_services, source, id);
}
