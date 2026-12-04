using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Drivers;

namespace Dude.App.ViewModels;

/// <summary>A driver in the "Data sources and drivers" tab: what it is and which data sources use it.</summary>
public sealed partial class DriverDetail(IDriver driver, IReadOnlyList<DataSource> usages) : ObservableObject
{
    public string Name => driver.Info.Name;

    public string Id => driver.Info.Id;

    public string DefaultPort => driver.Info.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string Schemes => string.Join(", ", driver.Info.UrlSchemes);

    public string Properties => driver.Info.Properties.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The data sources that use the driver ("show driver usages").</summary>
    public IReadOnlyList<DataSource> Usages => usages;

    public bool IsUnused => usages.Count == 0;
}

/// <summary>A template in the "Data sources and drivers" tab.</summary>
public sealed record TemplateDetail(DataSource Template)
{
    public string Name => Template.Name;

    public string Summary => $"{Template.DriverId} · {Template.Host}{(Template.Port is { } port ? ":" + port : string.Empty)}/{Template.Database} · TLS {Template.Tls.Mode}";
}

/// <summary>
/// "Data sources and drivers": one tab that lists every data source, template and driver, and edits the one chosen
/// (data sources with the full editor; templates can start a data source or be removed; drivers show their usages).
/// </summary>
public sealed partial class DataSourcesManagerViewModel : DudeDocument
{
    public const string KindName = "data-sources-manager";

    private readonly AppServices _services;
    private readonly Func<DataSource, DataSourceEditorViewModel> _editor;
    private bool _choosing;

    /// <param name="services">The application's services.</param>
    /// <param name="editor">Makes the editor of a data source (wired like the editor tabs).</param>
    public DataSourcesManagerViewModel(AppServices services, Func<DataSource, DataSourceEditorViewModel> editor)
        : base(KindName, KindName, Loc.Instance["Manager.Title"], "Manager.Title")
    {
        _services = services;
        _editor = editor;
        services.DataSources.Changed += (_, _) => Reload();
        services.Templates.Changed += (_, _) => Reload();
        Reload();
    }

    public override string? TabIcon => "Database";

    /// <summary>Raised with a new data source made from a template, to open in an editor tab.</summary>
    public event EventHandler<DataSource>? NewFromTemplate;

    public ObservableCollection<DataSource> Sources { get; } = [];

    public ObservableCollection<DataSource> Templates { get; } = [];

    public ObservableCollection<IDriver> Drivers { get; } = [];

    [ObservableProperty] public partial DataSource? SelectedSource { get; set; }

    [ObservableProperty] public partial DataSource? SelectedTemplate { get; set; }

    [ObservableProperty] public partial IDriver? SelectedDriver { get; set; }

    /// <summary>What the right side shows: a data source editor, a template or a driver.</summary>
    [ObservableProperty] public partial object? Detail { get; set; }

    partial void OnSelectedSourceChanged(DataSource? value) => Show(value is null ? null : _editor(value), clearTemplate: true, clearDriver: true);

    partial void OnSelectedTemplateChanged(DataSource? value) => Show(value is null ? null : new TemplateDetail(value), clearSource: true, clearDriver: true);

    partial void OnSelectedDriverChanged(IDriver? value) =>
        Show(value is null ? null : new DriverDetail(value, [.. _services.DataSources.All.Where(d => string.Equals(d.DriverId, value.Info.Id, StringComparison.OrdinalIgnoreCase))]), clearSource: true, clearTemplate: true);

    /// <summary>Shows one item and clears the selection of the other two lists.</summary>
    private void Show(object? detail, bool clearSource = false, bool clearTemplate = false, bool clearDriver = false)
    {
        if (_choosing)
        {
            return;
        }

        _choosing = true;
        if (detail is not null)
        {
            SelectedSource = clearSource ? null : SelectedSource;
            SelectedTemplate = clearTemplate ? null : SelectedTemplate;
            SelectedDriver = clearDriver ? null : SelectedDriver;
            Detail = detail;
        }

        _choosing = false;
    }

    /// <summary>Starts a new data source from the selected template.</summary>
    [RelayCommand]
    public void UseTemplate()
    {
        if (SelectedTemplate is { } template)
        {
            NewFromTemplate?.Invoke(this, DataSourceTemplates.Create(template, _services.DataSources.UniqueName(template.Name)));
        }
    }

    [RelayCommand]
    public void RemoveTemplate()
    {
        if (SelectedTemplate is { } template)
        {
            Detail = null;
            _services.Templates.Remove(template.Id);
        }
    }

    /// <summary>Opens a data source that uses the shown driver.</summary>
    [RelayCommand]
    public void OpenUsage(DataSource? source) => SelectedSource = source is null ? SelectedSource : Sources.FirstOrDefault(s => s.Id == source.Id);

    private void Reload()
    {
        var source = SelectedSource?.Id;
        _choosing = true;
        Sources.Clear();
        foreach (var item in _services.DataSources.All.OrderBy(d => d.Path, StringComparer.CurrentCultureIgnoreCase))
        {
            Sources.Add(item);
        }

        Templates.Clear();
        foreach (var item in _services.Templates.All.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Templates.Add(item);
        }

        if (Drivers.Count == 0)
        {
            foreach (var driver in _services.Drivers.All.OrderBy(d => d.Info.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Drivers.Add(driver);
            }
        }

        // The edited data source stays selected (its editor keeps its unsaved state).
        SelectedSource = Sources.FirstOrDefault(s => s.Id == source);
        _choosing = false;
        if (Detail is DriverDetail && SelectedDriver is { } shown)
        {
            OnSelectedDriverChanged(shown);
        }
    }
}
