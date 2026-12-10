using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>The context help panel: the server's reference help for the keyword or function at the caret.</summary>
public sealed partial class QueryConsoleViewModel
{
    private string? _helpShown;
    private int _helpRequest;

    /// <summary>Whether the data source's server has reference help (MySQL and MariaDB).</summary>
    public bool HasServerHelp => ServerHelp.Supports(Source);

    [ObservableProperty] public partial bool ShowHelp { get; set; }

    /// <summary>The page shown: a topic, or a list of topics and categories to pick from.</summary>
    [ObservableProperty] public partial HelpPage? HelpPage { get; private set; }

    /// <summary>Which help is shown (the server's product and version), or why there is none.</summary>
    [ObservableProperty] public partial string? HelpStatus { get; private set; }

    /// <summary>The panel follows the caret (else it changes only when asked); a setting shared by every console.</summary>
    public bool HelpFollowsCaret
    {
        get => _services.Settings.Current.Editor.ContextHelpFollowsCaret;
        set
        {
            _services.Settings.Current.Editor.ContextHelpFollowsCaret = value;
            _services.Settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Raised to open the help browser on this console's data source.</summary>
    public event EventHandler? HelpBrowserRequested;

    partial void OnShowHelpChanged(bool value)
    {
        if (value)
        {
            _ = ShowHelpAtCaretAsync();
        }
    }

    private void HelpCaretMoved()
    {
        if (ShowHelp && HelpFollowsCaret && HelpTopics.At(Text, Caret, Dialect) is { Count: > 0 } searches && searches[0] != _helpShown)
        {
            _ = LookUpAsync(searches);
        }
    }

    /// <summary>Shows the help for the word at the caret (and opens the panel).</summary>
    [RelayCommand]
    public Task ShowHelpAtCaretAsync()
    {
        ShowHelp = true;
        return HelpTopics.At(Text, Caret, Dialect) is { Count: > 0 } searches ? LookUpAsync(searches) : Task.CompletedTask;
    }

    /// <summary>Shows a topic or category picked from the list.</summary>
    [RelayCommand]
    public Task ShowHelpTopicAsync(string? topic) => topic is null ? Task.CompletedTask : LookUpAsync([topic]);

    [RelayCommand]
    public void CloseHelp() => ShowHelp = false;

    [RelayCommand]
    public void BrowseHelp() => HelpBrowserRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Looks the searches up in turn: the first topic found wins, else the first list of matches.</summary>
    private async Task LookUpAsync(IReadOnlyList<string> searches)
    {
        if (!HasServerHelp)
        {
            HelpStatus = Loc.Instance["Help.NotAvailable"];
            return;
        }

        var request = ++_helpRequest;
        _helpShown = searches[0];
        HelpPage? found = null;
        try
        {
            foreach (var search in searches)
            {
                var page = await _services.ServerHelp.LookUpAsync(Source, Dialect.Product, Dialect.ServerVersion, search).ConfigureAwait(true);
                found = page.IsTopic || (found is null && page.HasEntries) ? page : found;
                if (page.IsTopic)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (request == _helpRequest)
            {
                HelpStatus = Loc.Instance.Format("Help.Failed", e.Message);
            }

            return;
        }

        if (request != _helpRequest)
        {
            return; // the caret moved on meanwhile
        }

        HelpPage = found;
        HelpStatus = found is null
            ? Loc.Instance.Format("Help.NothingFound", searches[^1])
            : Dialect.Product is { } product ? Loc.Instance.Format("Help.Reference", product, Dialect.ServerVersion) : null;
    }
}
