using System.Globalization;
using System.Text;
using Dude.Sdk.Servers;

namespace Dude.Sdk.Dialects;

/// <summary>How the engine stores unquoted identifiers.</summary>
public enum IdentifierCase
{
    /// <summary>Folded to lower case (PostgreSQL).</summary>
    Lower,

    /// <summary>Folded to upper case (Oracle, Db2, standard SQL).</summary>
    Upper,

    /// <summary>Kept as written, compared case-insensitively (SQL Server, MySQL on most systems).</summary>
    Preserve,
}

/// <summary>
/// Facts about an engine's SQL that generic code needs: quoting, case folding, literals, comments, statement
/// splitting, and the keyword, type and function lists used for highlighting and completion.
/// </summary>
public class SqlDialect
{
    public required string Name { get; init; }

    public char IdentifierOpenQuote { get; init; } = '"';

    public char IdentifierCloseQuote { get; init; } = '"';

    public IdentifierCase IdentifierCase { get; init; } = IdentifierCase.Upper;

    public string StatementSeparator { get; init; } = ";";

    /// <summary>Block comments may nest (/* /* */ */), as in PostgreSQL.</summary>
    public bool NestedBlockComments { get; init; }

    /// <summary>Dollar-quoted strings ($$ … $$, $tag$ … $tag$), as in PostgreSQL.</summary>
    public bool DollarQuotedStrings { get; init; }

    /// <summary>Backslash escapes inside ordinary string literals (MySQL); PostgreSQL uses E'…' strings for them.</summary>
    public bool BackslashEscapes { get; init; }

    /// <summary>
    /// The type a value is cast to so its text can be searched (a "contains" filter): it must keep the whole value and
    /// every character ("text" on PostgreSQL, "CHAR" on MySQL and MariaDB, "NVARCHAR(MAX)" on SQL Server).
    /// </summary>
    public string TextCastType { get; init; } = "VARCHAR(4000)";

    /// <summary>Prefix letters that make a string accept backslash escapes (PostgreSQL "E").</summary>
    public string EscapeStringPrefixes { get; init; } = string.Empty;

    /// <summary>Line comment starters besides "--" (e.g. "#" in MySQL).</summary>
    public IReadOnlyList<string> ExtraLineComments { get; init; } = [];

    /// <summary>Batch separator on its own line (e.g. "GO" in SQL Server), or null.</summary>
    public string? BatchSeparator { get; init; }

    /// <summary>Statements whose bodies contain the separator (CREATE FUNCTION … BEGIN … END) need block-aware splitting.</summary>
    public bool ProceduralBlocks { get; init; }

    /// <summary>
    /// A pseudo-column that identifies a table row physically (PostgreSQL ctid, Oracle ROWID), used to edit rows of
    /// tables without a unique key; null when the engine has none.
    /// </summary>
    public string? RowIdColumn { get; init; }

    /// <summary>The select-list expression that reads <see cref="RowIdColumn"/> as text (e.g. ctid::text).</summary>
    public string? RowIdSelect { get; init; }

    /// <summary>"…" is a string literal (MySQL without ANSI_QUOTES); otherwise double quotes delimit identifiers.</summary>
    public bool DoubleQuotedStrings { get; init; }

    /// <summary>"--" starts a comment only before whitespace, a control character or the end (MySQL: "1--1" is arithmetic).</summary>
    public bool DashCommentNeedsSpace { get; init; }

    /// <summary>
    /// Executable comments hold code: /*! … */ always, /*!NNNNN … */ from that server version, /*M!NNNNNN … */ on MariaDB
    /// only (MySQL and MariaDB). See <see cref="RunsExecutableComment"/>.
    /// </summary>
    public bool ExecutableComments { get; init; }

    /// <summary>
    /// @name, @'name' and @`name` are user variables and @@[global.|session.]name system variables (MySQL), not bind
    /// parameters.
    /// </summary>
    public bool ServerVariables { get; init; }

    /// <summary>Character set introducers before strings: _utf8mb4'…', _binary X'…' (MySQL).</summary>
    public bool CharsetIntroducers { get; init; }

    /// <summary>":=" is one assignment operator (MySQL).</summary>
    public bool ColonAssignment { get; init; }

    /// <summary>The mysql client's \g (send) and \G (send, show the rows vertically) end a statement wherever they stand.</summary>
    public bool ClientTerminators { get; init; }

