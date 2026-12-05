using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>The explorer's names inserted into a console (double-click with the "insert name" option).</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>Kinds whose names a double-click inserts into the console.</summary>
    private static readonly HashSet<ObjectKind> NamedKinds =
        [ObjectKind.Table, ObjectKind.View, ObjectKind.MaterializedView, ObjectKind.ForeignTable, ObjectKind.Column, ObjectKind.Function, ObjectKind.Procedure, ObjectKind.Sequence];

    /// <summary>Raised with the data source and the name to insert at the caret of its console.</summary>
    public event EventHandler<(DataSource Source, string Name)>? InsertNameRequested;

    /// <summary>
    /// Inserts the selected table's, view's, routine's or column's name into the data source's console: a column by
    /// its own name, anything else qualified with its schema. False when the selection has no such name.
    /// </summary>
    public bool InsertSelectedName()
    {
        if (Selected is not ObjectNode node || !NamedKinds.Contains(node.Model.Kind))
        {
            return false;
        }

        var dialect = Services.Drivers.Get(node.Source.Source.DriverId).Dialect;
        var name = node.Model.Kind == ObjectKind.Column ? dialect.QuoteIfNeeded(node.Model.Name) : SelectedReference!;
        InsertNameRequested?.Invoke(this, (node.Source.Source, name));
        return true;
    }
}
