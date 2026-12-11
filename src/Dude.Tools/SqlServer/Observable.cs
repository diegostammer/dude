using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Dude.Tools.SqlServer;

/// <summary>A definition the user edits in place: every change is announced, so editors and lists follow it.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stores a new value and announces it; false when the value did not change.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    /// <summary>Announces a property computed from others.</summary>
    protected void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>T-SQL literals and values read from rows, as the SQL Server tools write and read them.</summary>
public static class TSql
{
    /// <summary>A Unicode string literal (N'…'), or NULL.</summary>
    public static string Literal(string? value) => value is null ? "NULL" : "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A bracketed identifier.</summary>
    public static string Name(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    /// <summary>A value of a row as text (NULL as null).</summary>
    public static string? Text(object? value) => value switch
    {
        null or DBNull => null,
        string s => s,
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>A whole number of a row (NULL as null).</summary>
    public static long? Number(object? value) => value is null or DBNull ? null : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A flag of a row (bit, tinyint or int; NULL as false).</summary>
    public static bool Flag(object? value) => Number(value) is { } n && n != 0;

    /// <summary>A moment of a row (NULL as null).</summary>
    public static DateTime? Time(object? value) => value is DateTime time ? time : null;
}
