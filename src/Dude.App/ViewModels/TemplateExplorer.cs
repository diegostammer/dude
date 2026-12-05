using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>A row of the template explorer: a folder (with its templates) or a template.</summary>
public sealed class TemplateNode(string label, ScriptTemplate? template, bool isMine)
{
    public string Label { get; } = label;

    public ScriptTemplate? Template { get; } = template;

    /// <summary>A template (or folder) of the user's own, which can be deleted.</summary>
    public bool IsMine { get; } = isMine;

    public ObservableCollection<TemplateNode> Children { get; } = [];
}

/// <summary>
/// Template Explorer (right tool window): the built-in SQL Server script templates by object type and task, and the
/// user's own folders and templates. A template opens in a new console (or goes into the active one); its
/// &lt;name, type, value&gt; parameters are then filled in with Specify Values.
/// </summary>
public sealed partial class TemplateExplorerToolViewModel : Tool
{
    private readonly AppServices _services;

    public TemplateExplorerToolViewModel(AppServices services)
    {
        _services = services;
        Id = "templates";
        Title = Loc.Instance["Templates.Title"];
        CanClose = false;
        Refresh();
    }

    public ObservableCollection<TemplateNode> Folders { get; } = [];

    [ObservableProperty] public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTemplate), nameof(CanDelete), nameof(Preview))]
    public partial TemplateNode? Selected { get; set; }

    public bool HasTemplate => Selected?.Template is not null;

    public bool CanDelete => Selected is { IsMine: true };

    /// <summary>The selected template's text.</summary>
    public string Preview => Selected?.Template?.Body ?? string.Empty;

    /// <summary>Opens a script in a new console (set by the window: on the active console's data source).</summary>
    public Action<string>? OpenScript { get; set; }

    /// <summary>The active console, to insert into and to make templates from (set by the window).</summary>
    public Func<QueryConsoleViewModel?>? ActiveConsole { get; set; }

    /// <summary>Asks the user for a name (set by the window).</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    partial void OnFilterChanged(string value) => Refresh();

    private Core.Settings.AppSettings Settings => _services.Settings.Current;

    /// <summary>Lists the folders and templates again (built-in ones, then the user's, filtered by name).</summary>
    [RelayCommand]
    public void Refresh()
    {
        Selected = null;
        Folders.Clear();
        var mine = Settings.ScriptTemplates;
        var all = ScriptTemplates.BuiltIn.Concat(mine).ToList();
        foreach (var folder in ScriptTemplates.Folders(all, Settings.ScriptTemplateFolders))
        {
            var node = new TemplateNode(folder, null, Settings.ScriptTemplateFolders.Contains(folder, StringComparer.OrdinalIgnoreCase));
            foreach (var template in all.Where(t => t.Folder == folder && (Filter.Length == 0 || t.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase))))
            {
                node.Children.Add(new TemplateNode(template.Name, template, mine.Contains(template)));
            }

            if (node.Children.Count > 0 || (Filter.Length == 0 && node.IsMine))
            {
                Folders.Add(node);
            }
        }
    }

    /// <summary>Opens the selected template in a new console.</summary>
    [RelayCommand]
    public void Open()
    {
        if (Selected?.Template is { } template)
        {
            OpenScript?.Invoke(template.Body);
        }
    }

    /// <summary>Puts the selected template into the active console at its caret.</summary>
    [RelayCommand]
    public void Insert()
    {
        if (Selected?.Template is { } template && ActiveConsole?.Invoke() is { } console)
        {
            console.InsertText(template.Body);
        }
    }

    /// <summary>A new folder of the user's own.</summary>
    [RelayCommand]
    public async Task NewFolderAsync()
    {
        if (AskText is null || await AskText(Loc.Instance["Templates.FolderName"], string.Empty).ConfigureAwait(true) is not { } answer
            || answer.Trim() is not { Length: > 0 } name || Settings.ScriptTemplateFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        Settings.ScriptTemplateFolders.Add(name);
        _services.Settings.Save();
        Refresh();
    }

    /// <summary>A new template of the user's own from the active console's text, in the selected folder.</summary>
    [RelayCommand]
    public async Task NewTemplateAsync()
    {
        var console = ActiveConsole?.Invoke();
        var folder = Selected is { Template: { } t } ? t.Folder : Selected?.Label ?? Loc.Instance["Templates.MyTemplates"];
        if (console is null || console.Text.Trim().Length == 0 || AskText is null
            || await AskText(Loc.Instance["Templates.TemplateName"], string.Empty).ConfigureAwait(true) is not { } answer || answer.Trim() is not { Length: > 0 } name)
        {
            return;
        }

        Settings.ScriptTemplates.RemoveAll(s => s.Folder == folder && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        Settings.ScriptTemplates.Add(new ScriptTemplate(folder, name, console.Text) { Dialect = console.Dialect.Name });
        _services.Settings.Save();
        Refresh();
    }

    /// <summary>Deletes the selected template or folder of the user's own (a folder with its templates).</summary>
    [RelayCommand]
    public void Delete()
    {
        if (Selected is not { IsMine: true } node)
        {
            return;
        }

        if (node.Template is { } template)
        {
            Settings.ScriptTemplates.Remove(template);
        }
        else
        {
            Settings.ScriptTemplateFolders.RemoveAll(f => string.Equals(f, node.Label, StringComparison.OrdinalIgnoreCase));
            Settings.ScriptTemplates.RemoveAll(t => string.Equals(t.Folder, node.Label, StringComparison.OrdinalIgnoreCase));
        }

        _services.Settings.Save();
        Refresh();
    }
}
