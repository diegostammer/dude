using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>Ways the value panel shows a cell.</summary>
public enum ValueView
{
    Text,
    Json,
    Xml,
    Hex,

    /// <summary>Binary as text in a chosen encoding.</summary>
    Encoded,
    Image,

    /// <summary>A number read as a UNIX timestamp.</summary>
    UnixTime,
    Array,

    /// <summary>Text coloured as JSON, XML, HTML or CSS (read-only).</summary>
    Highlighted,

    /// <summary>JSON or PHP-serialized data as an expandable tree of keys and values (read-only).</summary>
    Tree,
}

/// <summary>An item of the array editor.</summary>
public sealed partial class ArrayItem(string? text) : ObservableObject
{
    [ObservableProperty]
    public partial string? Text { get; set; } = text;

    public string Label => Loc.Instance["Value.Item"];
}

/// <summary>A member of a MySQL SET column, ticked when the cell's value holds it; ticking changes the cell.</summary>
public sealed partial class SetMember(ValuePanelViewModel panel, string name, bool isChecked) : ObservableObject
{
    public string Name => name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;

    partial void OnIsCheckedChanged(bool value) => panel.ApplySetMembers();
}

/// <summary>A field of the record view: one column of the current row, editable in place.</summary>
public sealed partial class RecordField(ValuePanelViewModel panel, ColumnInfo column, object? current, bool readOnly) : ObservableObject
{
    public string Name => column.Name;

    public string TypeName => column.TypeName;

    public int Ordinal => column.Ordinal;

    public bool IsReadOnly => readOnly;

    /// <summary>The value as text; typing a new text stages it as an edit of the cell.</summary>
    public string Text
    {
        get => current is null ? string.Empty : CellValues.FullText(current);
        set
        {
            if (value != Text && !(current is null && value.Length == 0))
            {
                panel.SetField(this, value);
            }
        }
    }

    /// <summary>The column is a foreign key with a value: its referenced row can be shown under it.</summary>
    public bool IsReference { get; } = current is not null && panel.IsReference(column.Ordinal);

    /// <summary>The accessible name of the expand button ("Show the row customer_id refers to").</summary>
    public string ExpandLabel => Loc.Instance.Format("Table.RecordExpand", column.Name);

    /// <summary>The referenced row's columns, read when the field is expanded.</summary>
    public ObservableCollection<ReferencedField> Referenced { get; } = [];

    /// <summary>Shows (or hides) the referenced row under the field.</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    partial void OnIsExpandedChanged(bool value) => _ = ExpandAsync(value);

    private async Task ExpandAsync(bool expanded)
    {
        Referenced.Clear();
        if (expanded)
        {
            foreach (var field in await panel.ReferencedRowAsync(column.Ordinal, current).ConfigureAwait(true))
            {
                Referenced.Add(field);
            }
        }
    }
}

/// <summary>A column of the row a foreign-key field refers to, shown read-only under the field.</summary>
public sealed record ReferencedField(string Name, string Text);

/// <summary>
/// The value panel of the data editor: the current cell as text, JSON, XML, hex, text in an encoding, an image, a
/// UNIX time or an array, editable where it makes sense; and the record view of the current row.
/// </summary>
public sealed partial class ValuePanelViewModel(TableEditorViewModel editor) : ObservableObject
{
    private GridRow? _row;
    private int _column = -1;
    private object? _value;
    private bool _masked;

    /// <summary>A cell is shown.</summary>
    public bool HasCell => _row is not null && _column >= 0;

    /// <summary>"name · type · size".</summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = string.Empty;

