using CommunityToolkit.Mvvm.Input;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A tool the explorer opens on the selected data source, database or object (backup, restore, …).</summary>
public sealed record ToolRequest(string Tool, DataSource Source, string? Database, DbObject? Model);

/// <summary>The explorer's entries for the tools: backup and restore.</summary>
public sealed partial class ExplorerToolViewModel
{
    public const string BackupTool = "backup";
    public const string RestoreTool = "restore";

    /// <summary>Raised to open a tool on the selection.</summary>
    public event EventHandler<ToolRequest>? ToolRequested;

    /// <summary>The selection as a tool target: data source, database (null for the connected one) and object.</summary>
    private (DataSource Source, string? Database, DbObject? Model)? ToolTarget => Selected switch
    {
        DataSourceNode s => (s.Source, null, null),
        DatabaseNode d => (d.Source.Source, d.Database, d.Info),
        ObjectNode o => (o.Source.Source, o.Database, o.Model),
        _ => null,
    };

    /// <summary>A data source, database, schema or table is selected.</summary>
    public bool CanBackUp => Selected is DataSourceNode or DatabaseNode || Selected is ObjectNode { Model.Kind: ObjectKind.Schema or ObjectKind.Table };

    /// <summary>A data source or database is selected.</summary>
    public bool CanRestore => Selected is DataSourceNode or DatabaseNode;

    /// <summary>Tells the menu which tool entries apply to the new selection.</summary>
    internal void ToolSelectionChanged()
    {
        OnPropertyChanged(nameof(CanBackUp));
        OnPropertyChanged(nameof(CanRestore));
    }

    private void RequestTool(string tool)
    {
        if (ToolTarget is { } target)
        {
            ToolRequested?.Invoke(this, new ToolRequest(tool, target.Source, target.Database, target.Model));
        }
    }

    /// <summary>Opens the backup tab for the selection (a schema or table comes checked).</summary>
    [RelayCommand]
    public void BackUp() => RequestTool(BackupTool);

    /// <summary>Opens the restore tab for the selected data source or database.</summary>
    [RelayCommand]
    public void Restore() => RequestTool(RestoreTool);
}
