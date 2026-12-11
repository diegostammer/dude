using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>Base of the model's object editors: every change goes through the document (undo, redraw, auto-save).</summary>
public abstract class ModelEditorViewModel(ModelDocumentViewModel document) : ObservableObject
{
    protected ModelDocumentViewModel Document { get; } = document;

    /// <summary>Changes a value when it differs, recording the change for undo.</summary>
    protected void Set<T>(T current, T value, Action<T> apply, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            Document.Change(label, () => apply(value));
            OnPropertyChanged(string.Empty);
        }
    }

    protected static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A schema's name, character set, collation and comment; routines, sequences and synonyms are added here.</summary>
public sealed partial class SchemaEditorViewModel(ModelDocumentViewModel document, ModelSchema schema) : ModelEditorViewModel(document)
{
    /// <summary>Adds a stored procedure to the schema and opens its editor.</summary>
    [RelayCommand]
    public void AddRoutine()
    {
        var name = ModelNames.Unique("routine{n}", schema.Routines.Select(r => r.Name));
        var routine = new ModelRoutine { Name = name, Definition = Document.Sql.NewProcedure(name) };
        Document.Change(Loc.Instance["Model.AddRoutine"], () => schema.Routines.Add(routine));
        Document.Edit(routine.Id);
    }

    /// <summary>The engine has character sets (MySQL, MariaDB).</summary>
    public bool HasCharsets => Document.Sql.Features.HasFlag(ModelFeatures.Charsets);

    /// <summary>The engine has sequences and synonyms (SQL Server).</summary>
    public bool HasSequences => Document.Sql.Features.HasFlag(ModelFeatures.Sequences);

    /// <summary>Adds a sequence to the schema and opens its editor.</summary>
    [RelayCommand]
    public void AddSequence()
    {
        var sequence = new ModelSequence { Name = ModelNames.Unique("sequence{n}", schema.Sequences.Select(q => q.Name)) };
        Document.Change(Loc.Instance["Model.AddSequence"], () => schema.Sequences.Add(sequence));
        Document.Edit(sequence.Id);
    }

    /// <summary>Adds a synonym to the schema and opens its editor.</summary>
    [RelayCommand]
    public void AddSynonym()
    {
        var synonym = new ModelSynonym { Name = ModelNames.Unique("synonym{n}", schema.Synonyms.Select(y => y.Name)) };
        Document.Change(Loc.Instance["Model.AddSynonym"], () => schema.Synonyms.Add(synonym));
        Document.Edit(synonym.Id);
    }

    public string Name
    {
        get => schema.Name;
        set => Set(schema.Name, value.Trim(), v => schema.Name = v, Loc.Instance["Explorer.Rename"]);
    }

    public string Charset
    {
        get => schema.Charset ?? string.Empty;
        set => Set(schema.Charset, Blank(value), v => schema.Charset = v, Loc.Instance["Design.Field.charset"]);
    }

    public string Collation
    {
        get => schema.Collation ?? string.Empty;
        set => Set(schema.Collation, Blank(value), v => schema.Collation = v, Loc.Instance["Design.Field.collation"]);
    }

    public string Comment
    {
        get => schema.Comment ?? string.Empty;
        set => Set(schema.Comment, Blank(value), v => schema.Comment = v, Loc.Instance["Design.Field.comment"]);
    }
}

/// <summary>A sequence: its name, type, start, increment, bounds, cycling, cache and comment.</summary>
public sealed class SequenceEditorViewModel(ModelDocumentViewModel document, ModelSequence sequence) : ModelEditorViewModel(document)
{
    public static IReadOnlyList<string> Types { get; } = ["TINYINT", "SMALLINT", "INT", "BIGINT", "DECIMAL(38, 0)", "NUMERIC(38, 0)"];

    public string Name { get => sequence.Name; set => Set(sequence.Name, value.Trim(), v => sequence.Name = v, Loc.Instance["Explorer.Rename"]); }

