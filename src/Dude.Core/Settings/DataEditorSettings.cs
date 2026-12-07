namespace Dude.Core.Settings;

/// <summary>How data editors open tables.</summary>
public sealed class DataEditorSettings
{
    /// <summary>What the map of spatial values shows under the shapes (the vector map, tile layers).</summary>
    public MapSettings Map { get; set; } = new();

    /// <summary>Rows read per page (0 reads all).</summary>
    public int PageSize { get; set; } = 500;

    /// <summary>Rows the explorer's "Select first rows" reads (SELECT TOP on SQL Server, LIMIT elsewhere).</summary>
    public int SelectTopRows { get; set; } = 1000;

    /// <summary>Rows the explorer's "Edit first rows" opens in the data editor.</summary>
    public int EditTopRows { get; set; } = 200;

    /// <summary>Count every row of a table when it opens (exact totals, slower on large tables).</summary>
    public bool CountOnOpen { get; set; }

    /// <summary>Characters (or bytes) of a long value read with the page; the value panel shows what was read.</summary>
    public int MaxValueLength { get; set; } = 100_000;

    /// <summary>Font of grid cells ("" = the interface font).</summary>
    public string FontFamily { get; set; } = string.Empty;

    /// <summary>Font size of grid cells (0 = the interface size).</summary>
    public double FontSize { get; set; }

    /// <summary>Every other row gets a slightly different background.</summary>
    public bool StripedRows { get; set; }

    /// <summary>Cell text wraps and rows grow to show it all (columns can also wrap one by one).</summary>
    public bool WrapCellText { get; set; }

    /// <summary>Numbers, dates and booleans get their own text colours.</summary>
    public bool ColorByType { get; set; }

    /// <summary>Numbers are aligned to the right of their cells.</summary>
    public bool RightAlignNumbers { get; set; }

    /// <summary>Headers show each column's type (and comment) under its name.</summary>
    public bool ShowColumnTypes { get; set; }

    /// <summary>Cells show hints: array lengths, binary sizes and the referenced row's text beside foreign keys.</summary>
    public bool ShowHints { get; set; }

    /// <summary>A table read as one row opens in the record (transposed) layout.</summary>
    public bool AutoRecordMode { get; set; }

    /// <summary>Typing in a text cell offers the column's other loaded values.</summary>
    public bool SuggestValues { get; set; }

    /// <summary>Where the page buttons sit: in the toolbar or under the grid (left, centre, right).</summary>
    public PagerPlace Pager { get; set; }

    /// <summary>The online map spatial points open in: an address with {lat}, {lon} and {zoom} placeholders ("" = OpenStreetMap).</summary>
    public string MapUrl { get; set; } = string.Empty;

    /// <summary>What double-clicking a cell does.</summary>
    public GridDoubleClick DoubleClick { get; set; }

    /// <summary>The colour of the lines between cells ("#RRGGBB"; empty for the theme's).</summary>
    public string BorderColor { get; set; } = string.Empty;

    /// <summary>Text that parses as JSON opens as JSON in the value panel; off, only json columns do.</summary>
    public bool DetectJsonInText { get; set; } = true;

    /// <summary>Decimal separator of numbers in cells ("" = ".").</summary>
    public string DecimalSeparator { get; set; } = string.Empty;

    /// <summary>Digit group separator of numbers in cells ("" = ",").</summary>
    public string GroupSeparator { get; set; } = string.Empty;

    /// <summary>.NET pattern of dates and timestamps in cells, e.g. "dd/MM/yyyy HH:mm" ("" = the culture's).</summary>
    public string DateFormat { get; set; } = string.Empty;

    /// <summary>.NET pattern of numbers in cells, e.g. "N2" ("" = as read).</summary>
    public string NumberFormat { get; set; } = string.Empty;

    /// <summary>Named data format profiles; choosing one copies its separators and patterns into the settings above.</summary>
    public List<FormatProfile> Profiles { get; set; } = [];

    /// <summary>Makes a profile's separators and patterns the current ones.</summary>
    public void Use(FormatProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        (DecimalSeparator, GroupSeparator, DateFormat, NumberFormat) = (profile.DecimalSeparator, profile.GroupSeparator, profile.DateFormat, profile.NumberFormat);
    }

    /// <summary>Saves the current separators and patterns under a name (replacing a profile of that name).</summary>
    public FormatProfile SaveProfile(string name)
    {
        Profiles.RemoveAll(p => p.Name == name);
        var profile = new FormatProfile { Name = name, DecimalSeparator = DecimalSeparator, GroupSeparator = GroupSeparator, DateFormat = DateFormat, NumberFormat = NumberFormat };
        Profiles.Add(profile);
        return profile;
    }
}

/// <summary>A named set of number separators and date and number patterns for grid cells.</summary>
public sealed class FormatProfile
{
    public string Name { get; set; } = string.Empty;

    public string DecimalSeparator { get; set; } = string.Empty;

    public string GroupSeparator { get; set; } = string.Empty;

    public string DateFormat { get; set; } = string.Empty;

    public string NumberFormat { get; set; } = string.Empty;
}

/// <summary>Where the data editor's page buttons sit.</summary>
public enum PagerPlace
{
    Toolbar,
    BottomLeft,
    BottomCenter,
    BottomRight,
}

/// <summary>What double-clicking a grid cell does.</summary>
public enum GridDoubleClick
{
    /// <summary>Edits the cell in place.</summary>
    Edit,

    /// <summary>Opens the value panel.</summary>
    ValuePanel,

    /// <summary>Copies the cell's value.</summary>
    Copy,

    /// <summary>Selects every cell of the row.</summary>
    SelectRow,
}
