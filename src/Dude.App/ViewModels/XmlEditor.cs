using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>An XML schema the XML editor checks with: its name (a file, a schema collection) and text.</summary>
public sealed record XmlSchemaSource(string Name, string Text)
{
    /// <summary>The name with the namespaces the schema declares.</summary>
    public string Display => XmlSchemas.Namespaces(Text) is { Count: > 0 } namespaces ? $"{Name} ({string.Join(", ", namespaces.Select(n => n.Length == 0 ? "-" : n))})" : Name;
}

/// <summary>A problem of the XML as the editor lists it.</summary>
public sealed record XmlIssueItem(XmlIssue Issue)
{
    public string Text => Issue.Line > 0 ? Loc.Instance.Format("Xml.IssueAt", Issue.Line, Issue.Column, Issue.Message) : Issue.Message;
}

/// <summary>
/// The XML editor (a tab): an XML file, or an XML value of a data editor's cell, coloured as XML and checked against the
/// schemas it is given (a SQL Server column's schema collection, XSD files added here): problems are listed and
/// underlined. A file is saved; a cell's value is applied to the cell, to be submitted with the data editor's changes.
/// </summary>
public sealed partial class XmlEditorViewModel : DudeDocument
{
    public const string KindName = "xml";

    private readonly Action<string>? _apply;

    /// <summary>An XML file.</summary>
    public XmlEditorViewModel(string path, string? id = null)
        : base(KindName, id ?? $"{KindName}:{Uri.EscapeDataString(path)}:{Guid.NewGuid():N}", System.IO.Path.GetFileName(path))
    {
        Path = path;
        Text = File.ReadAllText(path);
        Loaded();
    }

    /// <summary>A cell's value; <paramref name="apply"/> writes the edited XML back to the cell (null: read only).</summary>
    public XmlEditorViewModel(string title, string text, IEnumerable<XmlSchemaSource> schemas, Action<string>? apply)
        : base(KindName, $"{KindName}:cell:{Guid.NewGuid():N}", title)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        _apply = apply;
        Text = text;
        foreach (var schema in schemas)
        {
            Schemas.Add(schema);
        }

        Loaded();
    }

    /// <summary>The file (null for a cell's value).</summary>
    public string? Path { get; }

    /// <summary>The file named in a tab id (so a restored tab reopens its file), or null.</summary>
    public static string? PathOf(string id) =>
        id.Split(':') is [_, var path, _] && path != "cell" ? Uri.UnescapeDataString(path) : null;

    public override string ObjectKey => Path is null ? Id : $"{KindName}:{Path}";

    /// <summary>File extensions the XML editor opens.</summary>
    public static bool Handles(string path) =>
        path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the edited XML can be saved or applied (a file, or a cell that can be edited).</summary>
    public bool CanSave => Path is not null || _apply is not null;

    /// <summary>"Save" for a file, "Apply to cell" for a cell's value.</summary>
    public string SaveLabel => Loc.Instance[Path is null ? "Xml.Apply" : "Xml.Save"];

    public ObservableCollection<XmlSchemaSource> Schemas { get; } = [];

    [ObservableProperty]
    public partial string Text { get; set; }

    [ObservableProperty]
    public partial bool IsDirty { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<XmlIssueItem> Issues { get; private set; } = [];

    /// <summary>The result of the last check, save or format.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    /// <summary>Asks for a schema file to add (set by the window).</summary>
    public Func<FileChoice, Task<string?>>? PickFile { get; set; }

    private void Loaded()
    {
        IsDirty = false;
        Schemas.CollectionChanged += (_, _) => Validate();
        Validate();
    }

    partial void OnTextChanged(string value) => IsDirty = true;

    /// <summary>Checks the XML: well formed, and valid for the schemas.</summary>
    [RelayCommand]
    public void Validate()
    {
        Issues = [.. XmlSchemas.Validate(Text, Schemas.Select(s => s.Text)).Select(i => new XmlIssueItem(i))];
        Status = Issues.Count == 0
            ? Loc.Instance[Schemas.Count == 0 ? "Xml.WellFormed" : "Xml.Valid"]
            : Loc.Instance.Format("Xml.Problems", Issues.Count(i => !i.Issue.IsWarning), Issues.Count(i => i.Issue.IsWarning));
    }

    /// <summary>Indents the XML (when it is well formed).</summary>
    [RelayCommand]
    public void Format()
    {
        var check = CellValues.CheckXml(Text);
        if (check.Formatted is { } formatted)
        {
            Text = formatted;
            Validate();
        }
        else
        {
            Status = Loc.Instance.Format("Value.Invalid", check.Line, check.Column, check.Error);
        }
    }

    /// <summary>Adds an XSD file to check with.</summary>
    [RelayCommand]
    public async Task AddSchemaAsync()
    {
        if (PickFile is { } pick && await pick(new FileChoice(Loc.Instance["Xml.AddSchema"], false, string.Empty, ["*.xsd"])).ConfigureAwait(true) is { Length: > 0 } file)
        {
            Schemas.Add(new XmlSchemaSource(System.IO.Path.GetFileName(file), await File.ReadAllTextAsync(file).ConfigureAwait(true)));
        }
    }

    [RelayCommand]
    public void RemoveSchema(XmlSchemaSource schema) => Schemas.Remove(schema);

    /// <summary>Saves the file, or applies the XML to the cell; XML with errors (not well formed, against its schemas) is not applied.</summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        Validate();
        if (Path is { } path)
        {
            await File.WriteAllTextAsync(path, Text).ConfigureAwait(true);
            Status = Loc.Instance.Format("Console.SavedAs", path);
            IsDirty = false;
        }
        else if (_apply is { } apply && Issues.All(i => i.Issue.IsWarning))
        {
            apply(Text);
            Status = Loc.Instance["Xml.Applied"];
            IsDirty = false;
        }
    }
}
