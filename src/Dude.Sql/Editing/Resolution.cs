using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Editing;

/// <summary>How names in a console resolve.</summary>
public enum ResolveMode
{
    /// <summary>Every statement resolves against the console's own schema.</summary>
    Playground,

    /// <summary>SET search_path / SET SCHEMA (USE in MySQL) statements change the schema for the statements after them.</summary>
    Script,
}

public static class Resolution
{
    /// <summary>
    /// The schema the last <c>SET search_path TO a, b</c> (or <c>SET SCHEMA 'a'</c>) before <paramref name="caret"/> makes
    /// current (its first schema), or the database of the last MySQL <c>USE db</c>; null when no statement before the
    /// caret sets one (SQL Server's USE changes the database: completion follows it on its own).
    /// </summary>
    public static string? SchemaAt(string script, int caret, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(script);
        string? schema = null;
        foreach (var statement in ScriptSplitter.Split(script, dialect).Where(s => s.End <= caret))
        {
            var tokens = SqlLexer.Significant(statement.Text, dialect);
            if (tokens.Count >= 2 && tokens[0].Is("use"))
            {
                // MySQL: USE database (its databases are schemas); in SQL Server USE switches the database, not the schema.
                schema = dialect.OptionalTerminators ? schema : dialect.Unquote(tokens[1].Text);
                continue;
            }

            if (tokens.Count < 3 || !tokens[0].Is("set"))
            {
                continue;
            }

            var at = tokens[1].Is("local") || tokens[1].Is("session") ? 2 : 1;
            var value = at + 1 < tokens.Count && (tokens[at + 1].Is("to") || tokens[at + 1].IsSymbol("=")) ? at + 2 : at + 1;
            if (at < tokens.Count && (tokens[at].Is("search_path") || tokens[at].Is("schema")) && value < tokens.Count)
            {
                schema = dialect.Unquote(tokens[value].Text.Trim('\''));
            }
        }

        return schema;
    }
}
