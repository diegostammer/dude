using Dude.App.Controls;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sql.Completion;

namespace Dude.App.ViewModels;

/// <summary>The names of a data model as database metadata, for completion while editing the model.</summary>
public static class ModelMetadata
{
    /// <summary>The model's schemas, their tables (with columns) and views.</summary>
    public static DbObject From(DataModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var database = new DbObject(ObjectKind.Database, model.Name);
        foreach (var schema in model.Schemas)
        {
            var node = database.Add(new DbObject(ObjectKind.Schema, schema.Name));
            foreach (var table in schema.Tables)
            {
                var added = node.Add(new DbObject(ObjectKind.Table, table.Name) { Comment = table.Comment });
                for (var i = 0; i < table.Columns.Count; i++)
                {
                    added.Add(new DbObject(ObjectKind.Column, table.Columns[i].Name) { Column = new ColumnDetails(table.Columns[i].Type, !table.Columns[i].NotNull, i + 1) });
                }
            }

            foreach (var view in schema.Views)
            {
                node.Add(new DbObject(ObjectKind.View, view.Name));
            }
        }

        return database;
    }
}

/// <summary>A model completes SQL in its views, routines and triggers with its own tables and columns.</summary>
public sealed partial class ModelDocumentViewModel : ISqlCompletionHost
{
    public CompletionResult CompleteSql(string text, int caret) =>
        new CompletionEngine(_services.Drivers.Get(Model.Engine).Dialect).Complete(text, caret, ModelMetadata.From(Model), Model.Schemas.FirstOrDefault()?.Name);
}

/// <summary>The table designer completes SQL in trigger bodies with the data source's tables and columns.</summary>
public sealed partial class TableDesignDocumentViewModel : ISqlCompletionHost
{
    /// <summary>The data source's metadata as the explorer has it (set by the window), with the server it came from.</summary>
    public Func<(DbObject? Database, Sdk.Servers.ServerProfile? Server)>? Metadata { get; set; }

    public CompletionResult CompleteSql(string text, int caret)
    {
        var (database, server) = Metadata?.Invoke() ?? default;
        var dialect = Services.Drivers.Get(Source.DriverId).Dialect;
        return new CompletionEngine(server is null ? dialect : dialect.ForServer(server)).Complete(text, caret, database, Schema);
    }
}
