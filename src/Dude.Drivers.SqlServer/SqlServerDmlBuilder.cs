using System.Globalization;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// DML for edited rows: named @p1, @p2 … parameters (SqlClient binds by name), NULL for a binary column as a binary NULL
/// (an untyped NULL goes as nvarchar, which SQL Server does not convert to binary), and TOP (1) on changes to tables
/// without a unique key (a row is then matched by all its values and only one of the matches changes).
/// </summary>
public sealed class SqlServerDmlBuilder() : DmlBuilder(SqlServerDialect.Instance)
{
    protected override QueryParameter CreateParameter(object? value, int index) => new(ParameterMarker(index), value);

    public override GeneratedStatement Build(RowChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var statement = base.Build(change with { Values = [.. change.Values.Select(Typed)] });
        if (change.KeyIsUnique || change.Kind == ChangeKind.Insert)
        {
            return statement;
        }

        var verb = change.Kind == ChangeKind.Update ? "UPDATE " : "DELETE ";
        return statement with { Sql = Top(statement.Sql, verb), Preview = Top(statement.Preview, verb) };
    }

    private static string Top(string sql, string verb) => string.Create(CultureInfo.InvariantCulture, $"{verb}TOP (1) {sql[verb.Length..]}");

    /// <summary>The binary types, whose NULL must be sent typed.</summary>
    internal static bool IsBinary(string? typeName) => typeName?.ToLowerInvariant() is "binary" or "varbinary" or "image" or "timestamp" or "rowversion";

    private static CellAssignment Typed(CellAssignment value) =>
        value is { Value: null, IsDefault: false, Expression: null } && IsBinary(value.TypeName) ? value with { Value = System.Data.SqlTypes.SqlBinary.Null } : value;
}
