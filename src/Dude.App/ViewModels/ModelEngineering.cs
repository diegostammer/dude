using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>An object a task can include or leave out (a table, view, routine or account).</summary>
public sealed partial class ObjectChoice(string key, string label, bool chosen = true) : ObservableObject
{
    public string Key => key;

    public string Label => label;

    [ObservableProperty]
    public partial bool IsChosen { get; set; } = chosen;
}

/// <summary>Base of the model's task panels: a status line and the data sources of the model's engine.</summary>
public abstract partial class ModelTaskViewModel(ModelDocumentViewModel document) : ObservableObject
{
    protected ModelDocumentViewModel Document { get; } = document;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    protected void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    /// <summary>
    /// Data sources whose driver forward and reverse engineers this model's engine; a model with nothing in it yet may read
    /// a database of any engine with model SQL (and takes that engine).
    /// </summary>
    public IReadOnlyList<DataSource> DataSources => [.. Document.Services.DataSources.All.Where(s => s.DriverId == Document.Model.Engine
        || Document.HasNoObjects && Document.Services.Drivers.All.Any(d => d.Info.Id == s.DriverId && d.ModelSql is not null))];

    [ObservableProperty]
    public partial DataSource? Source { get; set; }

    public IReadOnlyList<Choice<string>> ConflictRules { get; } = [.. Enum.GetNames<ConflictRule>().Select(n => new Choice<string>(n, Loc.Instance["Model.Rule." + n]))];

    /// <summary>Notes the data source among the recent models: the model's associated database.</summary>
    protected void Remember(DataSource source) => Document.Services.RememberModel(Document.Path, source.Name);

    /// <summary>Reads the catalog of a data source (tables, views, routines, with their details).</summary>
    protected async Task<DbObject> ReadDatabaseAsync(DataSource source)
    {
        var services = Document.Services;
        await using var connection = await services.Connections.OpenAsync(source, services.DataSources).ConfigureAwait(true);
        var root = await ((ISchemaInspector)connection.Session).InspectAsync(InspectionScope.All).ConfigureAwait(true);
        Remember(source);
        return root;
    }

    /// <summary>
    /// The objects reverse engineering offers below <paramref name="root"/>: tables, views and routines, and the engine's
    /// sequences, synonyms and user-defined types when its models hold them.
    /// </summary>
    protected IEnumerable<DbObject> Importable(DbObject root) => CatalogImport.Importable(root).Concat(Document.Sql.Features.HasFlag(ModelFeatures.Sequences)
        ? root.Descendants().Where(o => o.Kind is ObjectKind.Sequence or ObjectKind.Synonym or ObjectKind.Type && !o.IsSystem && o.Ancestor(ObjectKind.Schema) is { IsSystem: false })
        : []).Where(Document.Sql.Importable);

    /// <summary>
    /// Reads <paramref name="items"/> of a data source into a model of their own: from their definitions when the engine
    /// reads them so (SQL Server, through its parser), else from the catalog's details.
    /// </summary>
    protected async Task<DataModel> ReadObjectsAsync(DataSource source, IReadOnlyList<DbObject> items)
    {
        var services = Document.Services;
        await using var connection = await services.Connections.OpenAsync(source, services.DataSources).ConfigureAwait(true);
        if (await Document.Sql.ReadObjectsAsync(connection.Session, items).ConfigureAwait(true) is { } read)
        {
            return read;
        }

        var model = new DataModel { Name = source.Name, Engine = Document.Model.Engine, Schemas = [] };
        CatalogImport.Import(model, items, ConflictRule.Overwrite);
        return model;
    }