    public string Type { get => sequence.Type; set => Set(sequence.Type, value.Trim().Length == 0 ? "BIGINT" : value.Trim(), v => sequence.Type = v, Loc.Instance["Properties.DataType"]); }

    public string Start { get => sequence.Start ?? string.Empty; set => Set(sequence.Start, Blank(value), v => sequence.Start = v, Loc.Instance["Design.Field.start"]); }

    public string Increment { get => sequence.Increment ?? string.Empty; set => Set(sequence.Increment, Blank(value), v => sequence.Increment = v, Loc.Instance["Design.Field.increment"]); }

    public string Minimum { get => sequence.Minimum ?? string.Empty; set => Set(sequence.Minimum, Blank(value), v => sequence.Minimum = v, Loc.Instance["Design.Field.minValue"]); }

    public string Maximum { get => sequence.Maximum ?? string.Empty; set => Set(sequence.Maximum, Blank(value), v => sequence.Maximum = v, Loc.Instance["Design.Field.maxValue"]); }

    public bool Cycle { get => sequence.Cycle; set => Set(sequence.Cycle, value, v => sequence.Cycle = v, Loc.Instance["Design.Field.cycle"]); }

    /// <summary>How many values the server keeps in memory: empty for its default, 0 for none.</summary>
    public string Cache { get => sequence.Cache ?? string.Empty; set => Set(sequence.Cache, Blank(value), v => sequence.Cache = v, Loc.Instance["Design.Field.cache"]); }

    public string Comment { get => sequence.Comment ?? string.Empty; set => Set(sequence.Comment, Blank(value), v => sequence.Comment = v, Loc.Instance["Design.Field.comment"]); }
}

/// <summary>A synonym: its name, the object it stands for and its comment.</summary>
public sealed class SynonymEditorViewModel(ModelDocumentViewModel document, ModelSynonym synonym) : ModelEditorViewModel(document)
{
    public string Name { get => synonym.Name; set => Set(synonym.Name, value.Trim(), v => synonym.Name = v, Loc.Instance["Explorer.Rename"]); }

    /// <summary>The object: [server.][database.][schema.]name.</summary>
    public string Target { get => synonym.Target; set => Set(synonym.Target, value.Trim(), v => synonym.Target = v, Loc.Instance["Design.Field.synonymFor"]); }

    public string Comment { get => synonym.Comment ?? string.Empty; set => Set(synonym.Comment, Blank(value), v => synonym.Comment = v, Loc.Instance["Design.Field.comment"]); }
}

/// <summary>A view: its name, algorithm, security, check option (MySQL), schema binding (SQL Server) and query.</summary>
public sealed class ViewEditorViewModel(ModelDocumentViewModel document, ModelView view) : ModelEditorViewModel(document)
{
    /// <summary>The engine has view algorithms and SQL SECURITY (MySQL, MariaDB).</summary>
    public bool HasAlgorithms => Document.Sql.Features.HasFlag(ModelFeatures.ViewAlgorithms);

    /// <summary>The engine binds views to their tables' schema (SQL Server).</summary>
    public bool HasSchemaBinding => Document.Sql.Features.HasFlag(ModelFeatures.SchemaBinding);

    public bool SchemaBinding { get => view.SchemaBinding; set => Set(view.SchemaBinding, value, v => view.SchemaBinding = v, Loc.Instance["Design.Field.schemaBinding"]); }

    private static readonly string[] AllCheckOptions = ["NONE", "CASCADED", "LOCAL"];

    private static readonly string[] PlainCheckOptions = ["NONE", "CASCADED"];

    /// <summary>The check options the engine has: CASCADED and LOCAL on MySQL, plain CHECK OPTION on SQL Server.</summary>
    public IReadOnlyList<string> CheckOptions => HasAlgorithms ? AllCheckOptions : PlainCheckOptions;

    public static IReadOnlyList<string> Algorithms { get; } = ["UNDEFINED", "MERGE", "TEMPTABLE"];

    public static IReadOnlyList<string> Securities { get; } = ["DEFINER", "INVOKER"];

