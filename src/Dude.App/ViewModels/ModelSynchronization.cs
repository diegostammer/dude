using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>A difference between the model and the database, with what synchronising does with it.</summary>
public sealed partial class SyncItemViewModel : ObservableObject
{
    private readonly Action _changed;

    public SyncItemViewModel(SyncDifference difference, Action changed)
    {
        Difference = difference;
        _changed = changed;
        Direction = difference.Direction;
    }

    public SyncDifference Difference { get; }

    /// <summary>"schema.name".</summary>
    public string Label => Difference.Key;

    public string KindText => Loc.Instance["Model.ObjectKind." + char.ToUpperInvariant(Difference.Kind[0]) + Difference.Kind[1..]];

    /// <summary>The name of the row's direction picker (one per object).</summary>
    public string DirectionName => Loc.Instance.Format("Model.Sync.DirectionOf", Label);

    public static IReadOnlyList<Choice<SyncDirection>> Directions =>
        [.. Enum.GetValues<SyncDirection>().Select(d => new Choice<SyncDirection>(d, Loc.Instance["Model.Sync." + d]))];

    [ObservableProperty]
    public partial SyncDirection Direction { get; set; }

    partial void OnDirectionChanged(SyncDirection value)
    {
        Difference.Direction = value;
        _changed();
    }
}

/// <summary>The differences of one kind: only in the model, only in the database, or changed.</summary>
public sealed record SyncGroup(string Title, IReadOnlyList<SyncItemViewModel> Items);

/// <summary>
/// Synchronising the model with a live database: compares the chosen schemas, shows the differences grouped with the DDL
/// of both sides, and applies each one as its direction says, to the model (undoable) and to the database (after
/// reviewing the script).
/// </summary>
public sealed partial class ModelSyncViewModel : ModelTaskViewModel
{
    private DataModel? _database;
    private List<SyncDifference> _differences = [];

    public ModelSyncViewModel(ModelDocumentViewModel document)
        : base(document) => Source = DataSources.FirstOrDefault();

    /// <summary>The schemas compared (the model's and the database's).</summary>
    public ObservableCollection<ObjectChoice> Schemas { get; } = [];

    public ObservableCollection<SyncGroup> Groups { get; } = [];

    public bool IsCompared => _database is not null;

    public bool HasDifferences => _differences.Count > 0;

    /// <summary>The row chosen in the differences (a group or an object).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected))]
    [NotifyPropertyChangedFor(nameof(ModelDdl))]
    [NotifyPropertyChangedFor(nameof(DatabaseDdl))]
    public partial object? SelectedNode { get; set; }

    public SyncItemViewModel? Selected => SelectedNode as SyncItemViewModel;

    public string ModelDdl => Selected?.Difference.ModelDdl ?? string.Empty;

    public string DatabaseDdl => Selected?.Difference.DatabaseDdl ?? string.Empty;

    /// <summary>What the database runs for the objects set to update it.</summary>
    [ObservableProperty]
    public partial string Script { get; set; } = string.Empty;

    /// <summary>Reads the database and compares it with the model.</summary>
    [RelayCommand]
    public async Task Compare()
    {
        if (Source is not { } source)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var root = await ReadDatabaseAsync(source).ConfigureAwait(true);
            var database = new DataModel { Name = source.Name, Engine = Document.Model.Engine, Schemas = [] };
            CatalogImport.Import(database, CatalogImport.Importable(root), ConflictRule.Overwrite);
            var chosen = Schemas.Count > 0
                ? Schemas.Where(s => s.IsChosen).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : Document.Model.Schemas.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _database = database;
            Schemas.Clear();
            foreach (var name in Document.Model.Schemas.Select(s => s.Name).Concat(database.Schemas.Select(s => s.Name)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase))
            {
                var choice = new ObjectChoice(name, name, chosen.Contains(name));
                choice.PropertyChanged += (_, _) => Recompute();
                Schemas.Add(choice);
            }

            OnPropertyChanged(nameof(IsCompared));
            Recompute();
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

    /// <summary>
    /// Compares again with the database as last read (after a schema was chosen or the model changed); a difference that
    /// is still there keeps the direction chosen for it.
    /// </summary>
    private void Recompute()
    {
        var chosen = _differences.ToDictionary(d => (d.Key, d.Kind, d.Change), d => d.Direction);
        _differences = ModelSync.Compare(Document.Model, _database!, Document.Sql, Schemas.Where(s => s.IsChosen).Select(s => s.Key));
        foreach (var difference in _differences)
        {
            difference.Direction = chosen.GetValueOrDefault((difference.Key, difference.Kind, difference.Change), difference.Direction);
        }

        Groups.Clear();
        foreach (var group in _differences.GroupBy(d => d.Change).OrderBy(g => g.Key))
        {
            Groups.Add(new SyncGroup(Loc.Instance.Format("Model.Sync.Group." + group.Key, group.Count()), [.. group.Select(d => new SyncItemViewModel(d, UpdateScript))]));
        }

        SelectedNode = null;
        OnPropertyChanged(nameof(HasDifferences));
        UpdateScript();
        Say(_differences.Count == 0 ? Loc.Instance["Model.Sync.InSync"] : Loc.Instance.Format("Model.Sync.Count", _differences.Count));
    }

    private void UpdateScript() => Script = ModelSync.SourceScript(Document.Model, _database!, Document.Sql, _differences);

    [RelayCommand]
    public void AllToModel() => SetAll(SyncDirection.UpdateModel);

    [RelayCommand]
    public void AllToSource() => SetAll(SyncDirection.UpdateSource);

    [RelayCommand]
    public void IgnoreAll() => SetAll(SyncDirection.Ignore);

    private void SetAll(SyncDirection direction)
    {
        foreach (var item in Groups.SelectMany(g => g.Items))
        {
            item.Direction = direction;
        }
    }

    /// <summary>Makes the model like the database for the objects set to update the model (one undo step).</summary>
    [RelayCommand]
    public void ApplyToModel()
    {
        if (_database is not { } database)
        {
            return;
        }

        var count = 0;
        Document.Change(Loc.Instance["Model.Sync.Title"], () => count = ModelSync.ApplyToModel(Document.Model, database, _differences));
        Recompute();
        Say(Loc.Instance.Format("Model.Sync.ModelUpdated", count));
    }

    /// <summary>Runs the script on the database, then compares again.</summary>
    [RelayCommand]
    public async Task ApplyToDatabase()
    {
        if (Source is not { } source || Script.Length == 0)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await RunScriptAsync(source, Script).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Say(Loc.Instance.Format("Backup.Failed", e.Message), true);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        await Compare().ConfigureAwait(true);
        if (!StatusIsError)
        {
            Say(Loc.Instance.Format("Model.Sync.DatabaseUpdated", source.Name));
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
}
