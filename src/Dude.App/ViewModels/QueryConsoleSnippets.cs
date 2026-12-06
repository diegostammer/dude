using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>Where a snippet is kept.</summary>
public enum SnippetOrigin
{
    /// <summary>The user's own, kept with the settings.</summary>
    Mine,

    /// <summary>Kept on the server, for everyone who uses it.</summary>
    Shared,

    /// <summary>Comes with DUDE; read-only.</summary>
    BuiltIn,
}

/// <summary>A snippet in the console's snippet panel.</summary>
public sealed record SnippetItem(SqlTemplate Template, SnippetOrigin Origin, long SharedId = 0)
{
    public string Name => Template.Name;

    public string Description => Template.Description;

    public string OriginText => Loc.Instance["Snippets.Origin." + Origin];

    public bool IsEditable => Origin != SnippetOrigin.BuiltIn;
}

/// <summary>The snippet panel: the user's, the server's shared and the built-in snippets, to insert, copy, add, edit, share and remove.</summary>
public sealed partial class QueryConsoleViewModel
{
    private IReadOnlyList<SharedSnippet> _sharedSnippets = [];

    [ObservableProperty] public partial bool ShowSnippets { get; set; }

    /// <summary>Every snippet of this console's dialect: mine, shared, built-in.</summary>
    [ObservableProperty] public partial IReadOnlyList<SnippetItem> Snippets { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditSnippet), nameof(CanShareSnippet))]
    public partial SnippetItem? SelectedSnippet { get; set; }

    /// <summary>The name, description and body being edited for the selected snippet.</summary>
    [ObservableProperty] public partial string SnippetName { get; set; } = string.Empty;

    [ObservableProperty] public partial string SnippetDescription { get; set; } = string.Empty;

    [ObservableProperty] public partial string SnippetBody { get; set; } = string.Empty;

    [ObservableProperty] public partial string? SnippetStatus { get; private set; }

    /// <summary>The server of this console can keep shared snippets.</summary>
    public bool HasSharedSnippets => ServerSnippets.Supports(Source);

    public bool CanEditSnippet => SelectedSnippet is { IsEditable: true };

    public bool CanShareSnippet => SelectedSnippet is { Origin: SnippetOrigin.Mine } && HasSharedSnippets;

    /// <summary>The view inserts a snippet at the caret (in place of the selection, which its $SELECTION$ takes).</summary>
    public event EventHandler<SqlTemplate>? SnippetInsertRequested;

    /// <summary>The shared snippets of the server, as templates (offered with the user's in completion).</summary>
    private IEnumerable<SqlTemplate> SharedTemplates => _sharedSnippets.Select(s => s.Template);

    partial void OnShowSnippetsChanged(bool value)
    {
        if (value)
        {
            _ = RefreshSnippetsAsync();
        }
    }

    partial void OnSelectedSnippetChanged(SnippetItem? value)
    {
        SnippetName = value?.Name ?? string.Empty;
        SnippetDescription = value?.Description ?? string.Empty;
        SnippetBody = value?.Template.Body ?? string.Empty;
    }

    /// <summary>Reads the snippets again, the shared ones from the server.</summary>
    [RelayCommand]
    public async Task RefreshSnippetsAsync()
    {
        SnippetStatus = null;
        if (HasSharedSnippets)
        {
            try
            {
                _sharedSnippets = await _services.ServerSnippets.ListAsync(Source).ConfigureAwait(true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                SnippetStatus = Loc.Instance.Format("Snippets.Failed", e.Message);
            }
        }

        ListSnippets();
    }

    private void ListSnippets(string? select = null, SnippetOrigin origin = SnippetOrigin.Mine)
    {
        var dialect = Dialect.Name;
        var mine = _services.Settings.Current.Templates.Where(t => t.AppliesTo(dialect)).Select(t => new SnippetItem(t, SnippetOrigin.Mine));
        var shared = _sharedSnippets.Where(s => s.Template.AppliesTo(dialect)).Select(s => new SnippetItem(s.Template, SnippetOrigin.Shared, s.Id));
        var builtIn = SqlTemplates.BuiltIn.Where(t => t.AppliesTo(dialect)).Select(t => new SnippetItem(t, SnippetOrigin.BuiltIn));
        Snippets = [.. mine, .. shared, .. builtIn];
        SelectedSnippet = select is null ? null : Snippets.FirstOrDefault(s => s.Origin == origin && s.Name == select);
    }

    /// <summary>Inserts the selected snippet at the caret; its fields are then filled in with Tab.</summary>
    [RelayCommand]
    public void InsertSnippet()
    {
        if (SelectedSnippet is { } snippet)
        {
            SnippetInsertRequested?.Invoke(this, snippet.Template);
        }
    }

    /// <summary>Copies the selected snippet's text (each field as its name) to the clipboard.</summary>
    [RelayCommand]
    public void CopySnippet()
    {
        if (SelectedSnippet is { } snippet)
        {
            var selection = SelectionLength > 0 ? Text.Substring(SelectionStart, SelectionLength) : string.Empty;
            CopyRequested?.Invoke(this, SqlTemplates.Preview(SqlTemplates.Parse(snippet.Template.Body, TemplateContext), selection));
            SnippetStatus = Loc.Instance.Format("Snippets.Copied", snippet.Name);
        }
    }

    /// <summary>Adds a snippet of mine from the selection (or the whole text), asking for its name.</summary>
    [RelayCommand]
    public async Task AddSnippetAsync()
    {
        var body = SelectionLength > 0 ? Text.Substring(SelectionStart, SelectionLength) : Text;
        if (body.Trim().Length == 0 || AskText is not { } ask
            || await ask(Loc.Instance["Console.TemplateName"], string.Empty).ConfigureAwait(true) is not { } answer || answer.Trim().Length == 0)
        {
            return;
        }

        var name = answer.Trim();

        var templates = _services.Settings.Current.Templates;
        templates.RemoveAll(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) && t.AppliesTo(Dialect.Name));
        templates.Add(new SqlTemplate(name, ConsoleLogRow.FirstLine(body), body) { Dialect = Dialect.Name });
        _services.Settings.Save();
        ListSnippets(name);
    }

    /// <summary>Saves the edited name, description and body of the selected snippet (renaming it if the name changed).</summary>
    [RelayCommand]
    public async Task SaveSnippetAsync()
    {
        var name = SnippetName.Trim();
        if (SelectedSnippet is not { IsEditable: true } snippet || name.Length == 0)
        {
            return;
        }

        var changed = snippet.Template with { Name = name, Description = SnippetDescription.Trim(), Body = SnippetBody };
        if (snippet.Origin == SnippetOrigin.Mine)
        {
            var templates = _services.Settings.Current.Templates;
            templates[templates.IndexOf(snippet.Template)] = changed;
            _services.Settings.Save();
            ListSnippets(name);
            return;
        }

        if (await SharedAsync(() => _services.ServerSnippets.UpdateAsync(Source, snippet.SharedId, changed)).ConfigureAwait(true))
        {
            ListSnippets(name, SnippetOrigin.Shared);
        }
    }

    /// <summary>Shares the selected snippet of mine on the server.</summary>
    [RelayCommand]
    public async Task ShareSnippetAsync()
    {
        if (SelectedSnippet is { Origin: SnippetOrigin.Mine } snippet
            && await SharedAsync(() => _services.ServerSnippets.AddAsync(Source, snippet.Template)).ConfigureAwait(true))
        {
            ListSnippets(snippet.Name, SnippetOrigin.Shared);
            SnippetStatus = Loc.Instance.Format("Snippets.Shared", snippet.Name);
        }
    }

    /// <summary>Removes the selected snippet (a shared one for everyone).</summary>
    [RelayCommand]
    public async Task DeleteSnippetAsync()
    {
        if (SelectedSnippet is not { IsEditable: true } snippet)
        {
            return;
        }

        if (snippet.Origin == SnippetOrigin.Mine)
        {
            _services.Settings.Current.Templates.Remove(snippet.Template);
            _services.Settings.Save();
            ListSnippets();
            return;
        }

        if (await SharedAsync(() => _services.ServerSnippets.DeleteAsync(Source, snippet.SharedId)).ConfigureAwait(true))
        {
            ListSnippets();
        }
    }

    /// <summary>Closes the snippet panel.</summary>
    [RelayCommand]
    public void CloseSnippets() => ShowSnippets = false;

    /// <summary>Changes the server's shared snippets, then reads them again; false (with the reason shown) when that failed.</summary>
    private async Task<bool> SharedAsync(Func<Task> change)
    {
        try
        {
            await change().ConfigureAwait(true);
            _sharedSnippets = await _services.ServerSnippets.ListAsync(Source).ConfigureAwait(true);
            SnippetStatus = null;
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            SnippetStatus = Loc.Instance.Format("Snippets.Failed", e.Message);
            return false;
        }
    }
}