    public string Name
    {
        get => view.Name;
        set => Set(view.Name, value.Trim(), v => view.Name = v, Loc.Instance["Explorer.Rename"]);
    }

    public string Algorithm
    {
        get => view.Algorithm ?? "UNDEFINED";
        set => Set(view.Algorithm, value == "UNDEFINED" ? null : value, v => view.Algorithm = v, Loc.Instance["Design.Field.algorithm"]);
    }

    public string Security
    {
        get => view.Security ?? "DEFINER";
        set => Set(view.Security, value == "DEFINER" ? null : value, v => view.Security = v, Loc.Instance["Design.Field.security"]);
    }

    public string CheckOption
    {
        get => view.CheckOption ?? "NONE";
        set => Set(view.CheckOption, value == "NONE" ? null : value, v => view.CheckOption = v, Loc.Instance["Design.Field.checkOption"]);
    }

    public string Definition
    {
        get => view.Definition;
        set => Set(view.Definition, value, v => view.Definition = v, Loc.Instance["Design.Field.query"]);
    }
}

/// <summary>A stored procedure or function, written as its CREATE statement.</summary>
public sealed class RoutineEditorViewModel(ModelDocumentViewModel document, ModelRoutine routine) : ModelEditorViewModel(document)
{
    public IReadOnlyList<Choice<string>> Kinds { get; } = [new("procedure", Loc.Instance["Design.Kind.procedure"]), new("function", Loc.Instance["Design.Kind.function"])];

    public string Name
    {
        get => routine.Name;
        set => Set(routine.Name, value.Trim(), v => routine.Name = v, Loc.Instance["Explorer.Rename"]);
    }

    public string Kind
    {
        get => routine.Kind;
        set => Set(routine.Kind, value, v => routine.Kind = v, Loc.Instance["Properties.Kind"]);
    }

    public string Definition
    {
        get => routine.Definition;
        set => Set(routine.Definition, value, v => routine.Definition = v, Loc.Instance["Design.Field.body"]);
    }
}

/// <summary>A choice of a routine for a routine group.</summary>
public sealed partial class RoutineChoice(string name, bool chosen, Action<string, bool> toggled) : ObservableObject
{
    public string Name => name;

    public bool IsChosen
    {
        get => chosen;
        set
        {
            if (SetProperty(ref chosen, value))
            {
                toggled(name, value);
            }
        }
    }
}

/// <summary>A routine group: which of its schema's routines it shows on diagrams.</summary>
public sealed class RoutineGroupEditorViewModel : ModelEditorViewModel
{
    private readonly ModelRoutineGroup _group;

    public RoutineGroupEditorViewModel(ModelDocumentViewModel document, ModelRoutineGroup group, ModelSchema schema)
        : base(document)
    {
        _group = group;
        Routines = [.. schema.Routines.Select(r => new RoutineChoice(r.Name, group.Routines.Contains(r.Name, StringComparer.OrdinalIgnoreCase), Toggle))];
    }

    public IReadOnlyList<RoutineChoice> Routines { get; }

    public bool HasNoRoutines => Routines.Count == 0;

    public string Name
    {
        get => _group.Name;
        set => Set(_group.Name, value.Trim(), v => _group.Name = v, Loc.Instance["Explorer.Rename"]);
    }

    private void Toggle(string name, bool chosen) => Document.Change(Loc.Instance["Model.GroupRoutines"], () =>
    {
        _group.Routines.RemoveAll(r => r.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (chosen)
        {
            _group.Routines.Add(name);
        }
    });
}

/// <summary>A privilege row of an account: what on which schema and object, and whether it may grant it.</summary>
public sealed partial class PrivilegeRow(ModelPrivilege privilege, Action<string, Action> change) : ObservableObject
{
    public ModelPrivilege Privilege => privilege;

    public string Schema
    {
        get => privilege.Schema;
        set => Set(privilege.Schema, value.Trim().Length == 0 ? "*" : value.Trim(), v => privilege.Schema = v);
    }

    public string Object
    {
        get => privilege.Object;
        set => Set(privilege.Object, value.Trim().Length == 0 ? "*" : value.Trim(), v => privilege.Object = v);
    }

