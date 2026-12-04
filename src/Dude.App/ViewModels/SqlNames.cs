using Dude.Core.Connections;
using Dude.Sdk.Dialects;

namespace Dude.App.ViewModels;

/// <summary>Names in SQL that DUDE writes, quoted and schema-qualified as the data source's settings ask.</summary>
public static class SqlNames
{
    /// <summary>A table (or other schema object) name for <paramref name="source"/>.</summary>
    public static string For(DataSource source, SqlDialect dialect, string? schema, string name)
    {
        ArgumentNullException.ThrowIfNull(source);
        var keep = source.Qualification switch
        {
            SchemaQualification.Never => false,
            SchemaQualification.ExceptDefault => schema is not null && schema != (source.DefaultSchema ?? "public"),
            _ => true,
        };
        return Format(dialect, source.QuoteAllIdentifiers, keep ? schema : null, name);
    }

    /// <summary>A name with an optional schema, each part quoted always or only when needed.</summary>
    public static string Format(SqlDialect dialect, bool quoteAll, string? schema, string name)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        string Part(string part) => quoteAll ? dialect.Quote(part) : dialect.QuoteIfNeeded(part);
        return schema is null ? Part(name) : Part(schema) + "." + Part(name);
    }
}
