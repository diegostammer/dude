using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;

namespace Dude.App.ViewModels;

/// <summary>Each data source's query files in the explorer, and its database file in the file manager.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>The Files tool window (query folders, opening files); set by the window.</summary>
    public FilesToolViewModel? Files { get; set; }

    /// <summary>The "Query files" folder of a data source, when it has some and they are shown in the explorer.</summary>
    internal FileNode? QueryFilesOf(DataSourceNode node)
    {
        if (Files is not { QueryFilesInExplorer: true } files)
        {
            return null;
        }

        var folder = files.QueryFolderOf(node.Source);
        return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()
            ? new FileNode(files, folder, true, folder, FileRootKind.DataSourceQueries, Loc.Instance["Files.QueryFiles"])
            : null;
    }

    public bool IsFileSelected => Selected is FileNode { IsDirectory: false };

    /// <summary>Opens the selected query file.</summary>
    [RelayCommand]
    public void OpenFile()
    {
        if (Selected is FileNode { IsDirectory: false } file)
        {
            Files?.OpenFile(file.FullPath);
        }
    }

    /// <summary>Makes a query file for the selected data source (in its query folder) and opens it.</summary>
    [RelayCommand]
    public async Task NewQueryFile()
    {
        if (Files is not { } files || Selected is not DataSourceNode node || await Ask(Loc.Instance["Files.NewFile"], "query.sql").ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var folder = files.QueryFolderOf(node.Source);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Path.GetFileName(name.Trim()));
        if (!File.Exists(path))
        {
            await File.WriteAllTextAsync(path, string.Empty).ConfigureAwait(true);
        }

        files.Rebuild();
        if (node.Model is not null)
        {
            node.Regroup();
        }

        files.OpenFile(path);
    }

    /// <summary>The selected data source keeps its database in a local file (SQLite, DuckDB and the like).</summary>
    public bool HasDatabaseFile => Selected is DataSourceNode { Source.Database: { Length: > 0 } database } && File.Exists(database);

    /// <summary>Shows the folder of the selected data source's database file in the system's file manager.</summary>
    [RelayCommand]
    public void RevealDatabaseFile()
    {
        if (HasDatabaseFile && Files is { } files)
        {
            files.Launch(Path.GetDirectoryName(Path.GetFullPath(((DataSourceNode)Selected!).Source.Database!))!);
        }
    }

    /// <summary>The selected data source can open its engine's command-line client (psql for PostgreSQL).</summary>
    public bool CanOpenCli => Selected is DataSourceNode { Source.DriverId: "postgresql" };

    /// <summary>The selected data source is a MySQL or MariaDB server: the mysql client and MySQL Shell open for it.</summary>
    public bool CanOpenMySqlCli => Selected is DataSourceNode { Source.DriverId: "mysql" };

    /// <summary>Raised to open a command-line client of a data source in a tab.</summary>
    public event EventHandler<(Core.Connections.DataSource Source, CliProgram Program)>? CliRequested;

    [RelayCommand]
    public void OpenCli()
    {
        if (CanOpenCli)
        {
            CliRequested?.Invoke(this, (((DataSourceNode)Selected!).Source, CliProgram.Psql));
        }
    }

    /// <summary>Opens the mysql client (MySQL Shell) for the selected MySQL data source.</summary>
    [RelayCommand]
    public void OpenMySqlCli(string? shell) =>
        CliRequested?.Invoke(this, (((DataSourceNode)Selected!).Source, shell == "shell" ? CliProgram.MySqlShell : CliProgram.MySql));
}
