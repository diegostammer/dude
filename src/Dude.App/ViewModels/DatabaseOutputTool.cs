using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;

namespace Dude.App.ViewModels;

/// <summary>A message the server sent a session (RAISE NOTICE, warnings, NOTIFY).</summary>
public sealed record ServerOutputRow(DateTimeOffset At, string Severity, string Text)
{
    public string Time => At.ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture);
}

/// <summary>
/// Database output (bottom tool window): for the console the user works in, the messages its session received
/// (RAISE NOTICE and the like), its execution log, and its results and plans, which open in tabs of their own.
/// </summary>
public sealed partial class DatabaseOutputToolViewModel : Tool
{
    public DatabaseOutputToolViewModel()
    {
        Id = "dboutput";
        Title = Loc.Instance["DbOutput.Title"];
        CanClose = false;
    }

    /// <summary>The console the window follows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Messages), nameof(Log), nameof(Results), nameof(Following))]
    public partial QueryConsoleViewModel? Console { get; private set; }

    public ObservableCollection<ServerOutputRow> Messages => Console is { } console ? console.ServerOutput : [];

    public ObservableCollection<ConsoleLogRow> Log => Console is { } console ? console.Log : [];

    public ObservableCollection<ResultTabViewModel> Results => Console is { } console ? console.Results : [];

    /// <summary>"Following: console title", or a hint when no console is active.</summary>
    public string Following => Console is { } console ? Loc.Instance.Format("DbOutput.Following", console.Title ?? console.Id) : Loc.Instance["DbOutput.NoConsole"];

    /// <summary>Follows the active tab when it is a console.</summary>
    public void Follow(object? dockable)
    {
        if (dockable is QueryConsoleViewModel console)
        {
            Console = console;
        }
    }

    [RelayCommand]
    public void Clear() => Console?.ServerOutput.Clear();

    [RelayCommand]
    public void OpenResult(ResultTabViewModel? result)
    {
        if (result is not null)
        {
            Console?.OpenResultInTab(result);
        }
    }
}