    /// <summary>Money constants: a currency symbol before a number ($12.50, £3, €-1.5), as in SQL Server.</summary>
    public bool MoneyLiterals { get; init; }

    /// <summary>
    /// #name and ##name are names (local and global temporary tables), and @, # and $ may follow the first character of
    /// a name, as in SQL Server.
    /// </summary>
    public bool TempTableNames { get; init; }

    /// <summary>
    /// @name is a local variable (declared with DECLARE, or a routine's parameter) and @@name a system function
    /// (@@ROWCOUNT), as in SQL Server; both read as <c>ServerVariable</c> tokens.
    /// </summary>
    public bool LocalVariables { get; init; }

    /// <summary>
    /// sqlcmd scripting: lines starting with ":" are commands (:setvar, :r, :connect, :on error, :out), "!!" lines run
    /// operating system commands, and $(name) is a scripting variable.
    /// </summary>
    public bool SqlCmdCommands { get; init; }

    /// <summary>
    /// Statements need no terminator: a batch holds many statements, told apart by the words that start them (SQL
    /// Server). Batches end at <see cref="BatchSeparator"/>.
    /// </summary>
    public bool OptionalTerminators { get; init; }

    /// <summary>
    /// The <see cref="LimitClause"/> is only valid after an ORDER BY (SQL Server's OFFSET … FETCH): queries without an
    /// order of their own add "ORDER BY (SELECT NULL)" before it.
    /// </summary>
    public bool LimitNeedsOrderBy { get; init; }

    /// <summary>The product of the server the text is written for ("MySQL", "MariaDB"); null when not tied to a server.</summary>
    public string? Product { get; init; }

    /// <summary>That server's version; null when unknown (then every versioned comment counts as code).</summary>
    public Version? ServerVersion { get; init; }

    /// <summary>
    /// Session modes that change how text reads, upper case (MySQL's sql_mode: ANSI_QUOTES, NO_BACKSLASH_ESCAPES,
    /// PIPES_AS_CONCAT, …).
    /// </summary>
    public IReadOnlySet<string> Modes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> Keywords { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keywords that cannot be used as identifiers without quotes.</summary>
    public IReadOnlySet<string> ReservedWords { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> DataTypes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> Functions { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// This dialect for a connected server: its product, version and session modes (e.g. sql_mode) where they change
    /// the language. The default ignores the server.
    /// </summary>
    public virtual SqlDialect ForServer(ServerProfile server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return this;
    }

    /// <summary>
    /// True when the server runs an executable comment rather than skipping it: /*! … */ always; /*!NNNNN … */ when
    /// the server is at least version NNNNN (MMmmpp: 80013 is 8.0.13, 100301 is 10.3.1), where MariaDB skips the
    /// five-digit versions of MySQL 5.7 and later; /*M! … */ only on MariaDB. Unknown servers run them all.
    /// </summary>
    /// <param name="mariaDbOnly">The comment opens with /*M!.</param>
    /// <param name="digits">The version digits after the "!", empty when there are none.</param>
    public bool RunsExecutableComment(bool mariaDbOnly, string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        var mariaDb = string.Equals(Product, "MariaDB", StringComparison.OrdinalIgnoreCase);
        if (mariaDbOnly && Product is not null && !mariaDb)
        {
            return false;
        }

        if (digits.Length == 0 || ServerVersion is null)
        {
            return true;
        }

        var number = int.Parse(digits, CultureInfo.InvariantCulture);
        if (mariaDb && !mariaDbOnly && digits.Length == 5 && number >= 50700)
        {
            return false;
        }

        var wanted = new Version(number / 10000, number / 100 % 100, number % 100);
        var server = new Version(ServerVersion.Major, ServerVersion.Minor, Math.Max(0, ServerVersion.Build));
        return server >= wanted;
    }

    /// <summary>Folds an unquoted identifier the way the server stores it.</summary>
    public string Fold(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        return IdentifierCase switch
        {
            IdentifierCase.Lower => identifier.ToLowerInvariant(),
            IdentifierCase.Upper => identifier.ToUpperInvariant(),
            _ => identifier,
        };
    }

    /// <summary>True when <paramref name="identifier"/> must be quoted to keep its exact spelling.</summary>
    public bool NeedsQuotes(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        if (identifier.Length == 0 || ReservedWords.Contains(identifier))
        {
            return true;
        }

        // SQL Server's temporary tables (#t, ##t) are plain names, which may also hold # and @.
        if (!(char.IsAsciiLetter(identifier[0]) || identifier[0] == '_' || (TempTableNames && identifier[0] == '#')))
        {
            return true;
        }

        foreach (var c in identifier)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '$' || (TempTableNames && c is '#' or '@')))
            {
                return true;
            }
        }

        return IdentifierCase != IdentifierCase.Preserve && Fold(identifier) != identifier;
    }

