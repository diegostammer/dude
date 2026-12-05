using Dude.Sdk.Editing;

namespace Dude.Drivers.MySql;

/// <summary>
/// DML for edited rows: positional ? markers, <c>INSERT … () VALUES ()</c> for a row of defaults, and LIMIT 1 on changes
/// to tables without a unique key (MySQL has no row identifier, so a row is matched by all its values and only the
/// first match changes).
/// </summary>
public sealed class MySqlDmlBuilder() : DmlBuilder(MySqlDialect.Instance)
{
    public override string ParameterMarker(int index) => "?";

    public override GeneratedStatement Build(RowChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Kind == ChangeKind.Insert && change.Values.Count == 0)
        {
            var sql = $"INSERT INTO {change.Table.ToSql(Dialect)} () VALUES ()";
            return new GeneratedStatement(sql, [], sql);
        }

        return base.Build(change);
    }

    protected override string SingleRowSuffix(RowChange change) => " LIMIT 1";
}
