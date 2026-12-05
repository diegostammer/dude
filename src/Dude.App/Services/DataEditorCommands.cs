using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;

namespace Dude.App.Services;

/// <summary>
/// The data editor's actions as global, rebindable commands. Grid edits (delete, undo, copy…) run only while the
/// editor's grid has the keyboard focus, so the same keys keep working in text boxes.
/// </summary>
public static class DataEditorCommands
{
    public static void Register(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(active);
        var loc = Loc.Instance;
        TableEditorViewModel? Table() => active().Factory.ActiveDocument as TableEditorViewModel;
        TableEditorViewModel? Grid() => Table() is { } table
            ? table.IsGridFocused ? table : table.Detail is { IsGridFocused: true } detail ? detail : null
            : null;
        void Add(string id, string titleKey, Func<TableEditorViewModel?> target, Action<TableEditorViewModel> run, params string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc["Cat.Database"], () => run(target()!))
            {
                Keywords = keywords,
                CanExecute = () => target() is not null,
            });

        // A data model takes the same undo keys while no text box of it has the focus (text boxes undo their own typing).
        ModelDocumentViewModel? Model() => active().Factory.ActiveDocument is ModelDocumentViewModel { IsTyping: false } model ? model : null;
        void Either(string id, string titleKey, Action<TableEditorViewModel> grid, Action<ModelDocumentViewModel> model) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc["Cat.Database"], () =>
            {
                if (Grid() is { } table)
                {
                    grid(table);
                }
                else
                {
                    model(Model()!);
                }
            })
            {
                CanExecute = () => Grid() is not null || Model() is not null,
            });

        Add(CommandIds.AddRow, "Table.AddRow", Table, t => t.AddRow(), "insert", "new row");
        Add(CommandIds.DuplicateRows, "Table.Duplicate", Grid, t => t.DuplicateRows(), "copy row");
        Add(CommandIds.DeleteRows, "Table.Delete", Grid, t => t.DeleteRows(), "remove");
        Add(CommandIds.SetNull, "Table.SetNull", Grid, t => t.SetNull(), "clear");
        Either(CommandIds.UndoEdit, "Table.Undo", t => t.Undo(), m => m.Undo());
        Either(CommandIds.RedoEdit, "Table.Redo", t => t.Redo(), m => m.Redo());
        Add(CommandIds.CopyRows, "Table.Copy", Grid, t => _ = t.CopyToClipboardAsync(), "clipboard");
        Add(CommandIds.PasteRows, "Table.Paste", Grid, t => _ = t.PasteFromClipboardAsync(), "clipboard");
        Add(CommandIds.FindInGrid, "Table.Find", Table, t => t.OpenFind(), "search");
        Add(CommandIds.GoToRow, "Table.GoToRow", Table, t => _ = t.GoToRowAsync(), "jump", "line");
        Add(CommandIds.EditorBack, "Table.Back", Table, t => _ = t.BackAsync(), "history", "previous");
        Add(CommandIds.EditorForward, "Table.Forward", Table, t => _ = t.ForwardAsync(), "history", "next");
        Add(CommandIds.ExportData, "Table.Export", Table, t => t.Export(), "save", "file", "csv", "excel");
        Add(CommandIds.ValuePanel, "Table.ValuePanel", Grid, t => t.IsValuePanelOpen = !t.IsValuePanelOpen, "cell", "viewer", "editor");
        Add(CommandIds.TextView, "Table.TextView", Table, t => t.IsTextView = !t.IsTextView, "plain", "fixed width", "presentation");
    }
}