    /// <summary>Quotes an identifier, doubling embedded quote characters.</summary>
    public string Quote(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        var close = IdentifierCloseQuote.ToString();
        return IdentifierOpenQuote + identifier.Replace(close, close + close, StringComparison.Ordinal) + IdentifierCloseQuote;
    }

    /// <summary>Quotes an identifier only when it needs it.</summary>
    public string QuoteIfNeeded(string identifier) => NeedsQuotes(identifier) ? Quote(identifier) : identifier;

    /// <summary>Joins name parts into a qualified name, quoting each part as needed (null and empty parts are skipped).</summary>
    public string Qualify(params string?[] parts) =>
        string.Join('.', parts.Where(p => !string.IsNullOrEmpty(p)).Select(p => QuoteIfNeeded(p!)));

    /// <summary>Removes identifier quotes and undoubles embedded quotes; folds unquoted names.</summary>
    public string Unquote(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        if (identifier.Length >= 2 && identifier[0] == IdentifierOpenQuote && identifier[^1] == IdentifierCloseQuote)
        {
            var close = IdentifierCloseQuote.ToString();
            return identifier[1..^1].Replace(close + close, close, StringComparison.Ordinal);
        }

        return Fold(identifier);
    }

    /// <summary>A string literal with embedded quotes doubled (and backslashes doubled where they escape).</summary>
    public virtual string StringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var body = value.Replace("'", "''", StringComparison.Ordinal);
        if (BackslashEscapes)
        {
            body = body.Replace("\\", "\\\\", StringComparison.Ordinal);
        }

        return "'" + body + "'";
    }

    /// <summary>A SQL literal for a .NET value: NULL, numbers, booleans, dates, byte arrays and strings.</summary>
    public virtual string Literal(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "TRUE" : "FALSE",
        sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        float f => FloatLiteral(f, f.ToString("R", CultureInfo.InvariantCulture)),
        double d => FloatLiteral(d, d.ToString("R", CultureInfo.InvariantCulture)),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        DateTime dt => StringLiteral(dt.ToString(dt.TimeOfDay == TimeSpan.Zero && dt.Kind == DateTimeKind.Unspecified ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
        DateTimeOffset dto => StringLiteral(dto.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
        DateOnly d => StringLiteral(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        TimeOnly t => StringLiteral(t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
        TimeSpan ts => StringLiteral(ts.ToString("c", CultureInfo.InvariantCulture)),
        Guid g => StringLiteral(g.ToString()),
        byte[] bytes => BinaryLiteral(bytes),
        _ => StringLiteral(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
    };

    /// <summary>A binary literal; the default is the standard X'…' form.</summary>
    public virtual string BinaryLiteral(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return "X'" + Convert.ToHexString(bytes) + "'";
    }

    /// <summary>The positional placeholder of bind parameter <paramref name="index"/> (1-based): $1, $2, … by default.</summary>
    public virtual string ParameterPlaceholder(int index) => "$" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Clause that limits a query to <paramref name="rows"/> rows, appended at the end.</summary>
    public virtual string LimitClause(long rows, long offset = 0) =>
        offset > 0
            ? string.Create(CultureInfo.InvariantCulture, $"OFFSET {offset} ROWS FETCH NEXT {rows} ROWS ONLY")
            : string.Create(CultureInfo.InvariantCulture, $"FETCH FIRST {rows} ROWS ONLY");

    private string FloatLiteral(double value, string text) =>
        double.IsFinite(value) ? text : StringLiteral(double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity");

    /// <summary>Builds a case-insensitive word set from whitespace-separated text.</summary>
    public static IReadOnlySet<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new HashSet<string>(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A comma-separated list of quoted-as-needed identifiers.</summary>
    public string ColumnList(IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var builder = new StringBuilder();
        foreach (var column in columns)
        {
            if (builder.Length > 0)
            {
                builder.Append(", ");
            }

            builder.Append(QuoteIfNeeded(column));
        }

        return builder.ToString();
    }
}
