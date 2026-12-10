using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>Settings of modeling: undo depth, auto-save, the table designer's ALTER options and table templates.</summary>
public sealed partial class SettingsDocumentViewModel
{
    private ModelingSettings M => S.Modeling;

    /// <summary>How many model changes undo keeps.</summary>
    public decimal ModelUndoSteps
    {
        get => M.UndoSteps;
        set
        {
            M.UndoSteps = (int)value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Seconds between automatic saves of a changed model; 0 turns it off.</summary>
    public decimal ModelAutoSaveSeconds
    {
        get => M.AutoSaveSeconds;
        set
        {
            M.AutoSaveSeconds = (int)value;
            Save();
            OnPropertyChanged();
        }
    }

    public static IReadOnlyList<string> AlterAlgorithms => TableDesignDocumentViewModel.Algorithms;

    public static IReadOnlyList<string> AlterLocks => TableDesignDocumentViewModel.Locks;

    public string ModelAlterAlgorithm
    {
        get => M.AlterAlgorithm;
        set
        {
            M.AlterAlgorithm = value;
            Save();
            OnPropertyChanged();
        }
    }

    public string ModelAlterLock
    {
        get => M.AlterLock;
        set
        {
            M.AlterLock = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>The table templates (names).</summary>
    public ObservableCollection<string> TableTemplates => _tableTemplates ??= [.. M.TableTemplates.Select(t => t.Name)];

    private ObservableCollection<string>? _tableTemplates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemplateName), nameof(TemplateColumns), nameof(HasTableTemplate))]
    public partial string? SelectedTableTemplate { get; set; }

    private TableTemplate? Template => M.TableTemplates.FirstOrDefault(t => t.Name == SelectedTableTemplate);

    public bool HasTableTemplate => Template is not null;

    /// <summary>The chosen template's name; a name another template has is not taken.</summary>
    public string TemplateName
    {
        get => Template?.Name ?? string.Empty;
        set
        {
            var name = value.Trim();
            if (Template is { } template && name.Length > 0 && M.TableTemplates.All(t => t.Name != name))
            {
                var at = TableTemplates.IndexOf(template.Name);
                template.Name = name;
                Save();
                TableTemplates[at] = name;
                SelectedTableTemplate = name;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>The chosen template's columns, one per line.</summary>
    public string TemplateColumns
    {
        get => Template?.Columns ?? string.Empty;
        set
        {
            if (Template is { } template)
            {
                template.Columns = value.Trim();
                Save();
            }

            OnPropertyChanged();
        }
    }

    [RelayCommand]
    public void AddTableTemplate()
    {
        var name = ModelNames.Unique("template{n}", M.TableTemplates.Select(t => t.Name));
        M.TableTemplates.Add(new TableTemplate { Name = name, Columns = "id INT PK AI NN" });
        Save();
        TableTemplates.Add(name);
        SelectedTableTemplate = name;
    }

    [RelayCommand]
    public void RemoveTableTemplate()
    {
        if (Template is { } template)
        {
            M.TableTemplates.Remove(template);
            Save();
            TableTemplates.Remove(template.Name);
            SelectedTableTemplate = TableTemplates.FirstOrDefault();
        }
    }
}
