using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A found database in the list, ticked to be added.</summary>
public sealed partial class FoundDatabaseItem(FoundDatabase found) : ObservableObject
{
    public FoundDatabase Found => found;

    public string Name => found.Source.Name;

    /// <summary>"user@host:port/database · where it was found".</summary>
    public string Detail =>
        $"{(found.Source.User is null ? string.Empty : found.Source.User + "@")}{found.Source.Host}{(found.Source.Port is { } port ? ":" + port : string.Empty)}/{found.Source.Database} · {found.Origin}";

    [ObservableProperty] public partial bool IsChecked { get; set; } = true;
}

/// <summary>
/// Databases found in a project folder or in another tool's connection list, or servers found on the network; the
/// ticked ones become data sources (with the password written next to them, saved in the secret store).
/// </summary>
public sealed partial class FoundDatabasesViewModel : DudeDocument
{
    public const string KindName = "found-databases";

    private readonly AppServices _services;

    public FoundDatabasesViewModel(AppServices services, string where, IReadOnlyList<FoundDatabase> found, string? id = null)
        : base(KindName, id ?? KindName + ":" + Guid.NewGuid().ToString("N"), Loc.Instance["Found.Title"], "Found.Title")
    {
        _services = services;
        Load(where, found);
    }

    private void Load(string where, IReadOnlyList<FoundDatabase> found)
    {
        Where = where;
        Items.Clear();
        foreach (var item in found)
        {
            Items.Add(new FoundDatabaseItem(item));
        }

        OnPropertyChanged(nameof(Where));
        OnPropertyChanged(nameof(NothingFound));
    }

    public override Dictionary<string, string> CaptureState() => new() { ["where"] = Where };

    /// <summary>Reopened with the session: searches the same folder or file again.</summary>
    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue("where", out var where))
        {
            Load(where, Directory.Exists(where) ? DatabaseFinder.Scan(where, _services.Drivers) : DatabaseFinder.Read(where, _services.Drivers));
        }
    }

    public override string? TabIcon => "Search";

    /// <summary>Every search gets a tab of its own.</summary>
    public override string ObjectKey => Id!;

    /// <summary>The folder or file that was searched.</summary>
    public string Where { get; private set; } = string.Empty;

    public ObservableCollection<FoundDatabaseItem> Items { get; } = [];

    public bool NothingFound => Items.Count == 0;

    [ObservableProperty] public partial string? Status { get; set; }

    /// <summary>Adds the ticked databases as data sources (names made unique); returns them.</summary>
    [RelayCommand]
    public void Add()
    {
        var added = 0;
        foreach (var item in Items.Where(i => i.IsChecked).ToList())
        {
            var source = _services.DataSources.Save(item.Found.Source with { Name = _services.DataSources.UniqueName(item.Found.Source.Name) });
            if (item.Found.Password is { Length: > 0 } password)
            {
                _services.Secrets.Set(source.SecretKey, password);
            }

            Items.Remove(item);
            added++;
        }

        Status = Loc.Instance.Format("Found.Added", added);
        OnPropertyChanged(nameof(NothingFound));
    }
}