    /// <summary>Runs a script on a data source in auto-commit mode, batch by batch (GO on SQL Server); the first error stops it.</summary>
    protected async Task RunScriptAsync(DataSource source, string script)
    {
        var services = Document.Services;
        await using var connection = await services.Connections.OpenAsync(source, services.DataSources).ConfigureAwait(true);
        await connection.Session.SetTransactionModeAsync(TransactionMode.Auto).ConfigureAwait(true);
        foreach (var batch in DesignDocumentViewModel.Batches(script, services.Drivers.Get(source.DriverId).Dialect))
        {
            await foreach (var e in connection.Session.ExecuteAsync(batch, new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
            {
                if (e is RequestCompleted { Error: { } error })
                {
                    throw new InvalidOperationException(error.Text);
                }
            }
        }

        Remember(source);
    }

    /// <summary>Adds a diagram with the tables just imported, arranged by their keys.</summary>
    protected void PlaceOnNewDiagram(IReadOnlyCollection<string> tableIds)
    {
        if (tableIds.Count == 0)
        {
            return;
        }

        var diagram = new ModelDiagram { Name = ModelNames.Unique(Loc.Instance["Model.DiagramName"] + "{n}", Document.Model.Diagrams.Select(d => d.Name)) };
        diagram.Figures.AddRange(tableIds.Select(id => new DiagramFigure { Kind = FigureKind.Table, ObjectId = id }));
        Document.Model.Diagrams.Add(diagram);
        DiagramScene.AutoArrange(Document.Model, diagram);
    }
}

/// <summary>
/// Forward engineering: the model as a CREATE script for a target server version, with its options and an object filter;
/// saved, copied, opened in an editor, or run on a live server after review.
/// </summary>
public sealed partial class ForwardEngineerViewModel : ModelTaskViewModel
{
    public ForwardEngineerViewModel(ModelDocumentViewModel document, bool toServer)
        : base(document)
    {
        ToServer = toServer;
        TargetVersion = document.Model.Options.TargetVersion;
        var model = document.Model;
        foreach (var schema in model.Schemas)
        {
            foreach (var name in schema.Tables.Select(t => t.Name).Concat(schema.Views.Select(v => v.Name)).Concat(schema.Routines.Select(r => r.Name))
                .Concat(schema.Sequences.Select(q => q.Name)).Concat(schema.Synonyms.Select(y => y.Name)))
            {
                Add(new ObjectChoice($"{schema.Name}.{name}", $"{schema.Name}.{name}"));
            }
        }

        foreach (var user in model.Users)
        {
            Add(new ObjectChoice($"{user.Name}@{user.Host}", user.IsRole ? user.Name : $"{user.Name}@{user.Host}"));
        }

        Source = DataSources.FirstOrDefault();
        Update();
    }

    private void Add(ObjectChoice choice)
    {
        choice.PropertyChanged += (_, _) => Update();
        Objects.Add(choice);
    }

    public bool ToServer { get; }

    public bool ToScript => !ToServer;

    public string Title => Loc.Instance[ToServer ? "Model.ForwardToServer" : "Model.ForwardToScript"];

    public IReadOnlyList<string> TargetVersions => Document.Sql.TargetVersions;

    [ObservableProperty]
    public partial string TargetVersion { get; set; }

    [ObservableProperty]
    public partial bool DropObjects { get; set; }

    [ObservableProperty]
    public partial bool DropSchemas { get; set; }

    [ObservableProperty]
    public partial bool SortAlphabetically { get; set; }

    [ObservableProperty]
    public partial bool SkipForeignKeys { get; set; }

    [ObservableProperty]
    public partial bool GenerateUse { get; set; } = true;

    [ObservableProperty]
    public partial bool SeparateIndexes { get; set; }

    [ObservableProperty]
    public partial bool IncludeUsers { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeInserts { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeTables { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeViews { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeRoutines { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeTriggers { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeComments { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeStorage { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeSequences { get; set; } = true;

    /// <summary>The engine's script has USE and inline-or-separate indexes (MySQL, MariaDB).</summary>
    public bool HasUseAndInlineIndexes => Document.Sql.Features.HasFlag(ModelFeatures.StorageEngines);

    /// <summary>The engine keeps comments apart, places tables in storage and has sequences and synonyms (SQL Server).</summary>
    public bool HasStorageOptions => Document.Sql.Features.HasFlag(ModelFeatures.Filegroups);

    /// <summary>The objects to include (cleared ones are left out of the script).</summary>
    public ObservableCollection<ObjectChoice> Objects { get; } = [];

    /// <summary>The script as the options make it now.</summary>
    [ObservableProperty]
    public partial string Script { get; set; } = string.Empty;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(Script) or nameof(Status) or nameof(StatusIsError) or nameof(IsBusy) or nameof(IsIdle) or nameof(Source)))
        {
            Update();
        }
    }

    [RelayCommand]
    public void SelectAll() => Choose(true);

    [RelayCommand]
    public void SelectNone() => Choose(false);

    private void Choose(bool chosen)
    {
        foreach (var choice in Objects)
        {
            choice.IsChosen = chosen;
        }
    }

    public ForwardOptions Options(bool delimiters)
    {
        var options = new ForwardOptions
        {
            TargetVersion = TargetVersion,
            DropObjects = DropObjects,
            DropSchemas = DropSchemas,
            SortAlphabetically = SortAlphabetically,
            SkipForeignKeys = SkipForeignKeys,
            GenerateUse = GenerateUse,
            SeparateIndexes = SeparateIndexes,
            IncludeUsers = IncludeUsers,
            IncludeInserts = IncludeInserts,
            IncludeTables = IncludeTables,
            IncludeViews = IncludeViews,
            IncludeRoutines = IncludeRoutines,
            IncludeTriggers = IncludeTriggers,
            IncludeComments = IncludeComments,
            IncludeStorage = IncludeStorage,
            IncludeSequences = IncludeSequences,
            UseDelimiters = delimiters,
        };
        options.Excluded.UnionWith(Objects.Where(o => !o.IsChosen).Select(o => o.Key));
        return options;
    }

    private void Update()
    {
        if (TargetVersion is null)
        {
            return; // the version list has no choice yet
        }

        Script = Document.Sql.CreateScript(Document.Model, Options(delimiters: !ToServer));
    }

    [RelayCommand]
    public async Task SaveScript()
    {
        if (await Document.AskPath(Loc.Instance["Model.SaveScript"], Path.ChangeExtension(Document.Path, ".sql")).ConfigureAwait(true) is { } path)
        {
            var full = ModelPaths.Expand(path);
            await File.WriteAllTextAsync(full, Script).ConfigureAwait(true);
            Say(Loc.Instance.Format("Model.Exported", full));
        }
    }

    [RelayCommand]
    public void CopyScript()
    {
        Document.CopyText(Script);
        Say(Loc.Instance["Model.Copied"]);
    }

    [RelayCommand]
    public void OpenScript() => Document.OpenScript(Script);

    /// <summary>Runs the reviewed script on the chosen data source.</summary>
    [RelayCommand]
    public async Task RunOnServer()
    {
        if (Source is not { } source || Script.Length == 0)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await RunScriptAsync(source, Script).ConfigureAwait(true);
            Say(Loc.Instance.Format("Model.ForwardDone", source.Name));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Say(Loc.Instance.Format("Backup.Failed", e.Message), true);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Reverse engineering from a live database: choose the objects, how to treat ones the model has, import.</summary>
public sealed partial class ReverseEngineerViewModel : ModelTaskViewModel
{
    private List<DbObject> _found = [];

    public ReverseEngineerViewModel(ModelDocumentViewModel document)
        : base(document) => Source = DataSources.FirstOrDefault();

    public ObservableCollection<ObjectChoice> Objects { get; } = [];

    [ObservableProperty]
    public partial string Rule { get; set; } = nameof(ConflictRule.Skip);

    [ObservableProperty]
    public partial bool PlaceOnDiagram { get; set; } = true;

    public bool HasObjects => Objects.Count > 0;

    /// <summary>Reads the database's tables, views and routines.</summary>
    [RelayCommand]
    public async Task Load()
    {
        if (Source is not { } source)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var root = await ReadDatabaseAsync(source).ConfigureAwait(true);
            if (source.DriverId != Document.Model.Engine)
            {
                Document.UseEngine(source.DriverId); // an empty model takes the database's engine
            }

            _found = [.. Importable(root)];
            Objects.Clear();
            foreach (var item in _found)
            {
                var schema = item.Ancestor(ObjectKind.Schema)!.Name; // only objects in a schema are importable
                Objects.Add(new ObjectChoice(Key(item), $"{schema}.{item.Name} ({Loc.Instance["Model.ObjectKind." + item.Kind]})"));
            }

            OnPropertyChanged(nameof(HasObjects));
            Say(Loc.Instance.Format("Model.Found", _found.Count));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Say(Loc.Instance.Format("Backup.Failed", e.Message), true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Key(DbObject item) => $"{item.Kind}:{string.Join('.', item.Path)}";

    [RelayCommand]
    public void SelectAll() => Choose(true);

    [RelayCommand]
    public void SelectNone() => Choose(false);

    private void Choose(bool chosen)
    {
        foreach (var choice in Objects)
        {
            choice.IsChosen = chosen;
        }
    }

    /// <summary>Imports the chosen objects into the model.</summary>
    [RelayCommand]
    public async Task Import()
    {
        var chosen = Objects.Where(o => o.IsChosen).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        var items = _found.Where(o => chosen.Contains(Key(o))).ToList();
        if (Source is not { } source || items.Count == 0)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var imported = await ReadObjectsAsync(source, items).ConfigureAwait(true);
            ImportSummary? summary = null;
            Document.Change(Loc.Instance["Model.ReverseEngineer"], () =>
            {
                var before = Document.Model.AllTables().Select(t => t.Table.Id).ToHashSet(StringComparer.Ordinal);
                summary = CatalogImport.Merge(Document.Model, imported, Enum.Parse<ConflictRule>(Rule));
                if (PlaceOnDiagram)
                {
                    PlaceOnNewDiagram([.. Document.Model.AllTables().Select(t => t.Table.Id).Where(id => !before.Contains(id))]);
                }
            });
            Say(Loc.Instance.Format("Model.Imported", summary!.Added, summary.Replaced, summary.Skipped));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Say(Loc.Instance.Format("Backup.Failed", e.Message), true);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Reads a CREATE script (pasted or from a file) into the model, offline.</summary>
public sealed partial class ImportScriptViewModel(ModelDocumentViewModel document) : ModelTaskViewModel(document)
{
    [ObservableProperty]
    public partial string Script { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DefaultSchema { get; set; } = document.Model.Schemas.FirstOrDefault()?.Name ?? document.Sql.DefaultSchema;

    [ObservableProperty]
    public partial string Rule { get; set; } = nameof(ConflictRule.Skip);

    [ObservableProperty]
    public partial bool PlaceOnDiagram { get; set; } = true;

    /// <summary>Loads the script from a .sql file.</summary>
    [RelayCommand]
    public async Task OpenFile()
    {
        if (await Document.AskPath(Loc.Instance["Model.ScriptFile"], null).ConfigureAwait(true) is { } path)
        {
            var full = ModelPaths.Expand(path);
            if (File.Exists(full))
            {
                Script = await File.ReadAllTextAsync(full).ConfigureAwait(true);
            }
            else
            {
                Say(Loc.Instance.Format("File.NotFound", full), true);
            }
        }
    }

    [RelayCommand]
    public void Import()
    {
        DataModel imported;
        try
        {
            imported = Document.Sql.ImportScript(Script, DefaultSchema.Trim().Length == 0 ? Document.Sql.DefaultSchema : DefaultSchema.Trim());
        }
        catch (InvalidDataException e)
        {
            Say(e.Message, true); // the script does not parse (SQL Server names the line)
            return;
        }

        ImportSummary? summary = null;
        Document.Change(Loc.Instance["Model.ImportScript"], () =>
        {
            var before = Document.Model.AllTables().Select(t => t.Table.Id).ToHashSet(StringComparer.Ordinal);
            summary = CatalogImport.Merge(Document.Model, imported, Enum.Parse<ConflictRule>(Rule));
            if (PlaceOnDiagram)
            {
                PlaceOnNewDiagram([.. Document.Model.AllTables().Select(t => t.Table.Id).Where(id => !before.Contains(id))]);
            }
        });
        Say(Loc.Instance.Format("Model.Imported", summary!.Added, summary.Replaced, summary.Skipped));
    }
}

/// <summary>A problem validation found.</summary>
public sealed record IssueRow(string Category, string Severity, string Message, string? ObjectId);

/// <summary>Model validation: consistency, duplicates, empty content, integrity, logic, syntax and efficiency checks.</summary>
public sealed partial class ValidationViewModel(ModelDocumentViewModel document) : ModelTaskViewModel(document)
{
    public ObservableCollection<IssueRow> Issues { get; } = [];

    [ObservableProperty]
    public partial IssueRow? SelectedIssue { get; set; }

    partial void OnSelectedIssueChanged(IssueRow? value)
    {
        if (value?.ObjectId is { } id)
        {
            Document.Edit(id);
        }
    }

    [RelayCommand]
    public void Run()
    {
        Issues.Clear();
        foreach (var issue in ModelValidation.Validate(Document.Model, Document.Sql.DataTypesFor(Document.Model.Options.TargetVersion), Document.Sql.MaxNameLength))
        {
            Issues.Add(new IssueRow(
                Loc.Instance["Model.Issue." + issue.Category],
                Loc.Instance[issue.IsError ? "PowerShell.Severity.Error" : "PowerShell.Severity.Warning"],
                Loc.Instance.Format("Validation." + issue.Code, [.. issue.Arguments]),
                issue.ObjectId));
        }

        Say(Issues.Count == 0 ? Loc.Instance["Model.NoIssues"] : Loc.Instance.Format("Model.IssueCount", Issues.Count));
    }
}

/// <summary>Model documentation from the built-in HTML or text template, or a custom one, saved to a file.</summary>
public sealed partial class ReportViewModel(ModelDocumentViewModel document) : ModelTaskViewModel(document)
{
    public IReadOnlyList<Choice<string>> Templates { get; } = [new("HTML", "HTML"), new("Text", Loc.Instance["Plan.Text"]), new("Custom", Loc.Instance["Model.CustomTemplate"])];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    public partial string Template { get; set; } = "HTML";

    public bool IsCustom => Template == "Custom";

    /// <summary>The custom template file (same markers as the built-in ones).</summary>
    [ObservableProperty]
    public partial string TemplateFile { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Columns { get; set; } = true;

    [ObservableProperty]
    public partial bool Indexes { get; set; } = true;

    [ObservableProperty]
    public partial bool ForeignKeys { get; set; } = true;

    [ObservableProperty]
    public partial bool Triggers { get; set; } = true;

    [ObservableProperty]
    public partial bool Views { get; set; } = true;

    [ObservableProperty]
    public partial bool Routines { get; set; } = true;

    private static Dictionary<string, string> Labels() => new(StringComparer.Ordinal)
    {
        ["L_NAME"] = Loc.Instance["Design.Field.name"],
        ["L_COLUMN"] = Loc.Instance["Table.Column"],
        ["L_COLUMNS"] = Loc.Instance["Explorer.Columns"],
        ["L_TYPE"] = Loc.Instance["Properties.DataType"],
        ["L_NULLABLE"] = Loc.Instance["Properties.Nullable"],
        ["L_DEFAULT"] = Loc.Instance["Properties.Default"],
        ["L_KEY"] = Loc.Instance["Model.Flags"],
        ["L_COMMENT"] = Loc.Instance["Design.Field.comment"],
        ["L_INDEX"] = Loc.Instance["Design.Template.index"],
        ["L_FOREIGN_KEY"] = Loc.Instance["Design.Template.foreign-key"],
        ["L_TRIGGER"] = Loc.Instance["Design.Kind.trigger"],
        ["L_VIEW"] = Loc.Instance["Design.Template.view"],
    };

    /// <summary>Writes the report.</summary>
    [RelayCommand]
    public async Task Save()
    {
        string template;
        if (IsCustom)
        {
            var file = ModelPaths.Expand(TemplateFile.Length == 0 ? "." : TemplateFile);
            if (!File.Exists(file))
            {
                Say(Loc.Instance.Format("File.NotFound", file), true);
                return;
            }

            template = await File.ReadAllTextAsync(file).ConfigureAwait(true);
        }
        else
        {
            template = Template == "HTML" ? ModelReport.Html : ModelReport.Text;
        }

        var extension = Template == "HTML" ? ".html" : IsCustom ? Path.GetExtension(TemplateFile) : ".txt";
        if (await Document.AskPath(Loc.Instance["Model.SaveReport"], Path.ChangeExtension(Document.Path, extension)).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var options = new ReportOptions { Columns = Columns, Indexes = Indexes, ForeignKeys = ForeignKeys, Triggers = Triggers, Views = Views, Routines = Routines, Labels = Labels() };
        var full = ModelPaths.Expand(path);
        await File.WriteAllTextAsync(full, ModelReport.Render(Document.Model, template, options)).ConfigureAwait(true);
        Say(Loc.Instance.Format("Model.Exported", full));
    }

    /// <summary>Picks the custom template file.</summary>
    [RelayCommand]
    public async Task BrowseTemplate()
    {
        if (await Document.AskPath(Loc.Instance["Model.TemplateFile"], TemplateFile.Length == 0 ? null : TemplateFile).ConfigureAwait(true) is { } path)
        {
            TemplateFile = path;
        }
    }
}
