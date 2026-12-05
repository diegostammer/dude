using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>An entry of a list on the model overview: a diagram, schema, account, script, note or data type.</summary>
public sealed record ModelItem(string Id, string Name, string Detail);

/// <summary>
/// A data model open from its file (.dudemodel): the overview of its diagrams, schemas, accounts, scripts, notes and data
/// types; its diagrams; the editor of the chosen object; undo history and auto-save; the engineering tasks.
/// </summary>
public sealed partial class ModelDocumentViewModel : DudeDocument
{
    public const string KindName = "model";

    private readonly AppServices _services;
    private readonly DispatcherTimer _autoSave;

    public ModelDocumentViewModel(AppServices services, string path, string? id = null, string? engine = null)
        : base(KindName, id ?? IdFor(path), System.IO.Path.GetFileNameWithoutExtension(path))
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Path = System.IO.Path.GetFullPath(path);
        Model = File.Exists(Path) ? ModelFile.Load(Path) : NewModel(System.IO.Path.GetFileNameWithoutExtension(Path), engine ?? "mysql", services.Drivers.Get(engine ?? "mysql").ModelSql!);
        History = new ModelHistory(services.Settings.Current.Modeling.UndoSteps);
        Options = new ModelOptionsViewModel(this);
        if (!File.Exists(Path))
        {
            ModelFile.Save(Model, Path);
        }

