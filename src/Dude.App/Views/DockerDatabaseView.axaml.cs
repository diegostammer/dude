using Avalonia.Controls;

namespace Dude.App.Views;

/// <summary>Starts a PostgreSQL server in a Docker container and adds it as a data source.</summary>
public partial class DockerDatabaseView : UserControl
{
    public DockerDatabaseView() => InitializeComponent();
}