    public ObservableCollection<ValueView> Views { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedView), nameof(IsTextView), nameof(IsHexView), nameof(IsImageView), nameof(IsUnixView), nameof(IsArrayView), nameof(IsEncodedView), nameof(IsHighlightView), nameof(IsTreeView), nameof(CanFormat), nameof(CanApply))]
    public partial ValueView View { get; set; }

    /// <summary>The view chosen in the "View as" list (the list briefly has no selection while it is refilled).</summary>
    public ValueView? SelectedView
    {
        get => View;
        set
        {
            if (value is { } view)
            {
                View = view;
            }
        }
    }

    public bool IsTextView => View is ValueView.Text or ValueView.Json or ValueView.Xml or ValueView.Encoded;

    public bool IsHighlightView => View == ValueView.Highlighted;

    public bool IsTreeView => View == ValueView.Tree;

    /// <summary>The tree view's root (one node), empty when the value is neither JSON nor PHP-serialized.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TreeNode> Tree { get; private set; } = [];

    /// <summary>Languages the highlighted view offers.</summary>
    public static IReadOnlyList<CodeLanguage> Languages { get; } = Enum.GetValues<CodeLanguage>();

    /// <summary>The language the highlighted view colours the value as.</summary>
    [ObservableProperty]
    public partial CodeLanguage Language { get; set; }

    /// <summary>The value's coloured pieces in the highlighted view.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Token> Tokens { get; private set; } = [];

    partial void OnLanguageChanged(CodeLanguage value) => Tokens = Highlighter.Tokens(_value is null ? string.Empty : CellValues.FullText(_value), value);

    public bool IsEncodedView => View == ValueView.Encoded;

    public bool IsHexView => View == ValueView.Hex;

    public bool IsImageView => View == ValueView.Image;

    public bool IsUnixView => View == ValueView.UnixTime;

    public bool IsArrayView => View == ValueView.Array;

    public bool CanFormat => View is ValueView.Json or ValueView.Xml;

    public bool CanApply => HasCell && !editor.IsMasked(_column) && editor.CanEdit && View is not (ValueView.Image or ValueView.UnixTime) && !editor.Buffer!.IsReadOnly(_column);

    /// <summary>The text being edited (text, JSON, XML, binary decoded in <see cref="Encoding"/>).</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>The hex digits being edited (binary).</summary>
    [ObservableProperty]
    public partial string HexText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string HexDump { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial byte[]? ImageBytes { get; private set; }

    [ObservableProperty]
    public partial string? UnixText { get; private set; }

    public static IReadOnlyList<BinaryEncoding> Encodings { get; } = Enum.GetValues<BinaryEncoding>();

    [ObservableProperty]
    public partial BinaryEncoding Encoding { get; set; }

    /// <summary>A problem with the text (invalid JSON, bad hex), or null.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    public ObservableCollection<ArrayItem> Items { get; } = [];

    public ObservableCollection<RecordField> Fields { get; } = [];

    /// <summary>The members of the current SET column, ticked as the value holds them.</summary>
    public ObservableCollection<SetMember> SetMembers { get; } = [];

    [ObservableProperty]
    public partial bool HasSetMembers { get; private set; }

    private bool _fillingMembers;

    /// <summary>The ticked members, in the column's order and comma-separated as MySQL writes a SET, become the cell's value.</summary>
    internal void ApplySetMembers()
    {
        if (!_fillingMembers && _row is { } row && CanApply)
        {
            editor.SetCell(row, _column, string.Join(',', SetMembers.Where(m => m.IsChecked).Select(m => m.Name)));
        }
    }

    private void RefreshSetMembers(ColumnInfo column, object? value)
    {
        _fillingMembers = true;
        SetMembers.Clear();
        var held = value is string text ? text.Split(',') : [];
        foreach (var member in editor.SetMembersFor(column) ?? [])
        {
            SetMembers.Add(new SetMember(this, member, held.Contains(member, StringComparer.OrdinalIgnoreCase)));
        }

        HasSetMembers = SetMembers.Count > 0;
        _fillingMembers = false;
    }

    /// <summary>Values of the referenced table, when the current column is a foreign key.</summary>
    public ObservableCollection<LookupItem> Lookup { get; } = [];

    [ObservableProperty]
    public partial bool HasLookup { get; private set; }

    /// <summary>Text the referenced values must contain.</summary>
    [ObservableProperty]
    public partial string LookupFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? FileStatus { get; private set; }

    /// <summary>Reloads the referenced values (after a move to another cell or a new filter).</summary>
    public async Task RefreshLookupAsync()
    {
        Lookup.Clear();
        HasLookup = _row is not null && editor.ForeignKeyOf(_column) is not null;
        if (HasLookup)
        {
            foreach (var item in await editor.LookupAsync(_column, LookupFilter).ConfigureAwait(true))
            {
                Lookup.Add(item);
            }
        }
    }

    partial void OnLookupFilterChanged(string value) => _ = RefreshLookupAsync();

    /// <summary>Puts a referenced value into the cell.</summary>
    [RelayCommand]
    public void UseValue(LookupItem? item)
    {
        if (item is not null && _row is { } row && CanApply)
        {
            editor.SetCell(row, _column, item.Value);
        }
    }

    /// <summary>Writes the value to a file (bytes as they are, anything else as UTF-8 text).</summary>
    [RelayCommand]
    public async Task SaveToFileAsync()
    {
        if (_value is null || editor.IsMasked(_column) || editor.PickFile is null
            || await editor.PickFile(new FileChoice(Loc.Instance["Value.SaveFile"], true, editor.Buffer!.Columns[_column].Name + (_value is byte[]? ".bin" : ".txt"), ["*"])).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        await (_value is byte[] bytes ? File.WriteAllBytesAsync(path, bytes) : File.WriteAllTextAsync(path, CellValues.FullText(_value))).ConfigureAwait(true);
        FileStatus = Loc.Instance.Format("Value.SavedTo", path);
    }

    /// <summary>Reads a file into the cell: its bytes for binary columns, its text otherwise.</summary>
    [RelayCommand]
    public async Task LoadFromFileAsync()
    {
        if (_row is not { } row || !CanApply || editor.PickFile is null
            || await editor.PickFile(new FileChoice(Loc.Instance["Value.LoadFile"], false, string.Empty, ["*"])).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
        editor.SetCell(row, _column, IsBinaryType(editor.Buffer!.Columns[_column]) ? bytes : System.Text.Encoding.UTF8.GetString(bytes));
        FileStatus = Loc.Instance.Format("Value.LoadedFrom", path);
    }

    partial void OnViewChanged(ValueView value) => Fill();

    partial void OnEncodingChanged(BinaryEncoding value)
    {
        if (View == ValueView.Encoded)
        {
            Fill(); // the bytes (or nothing, for NULL) in the new encoding
        }
    }

    /// <summary>Follows the editor's current cell and its value (after a selection change, an edit or a reload).</summary>
    public void Refresh()
    {
        var row = editor.Panel is EditorPanel.Value or EditorPanel.Record ? editor.CurrentRow : null;
        var column = editor.CurrentColumn ?? editor.VisibleColumns.FirstOrDefault()?.Ordinal ?? -1;
        if (row is null || editor.Buffer is not { } buffer || !buffer.Rows.Contains(row.Row) || column < 0)
        {
            _row = null;
            _column = -1;
            Header = Loc.Instance["Value.NoCell"];
            Views.Clear();
            SetMembers.Clear();
            HasSetMembers = false;
            Fields.Clear();
            Notify();
            return;
        }

        var value = row.Row.Values[column];
        var moved = row != _row || column != _column;
        var masked = editor.IsMasked(column);
        var changed = moved || !Equals(value, _value) || masked != _masked;
        _masked = masked;
        (_row, _column, _value) = (row, column, value);
        var info = buffer.Columns[column];
        Header = $"{info.Name} · {info.TypeName}" + (value is null ? " · NULL" : value is byte[] b ? " · " + CellValues.Size(b.Length) : value is string s ? " · " + Loc.Instance.Format("Value.Chars", s.Length) : string.Empty);
        if (changed)
        {
            RefreshSetMembers(info, value);
            var kind = CellValues.Detect(value, info.TypeName, editor.Appearance.DetectJsonInText);

            IReadOnlyList<ValueView> views = !Controls.SvgImage.IsSvg(value) ? ViewsFor(kind, info)
                : value is string ? [ValueView.Image, ValueView.Text, ValueView.Xml, ValueView.Highlighted] : [ValueView.Image, ValueView.Hex, ValueView.Encoded];
            Views.Clear();
            foreach (var view in views)
            {
                Views.Add(view);
            }

            var preferred = moved || !Views.Contains(View) ? views[0] == ValueView.Image ? ValueView.Image : Default(kind, info) : View;
            OnPropertyChanged(nameof(SelectedView)); // the list was refilled
            if (preferred == View)
            {
                Fill();
            }
            else
            {
                View = preferred;
            }
        }

        RefreshFields(row, buffer);
        if (moved)
        {
            FileStatus = null;
            _ = RefreshLookupAsync();
        }

        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasCell));
        OnPropertyChanged(nameof(CanApply));
    }

    private static bool IsBinaryType(ColumnInfo column) => column.ClrType == typeof(byte[]);

    private static bool IsArrayType(ColumnInfo column) => column.TypeName.EndsWith("[]", StringComparison.Ordinal);

    private static IReadOnlyList<ValueView> ViewsFor(ValueKind kind, ColumnInfo column) => kind switch
    {
        ValueKind.Image => [ValueView.Image, ValueView.Hex, ValueView.Encoded],
        ValueKind.Binary => [ValueView.Hex, ValueView.Encoded],
        _ when IsBinaryType(column) => [ValueView.Hex, ValueView.Encoded],
        ValueKind.Array => [ValueView.Array, ValueView.Text],
        _ when IsArrayType(column) => [ValueView.Array, ValueView.Text],
        ValueKind.Number when column.ClrType == typeof(long) || column.ClrType == typeof(int) => [ValueView.Text, ValueView.UnixTime],
        ValueKind.Number or ValueKind.Boolean or ValueKind.Temporal => [ValueView.Text],
        _ => [ValueView.Text, ValueView.Json, ValueView.Xml, ValueView.Highlighted, ValueView.Tree],
    };

    private ValueView Default(ValueKind kind, ColumnInfo column) => kind switch
    {
        _ when editor.LanguageOf(column.Ordinal) != CodeLanguage.None && ViewsFor(kind, column).Contains(ValueView.Highlighted) => ValueView.Highlighted,
        ValueKind.Json => ValueView.Json,
        ValueKind.Xml => ValueView.Xml,
        _ => ViewsFor(kind, column)[0], // pictures: the image view comes first
    };

    /// <summary>Fills the editors of the current view from the cell's value.</summary>
    private void Fill()
    {
        Problem = null;
        var value = editor.IsMasked(_column) ? Core.Connections.ColumnMasking.Mask : _value;
        switch (View)
        {
            case ValueView.Json when value is string json && CellValues.CheckJson(json) is { IsValid: true } ok:
                Text = ok.Formatted!;
                break;
            case ValueView.Xml when value is string xml && CellValues.CheckXml(xml) is { IsValid: true } ok:
                Text = ok.Formatted!;
                break;
            case ValueView.Hex:
                var bytes = value as byte[] ?? [];
                HexDump = CellValues.HexDump(bytes);
                HexText = Convert.ToHexString(bytes);
                break;
            case ValueView.Encoded:
                Text = value is byte[] raw ? CellValues.Decode(raw, Encoding) : string.Empty;
                break;
            case ValueView.Image:
                ImageBytes = value as byte[] ?? System.Text.Encoding.UTF8.GetBytes((string)value!); // pictures are bytes or SVG text
                break;
            case ValueView.Tree:
                var data = value is null ? string.Empty : CellValues.FullText(value);
                Tree = (ValueTree.FromJson(data) ?? ValueTree.FromPhp(data)) is { } root ? [root] : [];
                Problem = Tree.Count == 0 ? Loc.Instance["Value.NoTree"] : null;
                break;
            case ValueView.Highlighted:
                var full = value is null ? string.Empty : CellValues.FullText(value);
                var language = editor.LanguageOf(_column) is var chosen and not CodeLanguage.None ? chosen : Highlighter.Detect(full);
                Language = language;
                Tokens = Highlighter.Tokens(full, language);
                break;
            case ValueView.UnixTime:
                UnixText = value is null ? null : CellValues.FromUnixTime(Convert.ToInt64(value, CultureInfo.InvariantCulture)) is { } time
                    ? time.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) + "\n" + time.ToLocalTime().ToString("F", CultureInfo.CurrentCulture)
                    : Loc.Instance["Value.NotATime"];
                break;
            case ValueView.Array:
                Items.Clear();
                var items = CellValues.Items(value)?.Select(i => i is null ? null : CellValues.FullText(i)).ToList()
                    ?? (value is string text ? CellValues.ParseArray(text) : null) ?? [];
                foreach (var item in items)
                {
                    Items.Add(new ArrayItem(item));
                }

                break;
            default:
                Text = value is null ? string.Empty : CellValues.FullText(value);
                break;
        }
    }

    /// <summary>Pretty-prints the JSON or XML being edited, or tells where it is broken.</summary>
    [RelayCommand]
    public void Format()
    {
        var check = View == ValueView.Json ? CellValues.CheckJson(Text) : CellValues.CheckXml(Text);
        if (check.IsValid)
        {
            Text = check.Formatted!;
            Problem = null;
        }
        else
        {
            Problem = Loc.Instance.Format("Value.Invalid", check.Line, check.Column, check.Error);
        }
    }

    /// <summary>Writes the edited value into the cell (a staged edit, like typing in the grid).</summary>
    [RelayCommand]
    public void Apply()
    {
        if (_row is not { } row || !CanApply)
        {
            return;
        }

        object? value;
        switch (View)
        {
            case ValueView.Json or ValueView.Xml:
                var check = View == ValueView.Json ? CellValues.CheckJson(Text) : CellValues.CheckXml(Text);
                if (!check.IsValid)
                {
                    Problem = Loc.Instance.Format("Value.Invalid", check.Line, check.Column, check.Error);
                    return;
                }

                value = Text;
                break;
            case ValueView.Hex:
                if (CellValues.ParseHex(HexText) is not { } bytes)
                {
                    Problem = Loc.Instance["Value.BadHex"];
                    return;
                }

                value = bytes;
                break;
            case ValueView.Encoded:
                value = CellValues.Encode(Text, Encoding);
                break;
            case ValueView.Array:
                value = CellValues.ArrayText(Items.Select(i => i.Text));
                break;
            default:
                value = Text;
                break;
        }

        Problem = null;
        editor.SetCell(row, _column, value);
    }

    [RelayCommand]
    public void SetNull()
    {
        if (_row is { } row && CanApply)
        {
            editor.SetCell(row, _column, null);
        }
    }

    [RelayCommand]
    public void AddItem() => Items.Add(new ArrayItem(string.Empty));

    [RelayCommand]
    public void RemoveItem(ArrayItem? item)
    {
        if (item is not null)
        {
            Items.Remove(item);
        }
    }

    // ---- Record view ---------------------------------------------------------------------------

    private void RefreshFields(GridRow row, EditBuffer buffer)
    {
        Fields.Clear();
        foreach (var column in editor.VisibleColumns)
        {
            var masked = editor.IsMasked(column.Ordinal);
            Fields.Add(new RecordField(this, column, masked ? Core.Connections.ColumnMasking.Mask : row.Row.Values[column.Ordinal], masked || !editor.CanEdit || buffer.IsReadOnly(column.Ordinal)));
        }
    }

    /// <summary>True when the column refers to another table through a one-column foreign key.</summary>
    internal bool IsReference(int ordinal) => editor.ForeignKeyOf(ordinal) is not null;

    /// <summary>The columns of the row a foreign-key value refers to (empty when it is not found).</summary>
    internal Task<IReadOnlyList<ReferencedField>> ReferencedRowAsync(int ordinal, object? value) => editor.ReferencedRowAsync(ordinal, value);

    internal void SetField(RecordField field, string text)
    {
        if (!field.IsReadOnly)
        {
            editor.SetCell(_row!, field.Ordinal, text); // fields exist only while a row is shown
        }
    }
}
