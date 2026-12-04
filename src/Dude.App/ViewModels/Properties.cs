using System.Collections.ObjectModel;
using System.Globalization;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;

namespace Dude.App.ViewModels;

/// <summary>One name/value row of the properties sidebar; a header row starts a section.</summary>
public sealed record PropertyRow(string Name, string Value, bool IsHeader = false);

/// <summary>
/// Secondary (right) sidebar: details of what the user works with: the active tab, or the node selected in the
/// database explorer (an object's owner, size, columns and keys; a data source's server).
/// </summary>
public sealed partial class PropertiesToolViewModel : Tool
{
    public PropertiesToolViewModel()
    {
        Id = "properties";
        Title = Loc.Instance["Properties.Title"];
        CanClose = false;
    }

    public ObservableCollection<PropertyRow> Rows { get; } = [];

    private static Loc L => Loc.Instance;

    private void Add(string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            Rows.Add(new PropertyRow(L[key], value));
        }
    }

    private void Header(string text) => Rows.Add(new PropertyRow(text, string.Empty, IsHeader: true));

    private static string YesNo(bool value) => value ? L["Common.Yes"] : L["Common.No"];

    public void Show(Dock.Model.Core.IDockable? dockable)
    {
        Rows.Clear();
        if (dockable is null)
        {
            return;
        }

        Rows.Add(new PropertyRow(L["Properties.Name"], dockable.Title ?? string.Empty));
        Rows.Add(new PropertyRow(L["Properties.Id"], dockable.Id ?? string.Empty));
        if (dockable is DudeDocument doc)
        {
            Rows.Add(new PropertyRow(L["Properties.Kind"], doc.Kind));
            Rows.Add(new PropertyRow(L["Properties.Pinned"], YesNo(doc.IsPinned)));
            foreach (var (name, value) in doc.CaptureState())
            {
                Rows.Add(new PropertyRow(name, value));
            }
        }
    }

    /// <summary>Shows the details of an explorer node: a folder, a data source with its server, a database or an object.</summary>
    public void ShowNode(ExplorerNode? node, string? reference = null)
    {
        Rows.Clear();
        switch (node)
        {
            case FolderNode folder:
                Add("Properties.Name", folder.Label);
                Add("DataSource.Folder", folder.Path);
                Add("Properties.DataSources", folder.SelfAndDescendants().OfType<DataSourceNode>().Count().ToString(CultureInfo.CurrentCulture));
                break;
            case DataSourceNode source:
                ShowDataSource(source);
                break;
            case DatabaseNode database:
                ShowObject(database.Info, reference);
                break;
            case ObjectNode item:
                ShowObject(item.Model, reference);
                break;
        }
    }

    private void ShowDataSource(DataSourceNode node)
    {
        var source = node.Source;
        Add("Properties.Name", source.Name);
        Add("Properties.Driver", source.DriverId);
        Add("DataSource.Host", source.Host);
        Add("DataSource.Port", source.Port?.ToString(CultureInfo.InvariantCulture));
        Add("DataSource.Database", source.Database);
        Add("DataSource.User", source.User);
        Add("DataSource.Folder", source.Folder);
        Add("DataSource.Type", node.Type.Name);
        Add("DataSource.ReadOnly", YesNo(source.ReadOnly));
        Add("Properties.Starred", YesNo(source.Starred));
        Add("DataSource.Comment", source.Comment);
        Add("Properties.LoadTime", node.LoadTime is { } time ? Loc.Instance.Format("Properties.Milliseconds", (long)time.TotalMilliseconds) : null);
        if (node.Server is { } server)
        {
            ShowServer(server);
        }
    }

    private void ShowServer(ServerProfile server)
    {
        Header(L["Properties.Server"]);
        Add("Properties.Product", server.Product);
        Add("Properties.Flavour", server.Flavor);
        Add("Properties.Version", server.VersionText.Length > 0 ? server.VersionText : server.Version.ToString());
        Add("Properties.Edition", server.Edition);
        Add("Properties.Features", string.Join(", ", server.Features.Order(StringComparer.Ordinal)));
        foreach (var (name, value) in server.Settings.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Rows.Add(new PropertyRow(name, value));
        }
    }

    private void ShowObject(DbObject model, string? reference)
    {
        Add("Properties.Name", model.Name);
        Add("Properties.Kind", model.Subtype is null ? model.Kind.ToString() : $"{model.Kind} ({model.Subtype})");
        Add("Properties.Reference", reference);
        Add("Properties.Owner", model.Owner);
        Add("DataSource.Comment", model.Comment);
        Add("Properties.Rows", model.RowEstimate is >= 0 ? model.RowEstimate.Value.ToString("N0", CultureInfo.CurrentCulture) : null);
        Add("Properties.Size", model.SizeBytes is { } bytes ? FormatBytes(bytes) : null);
        if (model.Column is { } column)
        {
            Add("Properties.DataType", column.DataType);
            Add("Properties.Nullable", YesNo(column.Nullable));
            Add("Properties.Default", column.Default);
            Add("Properties.Identity", column.IsIdentity ? YesNo(true) : null);
            Add("Properties.Generated", column.GeneratedExpression);
            Add("Properties.Collation", column.Collation);
        }

        if (model.Key is { } key)
        {
            Add("Properties.Columns", string.Join(", ", key.Columns));
            Add("Properties.References", key.ReferencedTable is null ? null
                : $"{(key.ReferencedSchema is null ? string.Empty : key.ReferencedSchema + ".")}{key.ReferencedTable} ({string.Join(", ", key.ReferencedColumns)})");
            Add("Properties.OnDelete", key.OnDelete);
            Add("Properties.OnUpdate", key.OnUpdate);
            Add("Properties.Expression", key.Expression);
        }

        if (model.Index is { } index)
        {
            Add("Properties.Columns", string.Join(", ", index.Columns));
            Add("Properties.Unique", YesNo(index.Unique));
            Add("Properties.Method", index.Method);
            Add("Properties.Predicate", index.Predicate);
        }

        if (model.Routine is { } routine)
        {
            Add("Properties.Arguments", routine.Arguments);
            Add("Properties.Returns", routine.ReturnType);
            Add("Properties.Language", routine.Language);
            Add("Properties.Volatility", routine.Volatility);
        }

        foreach (var (name, value) in model.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Rows.Add(new PropertyRow(name, value));
        }

        Add("Properties.Refreshed", model.RefreshedAt?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
    }

    /// <summary>"1.5 MB" style size.</summary>
    internal static string FormatBytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (Math.Abs(bytes) >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes.ToString("N0", CultureInfo.CurrentCulture)} B" : $"{bytes.ToString("N1", CultureInfo.CurrentCulture)} {units[unit]}";
    }
}
