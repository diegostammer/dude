using Dude.Sdk.Dialects;

namespace Dude.App.Services;

/// <summary>Standard SQL, for files that are not attached to a data source when the user prefers no particular engine.</summary>
public static class StandardSql
{
    public const string Name = "sql";

    public static SqlDialect Dialect { get; } = new()
    {
        Name = "SQL",
        Keywords = SqlDialect.Words("""
            all alter and any as asc between by case cast check commit constraint create cross current default delete desc distinct drop
            else end except exists false fetch first foreign from full grant group having in inner insert intersect into is join key
            left like limit not null offset on or order outer primary references revoke right rollback select set some table then true
            union unique update using values view when where with
            """),
    };
}
