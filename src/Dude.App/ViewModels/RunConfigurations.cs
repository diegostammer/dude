using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Execution;

namespace Dude.App.ViewModels;

/// <summary>The run configurations page of Settings: add, edit, remove and run saved run configurations.</summary>
public sealed partial class RunConfigurationsViewModel(AppServices services) : ObservableObject
{
    private ObservableCollection<RunConfigurationRow>? _rows;

    /// <summary>Runs a configuration by name (set by the window).</summary>
    public Func<string, Task>? Run { get; set; }

    /// <summary>Called after the list changed (the window re-registers the run commands).</summary>
    public Action? Changed { get; set; }

    public ObservableCollection<RunConfigurationRow> Rows => _rows ??= [.. services.Settings.Current.RunConfigurations.Select(c => new RunConfigurationRow(c, this))];

    public IReadOnlyList<DataSource> DataSources => services.DataSources.All;

    [ObservableProperty] public partial RunConfigurationRow? Selected { get; set; }

    internal void Save()
    {
        services.Settings.Current.RunConfigurations = [.. Rows.Select(r => r.Model)];
        services.Settings.Save();
        Changed?.Invoke();
    }

    [RelayCommand]
    public void Add()
    {
        var row = new RunConfigurationRow(new RunConfiguration
        {
            Name = Loc.Instance.Format("Run.NewConfiguration", Rows.Count + 1),
            DataSourceId = services.DataSources.All.FirstOrDefault()?.Id,
        }, this);
        Rows.Add(row);
        Selected = row;
        Save();
    }

    [RelayCommand]
    public void Remove()
    {
        if (Selected is { } row)
        {
            Rows.Remove(row);
            Selected = Rows.FirstOrDefault();
            Save();
        }
    }

    [RelayCommand]
    public async Task RunSelectedAsync()
    {
        if (Selected is { } row && Run is { } run)
        {
            await run(row.Name).ConfigureAwait(true);
        }
    }
}

/// <summary>One run configuration being edited; every change is saved at once.</summary>
public sealed class RunConfigurationRow(RunConfiguration model, RunConfigurationsViewModel page) : ObservableObject
{
    public RunConfiguration Model => model;

    private void Set(Action change)
    {
        change();
        OnPropertyChanged(string.Empty);
        page.Save();
    }

    private static List<string> Names(string? value) =>
        [.. (value ?? string.Empty).Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public string Name
    {
        get => model.Name;
        set => Set(() => model.Name = value ?? string.Empty);
    }

    public DataSource? Source
    {
        get => page.DataSources.FirstOrDefault(s => s.Id == model.DataSourceId);
        set => Set(() => model.DataSourceId = value?.Id);
    }

    public string? Schema
    {
        get => model.Schema;
        set => Set(() => model.Schema = value);
    }

    public string? ScriptFile
    {
        get => model.ScriptFile;
        set => Set(() => model.ScriptFile = value);
    }

    public string? Sql
    {
        get => model.Sql;
        set => Set(() => model.Sql = value);
    }

    public string? BeforeCommand
    {
        get => model.BeforeCommand;
        set => Set(() => model.BeforeCommand = value);
    }

    /// <summary>Configurations to run first, comma-separated.</summary>
    public string Before
    {
        get => string.Join(", ", model.Before);
        set => Set(() => model.Before = Names(value));
    }

    public bool DisconnectFirst
    {
        get => model.DisconnectFirst;
        set => Set(() => model.DisconnectFirst = value);
    }

    public string? OutputFile
    {
        get => model.OutputFile;
        set => Set(() => model.OutputFile = value);
    }

    /// <summary>The members of a compound configuration, comma-separated.</summary>
    public string Members
    {
        get => string.Join(", ", model.Members);
        set => Set(() => model.Members = Names(value));
    }
}
