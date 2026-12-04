namespace Dude.Core.Settings;

/// <summary>How data editors open tables.</summary>
public sealed class DataEditorSettings
{
    /// <summary>Rows read per page (0 reads all).</summary>
    public int PageSize { get; set; } = 500;

    /// <summary>Count every row of a table when it opens (exact totals, slower on large tables).</summary>
    public bool CountOnOpen { get; set; }

    /// <summary>Characters (or bytes) of a long value read with the page; the value panel shows what was read.</summary>
    public int MaxValueLength { get; set; } = 100_000;
}
