using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>A template parameter in the Specify Values panel: its name and type, and the value to put in.</summary>
public sealed partial class TemplateValueRow(TemplateParameter parameter) : ObservableObject
{
    public string Name { get; } = parameter.Name;

    public string Type { get; } = parameter.Type;

    [ObservableProperty] public partial string Value { get; set; } = parameter.Value;
}

/// <summary>Script templates in a console: their &lt;name, type, value&gt; parameters filled in all at once, and text put in at the caret.</summary>
public sealed partial class QueryConsoleViewModel
{
    [ObservableProperty] public partial bool ShowTemplateValues { get; set; }

    /// <summary>The parameters of the console's text, to fill in.</summary>
    public ObservableCollection<TemplateValueRow> TemplateValues { get; } = [];

    /// <summary>Puts text in at the caret, in place of the selection.</summary>
    public void InsertText(string text) => Edit(SelectionLength > 0 ? SelectionStart : Caret, SelectionLength, text);

    /// <summary>Opens the Specify Values panel with the text's template parameters (says so in the output when there are none).</summary>
    public void SpecifyTemplateValues()
    {
        TemplateValues.Clear();
        foreach (var parameter in ScriptTemplates.Parameters(Text))
        {
            TemplateValues.Add(new TemplateValueRow(parameter));
        }

        if (TemplateValues.Count == 0)
        {
            Output.Add(Loc.Instance["Templates.NoParameters"]);
            OutputRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        ShowTemplateValues = true;
    }

    /// <summary>Replaces every parameter of the text by the value given for its name.</summary>
    [RelayCommand]
    public void ApplyTemplateValues()
    {
        var filled = ScriptTemplates.Fill(Text, TemplateValues.ToDictionary(r => r.Name, r => r.Value, StringComparer.OrdinalIgnoreCase));
        Edit(0, Text.Length, filled, 0, 0);
        ShowTemplateValues = false;
    }

    [RelayCommand]
    public void CloseTemplateValues() => ShowTemplateValues = false;
}
