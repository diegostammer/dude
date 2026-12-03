using System.Globalization;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// DML for edited rows: positional $1, $2 markers, and text values sent with the "unknown" type so the server
/// converts them like literals (a typed-in "150" becomes numeric, "happy" an enum label, "(0,1)" a ctid).
/// </summary>
public sealed class PostgresDmlBuilder() : DmlBuilder(PostgresDialect.Instance)
{
    public override string ParameterMarker(int index) => "$" + index.ToString(CultureInfo.InvariantCulture);

    protected override QueryParameter CreateParameter(object? value, int index) =>
        new(null, value, value is string ? "unknown" : null);
}