    /// <summary>The privileges as a comma-separated list (SELECT, INSERT…).</summary>
    public string Privileges
    {
        get => string.Join(", ", privilege.Privileges);
        set => Set(Privileges, value, v => privilege.Privileges = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.ToUpperInvariant())]);
    }

    public bool GrantOption
    {
        get => privilege.GrantOption;
        set => Set(privilege.GrantOption, value, v => privilege.GrantOption = v);
    }

    public string Summary => $"{string.Join(", ", privilege.Privileges)} ON {privilege.Schema}.{privilege.Object}";

    private void Set<T>(T current, T value, Action<T> apply)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            change(Loc.Instance["Model.Privileges"], () => apply(value));
            OnPropertyChanged(string.Empty);
        }
    }
}

/// <summary>A user or role of the model with its roles and privileges.</summary>
public sealed partial class AccountEditorViewModel : ModelEditorViewModel
{
    private readonly ModelUser _user;

    public AccountEditorViewModel(ModelDocumentViewModel document, ModelUser user)
        : base(document)
    {
        _user = user;
        Privileges = [.. user.Privileges.Select(p => new PrivilegeRow(p, Change))];
    }

    private void Change(string label, Action edit) => Document.Change(label, edit);

    public bool IsRole => _user.IsRole;

    public bool IsUser => !_user.IsRole;

    public string Name
    {
        get => _user.Name;
        set => Set(_user.Name, value.Trim(), v => _user.Name = v, Loc.Instance["Explorer.Rename"]);
    }

    public string Host
    {
        get => _user.Host;
        set => Set(_user.Host, value.Trim().Length == 0 ? "%" : value.Trim(), v => _user.Host = v, Loc.Instance["DataSource.Host"]);
    }

    /// <summary>The roles granted, comma-separated.</summary>
    public string Roles
    {
        get => string.Join(", ", _user.Roles);
        set => Set(Roles, value, v => _user.Roles = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], Loc.Instance["Explorer.Roles"]);
    }

    public ObservableCollection<PrivilegeRow> Privileges { get; }

    [ObservableProperty]
    public partial PrivilegeRow? SelectedPrivilege { get; set; }

    [RelayCommand]
    public void AddPrivilege()
    {
        var privilege = new ModelPrivilege { Privileges = ["SELECT"] };
        Document.Change(Loc.Instance["Model.Privileges"], () => _user.Privileges.Add(privilege));
        var row = new PrivilegeRow(privilege, Change);
        Privileges.Add(row);
        SelectedPrivilege = row;
    }

    [RelayCommand]
    public void RemovePrivilege()
    {
        if (SelectedPrivilege is { } row)
        {
            Document.Change(Loc.Instance["Model.Privileges"], () => _user.Privileges.Remove(row.Privilege));
            Privileges.Remove(row);
        }
    }
}

/// <summary>A user-defined data type: distinct, structured, collection or logical.</summary>
public sealed class DataTypeEditorViewModel(ModelDocumentViewModel document, ModelDataType type) : ModelEditorViewModel(document)
{
    public IReadOnlyList<Choice<string>> Kinds { get; } = [.. Enum.GetNames<DataTypeKind>().Select(n => new Choice<string>(n, Loc.Instance["Model.TypeKind." + n]))];

    public string Name
    {
        get => type.Name;
        set => Set(type.Name, value.Trim(), v => type.Name = v, Loc.Instance["Explorer.Rename"]);
    }

    public string Kind
    {
        get => type.Kind.ToString();
        set => Set(type.Kind, Enum.Parse<DataTypeKind>(value), v => type.Kind = v, Loc.Instance["Properties.Kind"]);
    }

    public string BaseType
    {
        get => type.BaseType;
        set => Set(type.BaseType, value.Trim(), v => type.BaseType = v, Loc.Instance["Properties.DataType"]);
    }

