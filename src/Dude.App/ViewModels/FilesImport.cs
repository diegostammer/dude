using CommunityToolkit.Mvvm.Input;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The Files tool's side of importing SQL dump files: running a .sql file against a data source.</summary>
public sealed partial class FilesToolViewModel
{
    /// <summary>A .sql file is selected (a dump or script that can be run to import).</summary>
    public bool IsSqlFileSelected => IsFileSelected && string.Equals(Path.GetExtension(Selected!.FullPath), ".sql", StringComparison.OrdinalIgnoreCase);

    /// <summary>Raised to import a SQL file: the file, and the data source whose query files hold it (if any).</summary>
    public event EventHandler<(string File, DataSource? Source)>? ImportDumpRequested;

    /// <summary>Runs the selected SQL file against a data source (opens the restore tab on it).</summary>
    [RelayCommand]
    public void ImportDump()
    {
        if (IsSqlFileSelected)
        {
            var file = Selected!.FullPath;
            var owner = Services.DataSources.All.FirstOrDefault(s => file.StartsWith(QueryFolderOf(s) + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            ImportDumpRequested?.Invoke(this, (file, owner));
        }
    }
}
