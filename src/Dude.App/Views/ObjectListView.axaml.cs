using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>Objects of a schema (or databases of a server) as a sortable, filterable table whose columns can be hidden.</summary>
public sealed partial class ObjectListView : UserControl
{
    private readonly DataGrid _grid;

    public ObjectListView()
    {
        AvaloniaXamlLoader.Load(this);
        _grid = this.FindControl<DataGrid>("ObjectsGrid")!;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ObjectListViewModel list)
        {
            list.PropertyChanged += OnListChanged;
            list.PickFile ??= request => FilePicking.PickAsync(this, request);
            ShowColumns(list);
        }
    }

    private void OnListChanged(object? sender, PropertyChangedEventArgs e) => ShowColumns((ObjectListViewModel)sender!);

    /// <summary>Rows, size, owner and comment columns follow their check boxes.</summary>
    private void ShowColumns(ObjectListViewModel list)
    {
        _grid.Columns[2].IsVisible = list.ShowRows;
        _grid.Columns[3].IsVisible = list.ShowSize;
        _grid.Columns[4].IsVisible = list.ShowOwner;
        _grid.Columns[5].IsVisible = list.ShowComment;
    }
}