    /// <summary>The fields of a structured type, one "name TYPE" per line.</summary>
    public string Fields
    {
        get => string.Join('\n', type.Fields.Select(f => $"{f.Name} {f.Type}"));
        set => Set(Fields, value, v => type.Fields =
        [
            .. v.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(' ', 2, StringSplitOptions.TrimEntries))
                .Select(parts => new ModelTypeField { Name = parts[0], Type = parts.Length > 1 ? parts[1] : "INT" }),
        ], Loc.Instance["Model.Fields"]);
    }

    public string Comment
    {
        get => type.Comment ?? string.Empty;
        set => Set(type.Comment, Blank(value), v => type.Comment = v, Loc.Instance["Design.Field.comment"]);
    }
}

/// <summary>A model script or note: a name and its text; scripts open in an editor tab too.</summary>
public sealed partial class TextItemEditorViewModel(ModelDocumentViewModel document, string name, string text, Action<string, string> apply, bool isScript)
    : ModelEditorViewModel(document)
{
    private string _name = name;
    private string _text = text;

    public bool IsScript => isScript;

    public string Name
    {
        get => _name;
        set => Set(_name, value.Trim(), v =>
        {
            _name = v;
            apply(_name, _text);
        }, Loc.Instance["Explorer.Rename"]);
    }

    public string Text
    {
        get => _text;
        set => Set(_text, value, v =>
        {
            _text = v;
            apply(_name, _text);
        }, Loc.Instance[isScript ? "Model.Scripts" : "DataSource.Notes"]);
    }

    /// <summary>Opens the script in a SQL editor tab.</summary>
    [RelayCommand]
    public void OpenInEditor() => Document.OpenScript(_text);
}

/// <summary>
/// The model's options: names and types of new objects, what diagrams show, relationship lines, colours and fonts,
/// the grid, and the server version generated SQL targets.
/// </summary>
public sealed class ModelOptionsViewModel(ModelDocumentViewModel document) : ObservableObject
{
    private ModelOptions O => document.Model.Options;

    public void Reload() => OnPropertyChanged(string.Empty);

