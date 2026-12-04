using Dude.Sdk.Metadata;

namespace Dude.Sdk.Design;

/// <summary>How a design field is edited.</summary>
public enum DesignFieldType
{
    Text,

    /// <summary>Several lines (a query, a function body, column definitions).</summary>
    Multiline,

    /// <summary>One of <see cref="DesignField.Choices"/>.</summary>
    Choice,

    /// <summary>Yes or no ("true"/"false").</summary>
    Check,
}

/// <summary>
/// One field of a design form. <see cref="Id"/> is stable (the user interface names the field from it); values are text,
/// "true"/"false" for check boxes.
/// </summary>
public sealed record DesignField(string Id, DesignFieldType Type, string Value = "")
{
    /// <summary>The values a <see cref="DesignFieldType.Choice"/> offers (SQL words, shown as they are).</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>The statement cannot be built while this field is empty.</summary>
    public bool Required { get; init; }

    /// <summary>The field is shown only when another field has a value: "fieldId=value" (or "fieldId=a|b").</summary>
    public string? VisibleWhen { get; init; }

    /// <summary>Whether the field applies with these values (see <see cref="VisibleWhen"/>).</summary>
    public bool IsVisible(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (VisibleWhen is null)
        {
            return true;
        }

        var (field, wanted) = (VisibleWhen[..VisibleWhen.IndexOf('=', StringComparison.Ordinal)], VisibleWhen[(VisibleWhen.IndexOf('=', StringComparison.Ordinal) + 1)..]);
        return wanted.Split('|').Contains(values.GetValueOrDefault(field, string.Empty), StringComparer.Ordinal);
    }
}

/// <summary>A form that creates an object of <see cref="Kind"/>, or (when <see cref="Target"/> is set) changes one.</summary>
public sealed record DesignForm(string Kind, IReadOnlyList<DesignField> Fields)
{
    /// <summary>The object being edited, or null for a new one.</summary>
    public DbObject? Target { get; init; }

    /// <summary>Where a new object goes (database, schema or table), or the edited object's parent.</summary>
    public DbObject? Context { get; init; }

    public bool IsEdit => Target is not null;

    /// <summary>The fields' starting values, by id.</summary>
    public Dictionary<string, string> Values() => Fields.ToDictionary(f => f.Id, f => f.Value, StringComparer.Ordinal);
}

/// <summary>A one-step change of an object that needs no form (refresh a materialized view, detach a partition, drop).</summary>
public sealed record DesignAction(string Id, string Sql)
{
    /// <summary>Destroys data or structure: the user confirms first.</summary>
    public bool Destructive { get; init; }
}

/// <summary>
/// A driver's object designer: forms that create and change database objects and the statements they produce. The user
/// interface lays the forms out; the driver owns the SQL.
/// </summary>
public interface IObjectDesigner
{
    /// <summary>Kinds of objects that can be created in <paramref name="context"/> (a database, schema or table; null: the server).</summary>
    IReadOnlyList<string> CreatableIn(DbObject? context);

    /// <summary>The form for a new object of <paramref name="kind"/> in <paramref name="context"/>.</summary>
    DesignForm NewForm(string kind, DbObject? context);

    /// <summary>The form that changes <paramref name="target"/>, or null when it has none.</summary>
    DesignForm? EditForm(DbObject target);

    /// <summary>The statements the form produces with <paramref name="values"/>; empty while a required field is empty.</summary>
    string BuildSql(DesignForm form, IReadOnlyDictionary<string, string> values);

    /// <summary>One-step actions on <paramref name="target"/>.</summary>
    IReadOnlyList<DesignAction> Actions(DbObject target);

    /// <summary>
    /// CREATE statement templates to start from in a console (function, index, trigger, view, …), filled with the names of
    /// <paramref name="context"/> where they fit. Each is a <see cref="DesignAction"/> whose id names the kind.
    /// </summary>
    IReadOnlyList<DesignAction> Templates(DbObject? context);
}