        _autoSave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, services.Settings.Current.Modeling.AutoSaveSeconds)) };
        _autoSave.Tick += (_, _) => AutoSave();
        services.RememberModel(Path);
        Reload();
        SelectedPage = Pages[0];
    }

    /// <summary>A MySQL model with one schema and one diagram, as File › New model makes it.</summary>
    public static DataModel NewModel(string name) => NewModel(name, "mysql", Drivers.MySql.MySqlModelSql.Instance);

    /// <summary>A model of an engine with its default schema, naming defaults and target version, and one diagram.</summary>
    public static DataModel NewModel(string name, string engine, IModelSql sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var model = new DataModel
        {
            Name = name,
            Engine = engine,
            Schemas = [new ModelSchema { Name = sql.DefaultSchema, Charset = sql.Features.HasFlag(ModelFeatures.Charsets) ? "utf8mb4" : null }],
            Diagrams = [new ModelDiagram { Name = Loc.Instance["Model.MainDiagram"] }],
        };
        sql.ApplyDefaults(model.Options);
        return model;
    }

    /// <summary>The model has no tables, views, routines, sequences or synonyms yet.</summary>
    public bool HasNoObjects => Model.Schemas.All(s => s.Tables.Count + s.Views.Count + s.Routines.Count + s.Sequences.Count + s.Synonyms.Count == 0);

    /// <summary>
    /// Makes an empty model one of another engine (a model made from a database takes the database's): its empty schemas
    /// give way to the engine's default one, and its options take the engine's defaults.
    /// </summary>
    public void UseEngine(string engine)
    {
        var sql = _services.Drivers.Get(engine).ModelSql!;
        Change(Loc.Instance["Model.Options"], () =>
        {
            Model.Engine = engine;
            Model.Schemas.RemoveAll(s => s.Tables.Count + s.Views.Count + s.Routines.Count + s.RoutineGroups.Count + s.Sequences.Count + s.Synonyms.Count == 0);
            if (!Model.Schemas.Any(s => s.Name.Equals(sql.DefaultSchema, StringComparison.OrdinalIgnoreCase)))
            {
                Model.Schemas.Add(new ModelSchema { Name = sql.DefaultSchema, Charset = sql.Features.HasFlag(ModelFeatures.Charsets) ? "utf8mb4" : null });
            }

            sql.ApplyDefaults(Model.Options);
        });
        Options.Reload();
    }

    public static string IdFor(string path) => $"{KindName}:{Uri.EscapeDataString(System.IO.Path.GetFullPath(path))}:{Guid.NewGuid():N}";

    /// <summary>The model file of a tab id, for session restore.</summary>
    public static string? PathOf(string id) =>
        id.Split(':') is [KindName, var path, _] && path.Length > 0 ? Uri.UnescapeDataString(path) : null;

    public override string ObjectKey => $"{KindName}:{Path}";

    public override string? TabIcon => "Network"; // boxes joined by lines, as on a diagram

    public string Path { get; }

    /// <summary>The model as it is now (undo replaces it with an earlier copy).</summary>
    public DataModel Model { get; private set; }

    public ModelHistory History { get; }

    public ModelOptionsViewModel Options { get; }

    /// <summary>Forward and reverse engineering of the model's engine.</summary>
    public IModelSql Sql => _services.Drivers.Get(Model.Engine).ModelSql!;

    internal AppServices Services => _services;

    /// <summary>Asks for a file path (save, export, open); set by the window.</summary>
    public Func<string, string?, Task<string?>> AskPath { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>Asks for a line of text (a name, columns); set by the window.</summary>
    public Func<string, string, Task<string?>> AskText { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>Puts text on the clipboard; set by the window.</summary>
    public Action<string> CopyText { get; set; } = _ => { };

    /// <summary>Opens a script in a new tab; set by the window.</summary>
    public Action<string> OpenScript { get; set; } = _ => { };

    // ---- Pages ---------------------------------------------------------------------------------

    /// <summary>The overview, then one page per diagram.</summary>
    public ObservableCollection<object> Pages { get; } = [];

    [ObservableProperty]
    public partial object? SelectedPage { get; set; }

    /// <summary>The diagram shown, when a diagram page is selected.</summary>
    public DiagramViewModel? Diagram => SelectedPage as DiagramViewModel;

    public bool HasDiagram => Diagram is not null;

    partial void OnSelectedPageChanged(object? value)
    {
        OnPropertyChanged(nameof(Diagram));
        OnPropertyChanged(nameof(HasDiagram));
        Diagram?.Refresh();
    }

    public ObservableCollection<ModelItem> Diagrams { get; } = [];

    public ObservableCollection<ModelItem> Schemas { get; } = [];

    public ObservableCollection<ModelItem> Accounts { get; } = [];

    public ObservableCollection<ModelItem> Scripts { get; } = [];

    public ObservableCollection<ModelItem> Notes { get; } = [];

    public ObservableCollection<ModelItem> DataTypes { get; } = [];

    /// <summary>The catalog palette: schemas with their tables, views, routines and routine groups, and the data types.</summary>
    public ObservableCollection<CatalogNode> Catalog { get; } = [];

    // ---- The object editor -----------------------------------------------------------------------

    /// <summary>The editor of the object chosen (a table designer, a view, an account…), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    [NotifyPropertyChangedFor(nameof(ShowEditorBody))]
    public partial object? Editor { get; set; }

    public bool IsEditing => Editor is not null;

    /// <summary>The object editor shows only its header, leaving the height to the diagram.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEditorBody))]
    public partial bool EditorCollapsed { get; set; }

    /// <summary>The editor is open and not collapsed (its splitter shows).</summary>
    public bool ShowEditorBody => IsEditing && !EditorCollapsed;

    /// <summary>The catalog, properties and navigator palettes show beside the pages.</summary>
    [ObservableProperty]
    public partial bool ShowPalettes { get; set; } = true;

    private string? _editedId;

    /// <summary>Opens the editor of the model object (or script, note, account) with this id.</summary>
    public void Edit(string? id)
    {
        _editedId = id;
        Editor = id is null ? null : EditorFor(id);
    }

    [RelayCommand]
    public void CloseEditor() => Edit(null);

    private object? EditorFor(string id)
    {
        var found = Model.Find(id);
        var schema = Model.SchemaOf(id);
        return found switch
        {
            ModelTable table => new TableDesignViewModel(table, Sql, () => [.. Model.AllTables().Select(t => t.Schema.Name + "." + t.Table.Name)], Changing, Changed, Model.Options.TargetVersion)
            {
                Naming = Model.Options,
                Resolve = name => Resolve(schema!, name),
            },
            ModelSchema s => new SchemaEditorViewModel(this, s),
            ModelView view => new ViewEditorViewModel(this, view),
            ModelRoutine routine => new RoutineEditorViewModel(this, routine),
            ModelRoutineGroup group => new RoutineGroupEditorViewModel(this, group, schema!),
            ModelDataType type => new DataTypeEditorViewModel(this, type),
            ModelSequence sequence => new SequenceEditorViewModel(this, sequence),
            ModelSynonym synonym => new SynonymEditorViewModel(this, synonym),
            _ => Model.Users.FirstOrDefault(u => u.Id == id) is { } user ? new AccountEditorViewModel(this, user)
                : Model.Scripts.FirstOrDefault(s => s.Id == id) is { } script ? new TextItemEditorViewModel(this, script.Name, script.Text, (n, t) => (script.Name, script.Text) = (n, t), true)
                : Model.Notes.FirstOrDefault(n => n.Id == id) is { } note ? new TextItemEditorViewModel(this, note.Name, note.Text, (n, t) => (note.Name, note.Text) = (n, t), false)
                : null,
        };
    }

    private (string Schema, ModelTable Table)? Resolve(ModelSchema schema, string name)
    {
        var parts = name.Split('.', 2);
        var key = parts.Length == 2 ? new ModelForeignKey { ReferencedSchema = parts[0], ReferencedTable = parts[1] } : new ModelForeignKey { ReferencedTable = name };
        return ModelEditing.Referenced(Model, schema, key) is { } found ? (found.Schema.Name, found.Table) : null;
    }

    // ---- Changes, undo and saving ------------------------------------------------------------------

    /// <summary>Records the model for undo before a change named <paramref name="label"/>.</summary>
    public void Changing(string label) => History.Record(label, Model);

    /// <summary>After a change: the model is modified, the lists and the diagram show it.</summary>
    public void Changed()
    {
        IsModified = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTitle));
        OnPropertyChanged(nameof(RedoTitle));
        Refresh();
        RestartAutoSave();
    }

    /// <summary>Changes the model: records it for undo, runs <paramref name="edit"/> and shows the result.</summary>
    public void Change(string label, Action edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        Changing(label);
        edit();
        Changed();
    }

    public bool CanUndo => History.CanUndo;

    public bool CanRedo => History.CanRedo;

    public string UndoTitle => History.UndoLabel is { } label ? Loc.Instance.Format("Model.UndoWhat", label) : Loc.Instance["Table.Undo"];

    public string RedoTitle => History.RedoLabel is { } label ? Loc.Instance.Format("Model.RedoWhat", label) : Loc.Instance["Table.Redo"];

    [RelayCommand]
    public void Undo()
    {
        if (History.Undo(Model) is { } earlier)
        {
            Model = earlier;
            Reload();
            Changed();
        }
    }

    [RelayCommand]
    public void Redo()
    {
        if (History.Redo(Model) is { } later)
        {
            Model = later;
            Reload();
            Changed();
        }
    }

    /// <summary>Writes the model to its file.</summary>
    [RelayCommand]
    public void Save()
    {
        ModelFile.Save(Model, Path);
        IsModified = false;
        _autoSave.Stop();
        Status = Loc.Instance.Format("Model.Saved", System.IO.Path.GetFileName(Path));
    }

    /// <summary>Saves a changed model after the auto-save interval (Settings › Modeling).</summary>
    private void RestartAutoSave()
    {
        _autoSave.Stop();
        var seconds = _services.Settings.Current.Modeling.AutoSaveSeconds;
        if (seconds > 0)
        {
            _autoSave.Interval = TimeSpan.FromSeconds(seconds);
            _autoSave.Start();
        }
    }

    private void AutoSave()
    {
        _autoSave.Stop();
        if (IsModified)
        {
            Save();
            Status = Loc.Instance.Format("Model.AutoSaved", System.IO.Path.GetFileName(Path));
        }
    }

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    /// <summary>Whether a text box has the keyboard focus (the view tells): Ctrl+Z and Ctrl+Y undo its typing, not the model.</summary>
    public Func<bool> Typing { get; set; } = () => false;

    public bool IsTyping => Typing();

    /// <summary>Rebuilds the pages and lists after the model object was replaced (undo, redo).</summary>
    private void Reload()
    {
        var selectedDiagram = (SelectedPage as DiagramViewModel)?.Diagram.Id;
        var overview = Pages.Count > 0 ? Pages[0] : new ModelOverviewPage(this);
        while (Pages.Count > 1)
        {
            Pages.RemoveAt(Pages.Count - 1); // the overview stays as it is (its expanders stay open)
        }

        if (Pages.Count == 0)
        {
            Pages.Add(overview);
        }

        foreach (var diagram in Model.Diagrams)
        {
            Pages.Add(new DiagramViewModel(this, diagram));
        }

        SelectedPage = Pages.OfType<DiagramViewModel>().FirstOrDefault(d => d.Diagram.Id == selectedDiagram) ?? overview;
        Options.Reload();
        Refresh();
        Edit(_editedId is { } id && (Model.Find(id) is not null || Model.Users.Any(u => u.Id == id) || Model.Scripts.Any(s => s.Id == id) || Model.Notes.Any(n => n.Id == id)) ? id : null);
    }

    /// <summary>Shows the model as it is now: the overview lists, the catalog and the diagram.</summary>
    public void Refresh()
    {
        Sync(Diagrams, Model.Diagrams.Select(d => new ModelItem(d.Id, d.Name, Loc.Instance.Format("Model.Figures", d.Figures.Count))));
        Sync(Schemas, Model.Schemas.Select(s => new ModelItem(s.Id, s.Name, Loc.Instance.Format("Model.SchemaSummary", s.Tables.Count, s.Views.Count, s.Routines.Count))));
        Sync(Accounts, Model.Users.Select(u => new ModelItem(u.Id, u.IsRole ? u.Name : $"{u.Name}@{u.Host}", Loc.Instance[u.IsRole ? "Design.Template.role" : "Roles.User"])));
        Sync(Scripts, Model.Scripts.Select(s => new ModelItem(s.Id, s.Name, string.Empty)));
        Sync(Notes, Model.Notes.Select(n => new ModelItem(n.Id, n.Name, string.Empty)));
        Sync(DataTypes, Model.DataTypes.Select(t => new ModelItem(t.Id, t.Name, Loc.Instance["Model.TypeKind." + t.Kind])));
        var catalog = new List<CatalogNode>();
        foreach (var schema in Model.Schemas)
        {
            catalog.Add(new CatalogNode(schema.Name, schema.Id,
            [
                .. schema.Tables.Select(t => new CatalogNode(t.Name, t.Id, [])),
                .. schema.Views.Select(v => new CatalogNode(v.Name, v.Id, [])),
                .. schema.RoutineGroups.Select(g => new CatalogNode(g.Name, g.Id, [])),
                .. schema.Routines.Select(r => new CatalogNode(r.Name, r.Id, [])),
                .. schema.Sequences.Select(q => new CatalogNode(q.Name, q.Id, [])),
                .. schema.Synonyms.Select(y => new CatalogNode(y.Name, y.Id, [])),
            ]));
        }

        if (Model.DataTypes.Count > 0)
        {
            catalog.Add(new CatalogNode(Loc.Instance["Model.DataTypes"], null, [.. Model.DataTypes.Select(t => new CatalogNode(t.Name, t.Id, []))]));
        }

        // The tree is made again only when it changed: an edit committed by a click on the tree leaves its rows in place.
        if (!CatalogNode.Same(Catalog, catalog))
        {
            Catalog.Clear();
            foreach (var node in catalog)
            {
                Catalog.Add(node);
            }
        }

        foreach (var page in Pages.OfType<DiagramViewModel>().ToList())
        {
            if (!Model.Diagrams.Contains(page.Diagram))
            {
                Pages.Remove(page);
            }
        }

        foreach (var diagram in Model.Diagrams.Where(d => !Pages.OfType<DiagramViewModel>().Any(p => p.Diagram == d)))
        {
            Pages.Add(new DiagramViewModel(this, diagram));
        }

        Diagram?.Refresh();
        if (Editor is TableDesignViewModel table)
        {
            table.Refresh();
        }
    }

    private static void Sync(ObservableCollection<ModelItem> list, IEnumerable<ModelItem> items)
    {
        list.Clear();
        foreach (var item in items)
        {
            list.Add(item);
        }
    }

    // ---- The overview's lists ------------------------------------------------------------------------

    [ObservableProperty]
    public partial ModelItem? SelectedDiagram { get; set; }

    [ObservableProperty]
    public partial ModelItem? SelectedSchema { get; set; }

    [ObservableProperty]
    public partial ModelItem? SelectedAccount { get; set; }

    [ObservableProperty]
    public partial ModelItem? SelectedScript { get; set; }

    [ObservableProperty]
    public partial ModelItem? SelectedNote { get; set; }

    [ObservableProperty]
    public partial ModelItem? SelectedDataType { get; set; }

    partial void OnSelectedSchemaChanged(ModelItem? value) => EditIfChosen(value);

    partial void OnSelectedAccountChanged(ModelItem? value) => EditIfChosen(value);

    partial void OnSelectedScriptChanged(ModelItem? value) => EditIfChosen(value);

    partial void OnSelectedNoteChanged(ModelItem? value) => EditIfChosen(value);

    partial void OnSelectedDataTypeChanged(ModelItem? value) => EditIfChosen(value);

    private void EditIfChosen(ModelItem? item)
    {
        if (item is not null)
        {
            Edit(item.Id);
        }
    }

    /// <summary>Adds a diagram and shows it.</summary>
    [RelayCommand]
    public void AddDiagram()
    {
        var diagram = new ModelDiagram { Name = ModelNames.Unique(Loc.Instance["Model.DiagramName"] + "{n}", Model.Diagrams.Select(d => d.Name)) };
        Change(Loc.Instance["Model.AddDiagram"], () => Model.Diagrams.Add(diagram));
        SelectedPage = Pages.OfType<DiagramViewModel>().First(p => p.Diagram == diagram);
    }

    /// <summary>Shows the diagram chosen in the overview (double click).</summary>
    [RelayCommand]
    public void OpenDiagram()
    {
        if (SelectedDiagram is { } item)
        {
            SelectedPage = Pages.OfType<DiagramViewModel>().FirstOrDefault(p => p.Diagram.Id == item.Id);
        }
    }

    [RelayCommand]
    public async Task RenameDiagram()
    {
        if (SelectedDiagram is { } item && Model.Diagrams.FirstOrDefault(d => d.Id == item.Id) is { } diagram
            && await AskText(Loc.Instance["Model.RenameDiagram"], diagram.Name).ConfigureAwait(true) is { Length: > 0 } name)
        {
            Change(Loc.Instance["Model.RenameDiagram"], () => diagram.Name = name.Trim());
        }
    }

    [RelayCommand]
    public void DeleteDiagram()
    {
        if (SelectedDiagram is { } item && Model.Diagrams.FirstOrDefault(d => d.Id == item.Id) is { } diagram)
        {
            Change(Loc.Instance["Model.DeleteDiagram"], () => Model.Diagrams.Remove(diagram));
        }
    }

    [RelayCommand]
    public void AddSchema()
    {
        var schema = new ModelSchema { Name = ModelNames.Unique("schema{n}", Model.Schemas.Select(s => s.Name)) };
        Change(Loc.Instance["Model.AddSchema"], () => Model.Schemas.Add(schema));
        Edit(schema.Id);
    }

    [RelayCommand]
    public void AddUser() => AddAccount(false);

    [RelayCommand]
    public void AddRole() => AddAccount(true);

    private void AddAccount(bool role)
    {
        var user = new ModelUser { Name = ModelNames.Unique(role ? "role{n}" : "user{n}", Model.Users.Select(u => u.Name)), IsRole = role };
        Change(Loc.Instance[role ? "Model.AddRole" : "Model.AddUser"], () => Model.Users.Add(user));
        Edit(user.Id);
    }

    [RelayCommand]
    public void AddScript()
    {
        var script = new ModelScript { Name = ModelNames.Unique("script{n}", Model.Scripts.Select(s => s.Name)) };
        Change(Loc.Instance["Model.AddScript"], () => Model.Scripts.Add(script));
        Edit(script.Id);
    }

    [RelayCommand]
    public void AddNote()
    {
        var note = new ModelNote { Name = ModelNames.Unique("note{n}", Model.Notes.Select(s => s.Name)) };
        Change(Loc.Instance["Model.AddNote"], () => Model.Notes.Add(note));
        Edit(note.Id);
    }

    [RelayCommand]
    public void AddDataType()
    {
        var type = new ModelDataType { Name = ModelNames.Unique("type{n}", Model.DataTypes.Select(s => s.Name)), BaseType = "VARCHAR(45)" };
        Change(Loc.Instance["Model.AddDataType"], () => Model.DataTypes.Add(type));
        Edit(type.Id);
    }

    /// <summary>Opens (or makes) the diagram that shows every data type.</summary>
    [RelayCommand]
    public void DataTypesDiagram()
    {
        var name = Loc.Instance["Model.DataTypes"];
        var diagram = Model.Diagrams.FirstOrDefault(d => d.Name == name);
        Change(Loc.Instance["Model.DataTypes"], () =>
        {
            if (diagram is null)
            {
                diagram = new ModelDiagram { Name = name };
                Model.Diagrams.Add(diagram);
            }

            var x = 40.0;
            foreach (var type in Model.DataTypes.Where(t => !diagram.Figures.Any(f => f.ObjectId == t.Id)))
            {
                diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.DataType, ObjectId = type.Id, X = x, Y = 40 });
                x += 220;
            }

            DiagramScene.Fit(Model, diagram);
        });
        SelectedPage = Pages.OfType<DiagramViewModel>().First(p => p.Diagram == diagram);
    }

    /// <summary>Deletes the object being edited (schema, account, script, note, data type or model object) from the model.</summary>
    [RelayCommand]
    public void DeleteEdited()
    {
        if (_editedId is not { } id)
        {
            return;
        }

        Change(Loc.Instance["Explorer.Delete"], () =>
        {
            if (!ModelEditing.Delete(Model, id))
            {
                Model.Users.RemoveAll(u => u.Id == id);
                Model.Scripts.RemoveAll(s => s.Id == id);
                Model.Notes.RemoveAll(n => n.Id == id);
            }
        });
        Edit(null);
    }

    // ---- Tasks: engineering, validation, reports ------------------------------------------------------

    /// <summary>The task panel shown beside the pages (forward or reverse engineering, validation, a report), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTask))]
    public partial object? ActiveTask { get; set; }

    public bool HasTask => ActiveTask is not null;

    [RelayCommand]
    public void CloseTask() => ActiveTask = null;

    [RelayCommand]
    public void ForwardToScript() => ActiveTask = new ForwardEngineerViewModel(this, toServer: false);

    [RelayCommand]
    public void ForwardToServer() => ActiveTask = new ForwardEngineerViewModel(this, toServer: true);

    [RelayCommand]
    public void ReverseFromDatabase() => ActiveTask = new ReverseEngineerViewModel(this);

    [RelayCommand]
    public void ImportScript() => ActiveTask = new ImportScriptViewModel(this);

    [RelayCommand]
    public void Synchronize() => ActiveTask = new ModelSyncViewModel(this);

    [RelayCommand]
    public void Validate()
    {
        var validation = new ValidationViewModel(this);
        validation.Run();
        ActiveTask = validation;
    }

    [RelayCommand]
    public void Report() => ActiveTask = new ReportViewModel(this);
}