    private void Set<T>(T current, T value, Action<ModelOptions, T> apply)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            document.Change(Loc.Instance["Model.Options"], () => apply(O, value));
        }
    }

    public IReadOnlyList<string> TargetVersions => document.Sql.TargetVersions;

    public string TargetVersion { get => O.TargetVersion; set => Set(O.TargetVersion, value, (o, v) => o.TargetVersion = v); }

    public string PrimaryKeyColumn { get => O.PrimaryKeyColumn; set => Set(O.PrimaryKeyColumn, value, (o, v) => o.PrimaryKeyColumn = v); }

    public string PrimaryKeyType { get => O.PrimaryKeyType; set => Set(O.PrimaryKeyType, value, (o, v) => o.PrimaryKeyType = v); }

    public string ColumnName { get => O.ColumnName; set => Set(O.ColumnName, value, (o, v) => o.ColumnName = v); }

    public string ColumnType { get => O.ColumnType; set => Set(O.ColumnType, value, (o, v) => o.ColumnType = v); }

    public string ForeignKeyName { get => O.ForeignKeyName; set => Set(O.ForeignKeyName, value, (o, v) => o.ForeignKeyName = v); }

    public string ForeignKeyColumn { get => O.ForeignKeyColumn; set => Set(O.ForeignKeyColumn, value, (o, v) => o.ForeignKeyColumn = v); }

    public string AssociativeTable { get => O.AssociativeTable; set => Set(O.AssociativeTable, value, (o, v) => o.AssociativeTable = v); }

    public string IndexName { get => O.IndexName; set => Set(O.IndexName, value, (o, v) => o.IndexName = v); }

    /// <summary>The engine the model targets (SQL Server / Azure SQL, MySQL / MariaDB…).</summary>
    public string EngineName => document.Sql.EngineName;

    private (IModelSql Sql, IReadOnlyList<string> Rules)? _rules;

    /// <summary>The referential actions of the model's engine (read once per engine, so the drop-downs keep their choice).</summary>
    public IReadOnlyList<string> Rules => (_rules is { } known && known.Sql == document.Sql ? known : (_rules = (document.Sql, document.Sql.ReferentialActions)).Value).Rules;

    public string ForeignKeyOnDelete { get => O.ForeignKeyOnDelete; set => Set(O.ForeignKeyOnDelete, value, (o, v) => o.ForeignKeyOnDelete = v); }

    public string ForeignKeyOnUpdate { get => O.ForeignKeyOnUpdate; set => Set(O.ForeignKeyOnUpdate, value, (o, v) => o.ForeignKeyOnUpdate = v); }

    public bool ShowColumnTypes { get => O.ShowColumnTypes; set => Set(O.ShowColumnTypes, value, (o, v) => o.ShowColumnTypes = v); }

    public bool ShowColumnFlags { get => O.ShowColumnFlags; set => Set(O.ShowColumnFlags, value, (o, v) => o.ShowColumnFlags = v); }

    public bool ShowSchemaNames { get => O.ShowSchemaNames; set => Set(O.ShowSchemaNames, value, (o, v) => o.ShowSchemaNames = v); }

    public decimal MaxColumns { get => O.MaxColumns; set => Set(O.MaxColumns, (int)value, (o, v) => o.MaxColumns = v); }

    public decimal MaxEnumLength { get => O.MaxEnumLength; set => Set(O.MaxEnumLength, (int)value, (o, v) => o.MaxEnumLength = v); }

    public bool ShowCaptions { get => O.ShowCaptions; set => Set(O.ShowCaptions, value, (o, v) => o.ShowCaptions = v); }

    public bool ShowLineCrossings { get => O.ShowLineCrossings; set => Set(O.ShowLineCrossings, value, (o, v) => o.ShowLineCrossings = v); }

    /// <summary>Colour presets offered beside the colour boxes.</summary>
    public static IReadOnlyList<string> Presets { get; } = ["#4F8FC0", "#D9A441", "#5FA86F", "#E8ECF5", "#FFF6BF", "#B5654D", "#7B6BB0", "#6E7781"];

    public string TableColor { get => O.TableColor; set => Set(O.TableColor, Colour(value, O.TableColor), (o, v) => o.TableColor = v); }

    public string ViewColor { get => O.ViewColor; set => Set(O.ViewColor, Colour(value, O.ViewColor), (o, v) => o.ViewColor = v); }

    public string RoutineGroupColor { get => O.RoutineGroupColor; set => Set(O.RoutineGroupColor, Colour(value, O.RoutineGroupColor), (o, v) => o.RoutineGroupColor = v); }

    public string LayerColor { get => O.LayerColor; set => Set(O.LayerColor, Colour(value, O.LayerColor), (o, v) => o.LayerColor = v); }

    public string NoteColor { get => O.NoteColor; set => Set(O.NoteColor, Colour(value, O.NoteColor), (o, v) => o.NoteColor = v); }

    public static IReadOnlyList<string> Fonts { get; } = ["Inter", "Sans", "Serif", "Monospace"];

    public string FontFamily { get => O.FontFamily; set => Set(O.FontFamily, value, (o, v) => o.FontFamily = v); }

    public decimal FontSize { get => (decimal)O.FontSize; set => Set(O.FontSize, (double)value, (o, v) => o.FontSize = v); }

    public bool ShowGrid { get => O.ShowGrid; set => Set(O.ShowGrid, value, (o, v) => o.ShowGrid = v); }

    public bool SnapToGrid { get => O.SnapToGrid; set => Set(O.SnapToGrid, value, (o, v) => o.SnapToGrid = v); }

    public decimal GridSize { get => (decimal)O.GridSize; set => Set(O.GridSize, (double)value, (o, v) => o.GridSize = v); }

    /// <summary>A colour as typed (#RGB or #RRGGBB), or the current one when the text is no colour.</summary>
    public static string Colour(string? value, string current) =>
        value?.Trim() is { } text && System.Text.RegularExpressions.Regex.IsMatch(text, "^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1))
            ? text.ToUpperInvariant()
            : current;
}