/// <summary>A recent model on the welcome page and in the File menu: its name, when it was opened and its database.</summary>
public sealed class RecentModelItem(Dude.Core.Settings.RecentModel entry, Action<string> open)
{
    public string Path => entry.Path;

    public string Name => System.IO.Path.GetFileNameWithoutExtension(entry.Path);

    public string Detail => Loc.Instance.Format("Welcome.ModelDetail", entry.Opened.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture),
        entry.DataSource ?? Loc.Instance["Welcome.NoDatabase"]);

    /// <summary>The File menu's entry.</summary>
    public string Title => $"{Name} · {Detail}";

    public System.Windows.Input.ICommand Open { get; } = new RelayCommand(() => open(entry.Path));
}

/// <summary>The first page of a model: its lists and options.</summary>
public sealed class ModelOverviewPage(ModelDocumentViewModel document)
{
    public ModelDocumentViewModel Document => document;

    public string Name { get; } = Loc.Instance["Model.Overview"];
}

/// <summary>A row of the catalog palette: a schema, or an object that can be dragged onto a diagram.</summary>
public sealed record CatalogNode(string Name, string? Id, IReadOnlyList<CatalogNode> Children)
{
    /// <summary>Whether two trees show the same names and objects.</summary>
    public static bool Same(IReadOnlyList<CatalogNode> a, IReadOnlyList<CatalogNode> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Id == p.Second.Id && Same(p.First.Children, p.Second.Children));
}

/// <summary>Names for new objects that the model does not use yet.</summary>
public static class ModelNames
{
    /// <summary>The template with {n} empty, 2, 3… until the name is free (case ignored).</summary>
    public static string Unique(string template, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ModelEditing.Unique(template, new Dictionary<string, string>(), names.Contains);
    }
}
