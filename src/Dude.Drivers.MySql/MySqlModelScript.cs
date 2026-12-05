using System.Globalization;
using System.Text;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.MySql;

/// <summary>Reads CREATE scripts (dumps, SHOW CREATE output, hand-written DDL) into a model.</summary>
public sealed partial class MySqlModelSql
{
    /// <summary>A token: a word (bare or `quoted`), a 'string', a number or a punctuation mark, with where it starts.</summary>
    internal readonly record struct Token(string Text, char Kind, int Start)
    {
        /// <summary>Word ('w'), quoted name ('q'), string ('s'), number ('n') or punctuation ('p').</summary>
        public bool Is(string word) => Kind == 'w' && Text.Equals(word, StringComparison.OrdinalIgnoreCase);

        public bool IsName => Kind is 'w' or 'q';
    }

    public DataModel ImportScript(string script, string defaultSchema)
    {
        ArgumentNullException.ThrowIfNull(script);
        var model = new DataModel();
        var current = defaultSchema;
        foreach (var statement in Statements(script))
        {
            var tokens = Tokenize(statement);
            if (tokens.Count > 0)
            {
                current = new Reader(model, tokens, statement, current).Read();
            }
        }

        return model;
    }

    /// <summary>The statements of a script, split at the current delimiter (DELIMITER lines change it), versioned comments opened.</summary>
    internal static List<string> Statements(string script)
    {
        var statements = new List<string>();
        var delimiter = ";";
        var text = new StringBuilder();
        var i = 0;
        while (i < script.Length)
        {
            var lineStart = i == 0 || script[i - 1] == '\n';
            if (lineStart && text.ToString().Trim().Length == 0 && script.AsSpan(i).TrimStart(" \t").StartsWith("DELIMITER ", StringComparison.OrdinalIgnoreCase))
            {
                var end = script.IndexOf('\n', i);
                end = end < 0 ? script.Length : end;
                delimiter = script[i..end].Trim()[10..].Trim();
                text.Clear();
                i = end + 1;
                continue;
            }

            var c = script[i];
            if (c is '\'' or '"' or '`')
            {
                var close = i + 1;
                while (close < script.Length && script[close] != c)
                {
                    close += script[close] == '\\' && c != '`' ? 2 : 1;
                }

                close = Math.Min(close, script.Length - 1);
                text.Append(script, i, close - i + 1);
                i = close + 1;
            }
            else if (c == '#' || (c == '-' && i + 2 < script.Length && script[i + 1] == '-' && char.IsWhiteSpace(script[i + 2])))
            {
                var end = script.IndexOf('\n', i);
                i = end < 0 ? script.Length : end;
            }
            else if (c == '/' && i + 1 < script.Length && script[i + 1] == '*')
            {
                if (i + 2 < script.Length && script[i + 2] == '!')
                {
                    // A versioned comment: its text counts (the version number is skipped), its end mark does not.
                    i += 3;
                    while (i < script.Length && char.IsDigit(script[i]))
                    {
                        i++;
                    }

                    var close = script.IndexOf("*/", i, StringComparison.Ordinal);
                    script = close < 0 ? script : script.Remove(close, 2).Insert(close, " ");
                }
                else
                {
                    var close = script.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = close < 0 ? script.Length : close + 2;
                }
            }
            else if (string.CompareOrdinal(script, i, delimiter, 0, delimiter.Length) == 0)
            {
                statements.Add(text.ToString().Trim());
                text.Clear();
                i += delimiter.Length;
            }
            else
            {
                text.Append(c);
                i++;
            }
        }

        statements.Add(text.ToString().Trim());
        return [.. statements.Where(s => s.Length > 0)];
    }

    internal static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c is '\'' or '"' or '`')
            {
                var value = new StringBuilder();
                var j = i + 1;
                while (j < text.Length)
                {
                    if (text[j] == '\\' && c != '`' && j + 1 < text.Length)
                    {
                        value.Append(text[j + 1] switch { 'n' => '\n', 't' => '\t', '0' => '\0', var other => other });
                        j += 2;
                    }
                    else if (text[j] == c && j + 1 < text.Length && text[j + 1] == c)
                    {
                        value.Append(c);
                        j += 2;
                    }
                    else if (text[j] == c)
                    {
                        break;
                    }
                    else
                    {
                        value.Append(text[j++]);
                    }
                }

                tokens.Add(new Token(value.ToString(), c == '`' ? 'q' : 's', i));
                i = j + 1;
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '$' or '@')
            {
                var j = i;
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] is '_' or '$' or '@' || (text[j] == '.' && char.IsDigit(c))))
                {
                    j++;
                }

                tokens.Add(new Token(text[i..j], char.IsDigit(c) ? 'n' : 'w', i));
                i = j;
            }
            else
            {
                tokens.Add(new Token(c.ToString(), 'p', i));
                i++;
            }
        }

        return tokens;
    }

    /// <summary>Reads one statement's tokens into the model; returns the schema in use after it.</summary>
    private sealed class Reader(DataModel model, List<Token> tokens, string text, string schema)
    {
        private int _at;

        private Token Peek(int ahead = 0) => _at + ahead < tokens.Count ? tokens[_at + ahead] : new Token(string.Empty, 'e', text.Length);

        private bool AtEnd => _at >= tokens.Count;

        private Token Next() => tokens[Math.Min(_at++, tokens.Count - 1)];

        private bool Accept(string word)
        {
            if (Peek().Is(word) || (Peek().Kind == 'p' && Peek().Text == word))
            {
                _at++;
                return true;
            }

            return false;
        }

        private bool AcceptAll(params string[] words)
        {
            for (var i = 0; i < words.Length; i++)
            {
                if (!(Peek(i).Is(words[i]) || (Peek(i).Kind == 'p' && Peek(i).Text == words[i])))
                {
                    return false;
                }
            }

            _at += words.Length;
            return true;
        }

        /// <summary>A possibly qualified name: (schema or null, name).</summary>
        private (string? Schema, string Name) QualifiedName()
        {
            var first = Next().Text;
            if (Peek().Text == "." && Peek().Kind == 'p')
            {
                _at++;
                return (first, Next().Text);
            }

            return (null, first);
        }

        /// <summary>The source text of the tokens from <paramref name="from"/> up to (not including) the current one.</summary>
        private string Source(int from) => from >= _at ? string.Empty
            : text[tokens[from].Start..(_at < tokens.Count ? tokens[_at].Start : text.Length)].Trim();

        /// <summary>Skips a balanced ( … ) group and returns its inner source text; the current token is "(".</summary>
        private string Group()
        {
            _at++;
            var start = _at;
            var depth = 1;
            while (!AtEnd)
            {
                var t = Peek();
                if (t.Kind == 'p' && t.Text == "(")
                {
                    depth++;
                }
                else if (t.Kind == 'p' && t.Text == ")" && --depth == 0)
                {
                    var inner = Source(start);
                    _at++;
                    return inner;
                }

                _at++;
            }

            return Source(start);
        }

        private string Literal(Token t) => t.Kind == 's' ? MySqlDialect.Instance.StringLiteral(t.Text) : t.Text;

        private void SkipDefiner()
        {
            if (AcceptAll("DEFINER", "="))
            {
                Next();
                if (Peek().Text == "@" || Peek().Text.StartsWith('@'))
                {
                    if (Next().Text == "@")
                    {
                        Next();
                    }
                }
            }
        }

        private ModelSchema Schema(string? name)
        {
            var wanted = name ?? schema;
            var found = model.Schemas.FirstOrDefault(s => string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
            if (found is null)
            {
                found = new ModelSchema { Name = wanted };
                model.Schemas.Add(found);
            }

            return found;
        }

        public string Read()
        {
            if (Accept("USE"))
            {
                return Next().Text;
            }

            if (Accept("CREATE"))
            {
                Accept("OR");
                Accept("REPLACE");
                Accept("TEMPORARY");
                if (Accept("DATABASE") || Accept("SCHEMA"))
                {
                    CreateSchema();
                }
                else if (Accept("TABLE"))
                {
                    CreateTable();
                }
                else if (Peek().Is("UNIQUE") || Peek().Is("FULLTEXT") || Peek().Is("SPATIAL") || Peek().Is("INDEX"))
                {
                    CreateIndex();
                }
                else if (Accept("USER"))
                {
                    CreateAccounts(false);
                }
                else if (Accept("ROLE"))
                {
                    CreateAccounts(true);
                }
                else
                {
                    CreateCode();
                }
            }
            else if (AcceptAll("ALTER", "TABLE"))
            {
                AlterTable();
            }
            else if (Accept("GRANT"))
            {
                Grant();
            }
            else if (Accept("INSERT"))
            {
                Insert();
            }

            return schema;
        }

        private void CreateSchema()
        {
            AcceptAll("IF", "NOT", "EXISTS");
            var created = Schema(Next().Text);
            while (!AtEnd)
            {
                Accept("DEFAULT");
                if (Accept("CHARSET") || AcceptAll("CHARACTER", "SET"))
                {
                    Accept("=");
                    created.Charset = Next().Text;
                }
                else if (Accept("COLLATE"))
                {
                    Accept("=");
                    created.Collation = Next().Text;
                }
                else if (Accept("COMMENT"))
                {
                    Accept("=");
                    created.Comment = Next().Text;
                }
                else
                {
                    _at++;
                }
            }
        }

        private void CreateTable()
        {
            AcceptAll("IF", "NOT", "EXISTS");
            var (schemaName, name) = QualifiedName();
            var owner = Schema(schemaName);
            var table = new ModelTable { Name = name };
            owner.Tables.RemoveAll(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            owner.Tables.Add(table);
            if (Accept("LIKE") || (Peek().Text == "(" && Peek(1).Is("LIKE") && Accept("(") && Accept("LIKE")))
            {
                var (likeSchema, like) = QualifiedName();
                if (Schema(likeSchema).Table(like) is { } source)
                {
                    var copy = System.Text.Json.JsonSerializer.Deserialize<ModelTable>(System.Text.Json.JsonSerializer.Serialize(source))!;
                    copy.Id = table.Id;
                    copy.Name = name;
                    copy.Triggers.Clear();
                    copy.Inserts.Clear();
                    owner.Tables[^1] = copy;
                }

                return;
            }

            if (Accept("("))
            {
                while (!AtEnd && !Accept(")"))
                {
                    TableElement(table);
                    Accept(",");
                }
            }

            TableOptions(table);
        }

        private void TableElement(ModelTable table)
        {
            string? constraint = null;
            if (Accept("CONSTRAINT"))
            {
                constraint = Peek().IsName && !Peek().Is("PRIMARY") && !Peek().Is("UNIQUE") && !Peek().Is("FOREIGN") && !Peek().Is("CHECK") ? Next().Text : null;
            }

            if (Peek().Is("PRIMARY") || Peek().Is("UNIQUE") || Peek().Is("INDEX") || Peek().Is("KEY") || Peek().Is("FULLTEXT") || Peek().Is("SPATIAL"))
            {
                var index = Index(constraint);
                table.Indexes.Insert(index.Kind == IndexKind.Primary ? 0 : table.Indexes.Count, index);
            }
            else if (Accept("FOREIGN"))
            {
                Accept("KEY");
                var name = Peek().Text == "(" ? constraint : Next().Text;
                var key = new ModelForeignKey { Name = name ?? $"fk_{table.Name}_{table.ForeignKeys.Count + 1}" };
                key.Columns.AddRange(NameList());
                References(key);
                key.Mandatory = key.Columns.All(c => table.Column(c)?.NotNull != false);
                table.ForeignKeys.Add(key);
            }
            else if (Accept("CHECK"))
            {
                var check = new ModelCheck { Name = constraint ?? $"{table.Name}_chk_{table.Checks.Count + 1}", Expression = Group() };
                check.Enforced = !AcceptAll("NOT", "ENFORCED");
                Accept("ENFORCED");
                table.Checks.Add(check);
            }
            else
            {
                Column(table);
            }
        }

        private List<string> NameList()
        {
            var names = new List<string>();
            if (Accept("("))
            {
                while (!AtEnd && !Accept(")"))
                {
                    names.Add(Next().Text);
                    Accept(",");
                }
            }

            return names;
        }

        private void References(ModelForeignKey key)
        {
            if (!Accept("REFERENCES"))
            {
                return;
            }

            var (referencedSchema, referenced) = QualifiedName();
            key.ReferencedSchema = referencedSchema is null || string.Equals(referencedSchema, schema, StringComparison.OrdinalIgnoreCase) ? null : referencedSchema;
            key.ReferencedTable = referenced;
            key.ReferencedColumns.AddRange(NameList());
            while (Peek().Is("ON") || Peek().Is("MATCH"))
            {
                if (Accept("MATCH"))
                {
                    Next();
                    continue;
                }

                Next();
                var delete = Next().Is("DELETE");
                var start = _at;
                if (!Accept("CASCADE") && !Accept("RESTRICT"))
                {
                    if (!AcceptAll("SET", "NULL") && !AcceptAll("SET", "DEFAULT"))
                    {
                        AcceptAll("NO", "ACTION");
                    }
                }

                var rule = Source(start).ToUpperInvariant();
                if (delete)
                {
                    key.OnDelete = rule;
                }
                else
                {
                    key.OnUpdate = rule;
                }
            }
        }

        private ModelIndex Index(string? constraint)
        {
            var index = new ModelIndex();
            if (Accept("PRIMARY"))
            {
                Accept("KEY");
                index.Kind = IndexKind.Primary;
                index.Name = "PRIMARY";
            }
            else
            {
                index.Kind = Accept("UNIQUE") ? IndexKind.Unique : Accept("FULLTEXT") ? IndexKind.FullText : Accept("SPATIAL") ? IndexKind.Spatial : IndexKind.Index;
                if (!Accept("INDEX"))
                {
                    Accept("KEY");
                }

                index.Name = Peek().Text != "(" && !Peek().Is("USING") ? Next().Text : constraint ?? string.Empty;
            }

            IndexOptions(index);
            IndexParts(index);
            if (index.Name.Length == 0)
            {
                index.Name = index.Columns.FirstOrDefault()?.Column ?? "index";
            }

            IndexOptions(index);
            return index;
        }

        private void IndexParts(ModelIndex index)
        {
            if (!Accept("("))
            {
                return;
            }

            while (!AtEnd && !Accept(")"))
            {
                var part = new ModelIndexColumn();
                if (Peek().Text == "(")
                {
                    part.Column = "(" + Group() + ")";
                }
                else
                {
                    part.Column = Next().Text;
                    if (Peek().Text == "(")
                    {
                        part.Length = int.Parse(Group(), CultureInfo.InvariantCulture);
                    }
                }

                part.Descending = Accept("DESC");
                Accept("ASC");
                index.Columns.Add(part);
                Accept(",");
            }
        }

        private void IndexOptions(ModelIndex index)
        {
            while (!AtEnd)
            {
                if (Accept("USING") || Accept("TYPE"))
                {
                    index.Using = Next().Text.ToUpperInvariant();
                }
                else if (Accept("KEY_BLOCK_SIZE"))
                {
                    Accept("=");
                    index.KeyBlockSize = Next().Text;
                }
                else if (AcceptAll("WITH", "PARSER"))
                {
                    index.Parser = Next().Text;
                }
                else if (Accept("COMMENT"))
                {
                    index.Comment = Next().Text;
                }
                else if (Accept("INVISIBLE") || Accept("IGNORED"))
                {
                    index.Visible = false;
                }
                else if (!Accept("VISIBLE") && !AcceptAll("NOT", "IGNORED"))
                {
                    return;
                }
            }
        }

        private void Column(ModelTable table)
        {
            var column = new ModelColumn { Name = Next().Text };
            var typeStart = _at;
            var typeName = Next().Text.ToUpperInvariant();
            if (Peek().Text == "(")
            {
                Group();
            }

            if (typeName is "DOUBLE" && Peek().Is("PRECISION"))
            {
                _at++;
            }

            var type = Source(typeStart);
            var open = type.IndexOf('(', StringComparison.Ordinal);
            column.Type = open < 0 ? type.ToUpperInvariant() : type[..open].Trim().ToUpperInvariant() + type[open..];
            table.Columns.Add(column);
            while (!AtEnd && Peek().Text != "," && Peek().Text != ")")
            {
                if (Accept("UNSIGNED"))
                {
                    column.Unsigned = true;
                }
                else if (Accept("SIGNED"))
                {
                    column.Unsigned = false;
                }
                else if (Accept("ZEROFILL"))
                {
                    column.ZeroFill = true;
                }
                else if (Accept("BINARY"))
                {
                    column.Binary = true;
                }
                else if (Accept("CHARSET") || AcceptAll("CHARACTER", "SET"))
                {
                    column.Charset = Next().Text;
                }
                else if (Accept("COLLATE"))
                {
                    column.Collation = Next().Text;
                }
                else if (AcceptAll("NOT", "NULL"))
                {
                    column.NotNull = true;
                }
                else if (Accept("NULL"))
                {
                    column.NotNull = false;
                }
                else if (Accept("DEFAULT"))
                {
                    column.Default = Expression();
                }
                else if (AcceptAll("ON", "UPDATE"))
                {
                    column.OnUpdate = Expression();
                }
                else if (Accept("AUTO_INCREMENT"))
                {
                    column.AutoIncrement = true;
                }
                else if (Accept("COMMENT"))
                {
                    column.Comment = Next().Text;
                }
                else if (Accept("PRIMARY") || (Peek().Is("KEY") && Accept("KEY")))
                {
                    Accept("KEY");
                    table.Indexes.Insert(0, new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = column.Name }] });
                }
                else if (Accept("UNIQUE"))
                {
                    Accept("KEY");
                    table.Indexes.Add(new ModelIndex { Name = column.Name + "_UNIQUE", Kind = IndexKind.Unique, Columns = [new() { Column = column.Name }] });
                }
                else if (AcceptAll("GENERATED", "ALWAYS") || Peek().Is("AS"))
                {
                    Accept("AS");
                    column.Generated = Group();
                }
                else if (Accept("STORED") || Accept("PERSISTENT"))
                {
                    column.Stored = true;
                }
                else if (Accept("CHECK"))
                {
                    table.Checks.Add(new ModelCheck { Name = $"{table.Name}_chk_{table.Checks.Count + 1}", Expression = Group() });
                }
                else if (Peek().Is("REFERENCES"))
                {
                    References(new ModelForeignKey());
                }
                else if (Peek().Text == "(")
                {
                    Group();
                }
                else
                {
                    _at++; // VIRTUAL, VISIBLE, COLUMN_FORMAT …, SRID n
                }
            }
        }

        /// <summary>A default or ON UPDATE value: a literal, a word with optional (precision), a signed number or a ( group ).</summary>
        private string Expression()
        {
            if (Peek().Text == "(")
            {
                return "(" + Group() + ")";
            }

            if (Peek().Text is "-" or "+" && Peek().Kind == 'p')
            {
                var sign = Next().Text;
                return sign + Next().Text;
            }

            var t = Next();
            if (t.Kind == 'w' && t.Text is "b" or "B" or "x" or "X" or "_binary" or "_utf8mb4" && Peek().Kind == 's')
            {
                return t.Text + Literal(Next());
            }

            var value = Literal(t);
            if (t.Kind == 'w' && Peek().Text == "(")
            {
                value = value.ToUpperInvariant() + "(" + Group() + ")";
            }
            else if (t.Kind == 'w')
            {
                value = value.ToUpperInvariant();
            }

            return value;
        }

        private void TableOptions(ModelTable table)
        {
            while (!AtEnd)
            {
                Accept(",");
                Accept("DEFAULT");
                if (Accept("ENGINE") || Accept("TYPE"))
                {
                    Accept("=");
                    table.Engine = Next().Text;
                }
                else if (Accept("CHARSET") || AcceptAll("CHARACTER", "SET"))
                {
                    Accept("=");
                    table.Charset = Next().Text;
                }
                else if (Accept("COLLATE"))
                {
                    Accept("=");
                    table.Collation = Next().Text;
                }
                else if (Accept("ROW_FORMAT"))
                {
                    Accept("=");
                    table.RowFormat = Next().Text.ToUpperInvariant();
                }
                else if (Accept("AUTO_INCREMENT"))
                {
                    Accept("=");
                    table.AutoIncrement = Next().Text;
                }
                else if (Accept("KEY_BLOCK_SIZE"))
                {
                    Accept("=");
                    table.KeyBlockSize = Next().Text;
                }
                else if (Accept("STATS_PERSISTENT"))
                {
                    Accept("=");
                    table.StatsPersistent = Next().Text;
                }
                else if (Accept("COMMENT"))
                {
                    Accept("=");
                    table.Comment = Next().Text;
                }
                else if (AcceptAll("PARTITION", "BY"))
                {
                    table.Partitioning = Partitioning();
                }
                else
                {
                    _at++;
                }
            }
        }

        private (string Method, string Expression) Method()
        {
            var start = _at;
            Accept("LINEAR");
            Next();
            Accept("COLUMNS");
            if (Peek().Is("ALGORITHM"))
            {
                _at += 3;
            }

            var method = Source(start).ToUpperInvariant();
            return (method, Peek().Text == "(" ? Group() : string.Empty);
        }

        private ModelPartitioning Partitioning()
        {
            var (method, expression) = Method();
            var partitioning = new ModelPartitioning { Method = method, Expression = expression };
            if (Accept("PARTITIONS"))
            {
                partitioning.Count = int.Parse(Next().Text, CultureInfo.InvariantCulture);
            }

            if (AcceptAll("SUBPARTITION", "BY"))
            {
                (partitioning.SubMethod, partitioning.SubExpression) = Method();
                if (Accept("SUBPARTITIONS"))
                {
                    partitioning.SubCount = int.Parse(Next().Text, CultureInfo.InvariantCulture);
                }
            }

            if (Accept("("))
            {
                while (!AtEnd && !Accept(")"))
                {
                    Accept("PARTITION");
                    var partition = new ModelPartition { Name = Next().Text };
                    if (Accept("VALUES"))
                    {
                        var start = _at;
                        if (Accept("IN"))
                        {
                            Group();
                        }
                        else
                        {
                            AcceptAll("LESS", "THAN");
                            if (!Accept("MAXVALUE"))
                            {
                                Group();
                            }
                        }

                        partition.Values = Source(start);
                    }

                    while (!AtEnd && Peek().Text is not "," and not ")")
                    {
                        if (Accept("COMMENT"))
                        {
                            Accept("=");
                            partition.Comment = Next().Text;
                        }
                        else if (Peek().Text == "(")
                        {
                            Group(); // subpartitions: their count is known from the scheme
                        }
                        else
                        {
                            _at++;
                        }
                    }

                    partitioning.Partitions.Add(partition);
                    Accept(",");
                }
            }

            return partitioning;
        }

        private void CreateIndex()
        {
            var index = Index(null);
            Accept("ON");
            var (schemaName, name) = QualifiedName();
            IndexParts(index);
            IndexOptions(index);
            if (Schema(schemaName).Table(name) is { } table)
            {
                table.Indexes.RemoveAll(i => i.Name == index.Name);
                table.Indexes.Add(index);
            }
        }

        private void AlterTable()
        {
            var (schemaName, name) = QualifiedName();
            if (Schema(schemaName).Table(name) is not { } table)
            {
                return;
            }

            while (!AtEnd)
            {
                if (Accept("ADD"))
                {
                    Accept("COLUMN");
                    TableElement(table);
                }
                else
                {
                    _at++;
                }
            }
        }

        /// <summary>'user'@'host' or a bare name; roles without a host get "%".</summary>
        private (string Name, string Host) Account()
        {
            var token = Next();
            if (token.Kind == 'w' && token.Text.IndexOf('@', StringComparison.Ordinal) is var split and > 0)
            {
                return (token.Text[..split], token.Text[(split + 1)..]); // user@host written without quotes
            }

            var name = token.Text;
            var host = "%";
            if (Peek().Text.StartsWith('@'))
            {
                var at = Next();
                host = at.Text.Length > 1 ? at.Text[1..] : Next().Text;
            }

            return (name, host);
        }

        private ModelUser User(string name, string host, bool role)
        {
            var user = model.Users.FirstOrDefault(u => u.Name == name && u.Host == host);
            if (user is null)
            {
                user = new ModelUser { Name = name, Host = host, IsRole = role };
                model.Users.Add(user);
            }

            return user;
        }

        private void CreateAccounts(bool role)
        {
            AcceptAll("IF", "NOT", "EXISTS");
            while (!AtEnd)
            {
                var (name, host) = Account();
                User(name, host, role);
                while (!AtEnd && !Accept(","))
                {
                    _at++; // IDENTIFIED BY …, REQUIRE …, PASSWORD EXPIRE …
                }
            }
        }

        private void Grant()
        {
            var granted = new List<string>();
            var start = _at;
            while (!AtEnd && !Peek().Is("ON") && !Peek().Is("TO"))
            {
                if (Peek().Text == "(")
                {
                    Group();
                }
                else
                {
                    _at++;
                }

                if (Peek().Text == "," || Peek().Is("ON") || Peek().Is("TO"))
                {
                    granted.Add(Source(start));
                    Accept(",");
                    start = _at;
                }
            }

            if (Accept("TO"))
            {
                // GRANT role, … TO account: role membership.
                var (name, host) = Account();
                User(name, host, false).Roles.AddRange(granted.Select(r => r.Trim('\'', '`', '"')));
                return;
            }

            Accept("ON");
            if (!Accept("TABLE") && !Accept("PROCEDURE"))
            {
                Accept("FUNCTION");
            }

            var target = Next().Text;
            var objectName = "*";
            if (Accept("."))
            {
                objectName = Next().Text;
            }

            Accept("TO");
            var (user, host2) = Account();
            User(user, host2, false).Privileges.Add(new ModelPrivilege
            {
                Schema = target,
                Object = objectName,
                Privileges = [.. granted.Select(p => p.ToUpperInvariant())],
                GrantOption = AcceptAll("WITH", "GRANT", "OPTION"),
            });
        }

        private void Insert()
        {
            Accept("IGNORE");
            Accept("INTO");
            var (schemaName, name) = QualifiedName();
            if (Schema(schemaName).Table(name) is not { } table)
            {
                return;
            }

            if (Peek().Text == "(")
            {
                NameList();
            }

            if (!Accept("VALUES") && !Accept("VALUE"))
            {
                return;
            }

            while (Peek().Text == "(")
            {
                _at++;
                var row = new List<string?>();
                while (!AtEnd && !Accept(")"))
                {
                    var start = _at;
                    while (!AtEnd && Peek().Text is not "," and not ")")
                    {
                        if (Peek().Text == "(")
                        {
                            Group();
                        }
                        else
                        {
                            _at++;
                        }
                    }

                    var value = start + 1 == _at && tokens[start].Kind == 's' ? Literal(tokens[start]) : Source(start);
                    row.Add(value.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : value);
                    Accept(",");
                }

                table.Inserts.Add(row);
                Accept(",");
            }
        }

        /// <summary>CREATE [DEFINER = …] [SQL SECURITY …] [ALGORITHM = …] VIEW / PROCEDURE / FUNCTION / TRIGGER / EVENT.</summary>
        private void CreateCode()
        {
            string? algorithm = null, security = null;
            while (!AtEnd)
            {
                if (AcceptAll("ALGORITHM", "="))
                {
                    algorithm = Next().Text.ToUpperInvariant();
                }
                else if (Peek().Is("DEFINER"))
                {
                    SkipDefiner();
                }
                else if (AcceptAll("SQL", "SECURITY"))
                {
                    security = Next().Text.ToUpperInvariant();
                }
                else
                {
                    break;
                }
            }

            var codeStart = _at;
            if (Accept("VIEW"))
            {
                var (schemaName, name) = QualifiedName();
                if (Peek().Text == "(")
                {
                    Group();
                }

                Accept("AS");
                var start = _at;
                var definition = text[(start < tokens.Count ? tokens[start].Start : text.Length)..].Trim();
                string? check = null;
                var withCheck = definition.LastIndexOf("WITH ", StringComparison.OrdinalIgnoreCase);
                if (withCheck >= 0 && definition.EndsWith("CHECK OPTION", StringComparison.OrdinalIgnoreCase))
                {
                    check = definition[(withCheck + 5)..^"CHECK OPTION".Length].Trim().ToUpperInvariant();
                    check = check.Length == 0 ? "CASCADED" : check;
                    definition = definition[..withCheck].Trim();
                }

                var owner = Schema(schemaName);
                owner.Views.RemoveAll(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                owner.Views.Add(new ModelView { Name = name, Definition = definition, Algorithm = algorithm, Security = security, CheckOption = check });
            }
            else if (Accept("PROCEDURE") || Accept("FUNCTION"))
            {
                var kind = tokens[_at - 1].Text.ToLowerInvariant();
                AcceptAll("IF", "NOT", "EXISTS");
                var (schemaName, name) = QualifiedName();
                var owner = Schema(schemaName);
                var definition = "CREATE " + text[tokens[codeStart].Start..].Trim();
                owner.Routines.RemoveAll(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
                owner.Routines.Add(new ModelRoutine { Name = name, Kind = kind, Definition = definition });
            }
            else if (Accept("TRIGGER"))
            {
                AcceptAll("IF", "NOT", "EXISTS");
                var (_, name) = QualifiedName();
                var trigger = new ModelTrigger { Name = name, Timing = Next().Text.ToUpperInvariant(), Event = Next().Text.ToUpperInvariant() };
                Accept("ON");
                var (schemaName, tableName) = QualifiedName();
                AcceptAll("FOR", "EACH", "ROW");
                var orderStart = _at;
                if (Accept("FOLLOWS") || Accept("PRECEDES"))
                {
                    Next();
                    trigger.Order = tokens[orderStart].Text.ToUpperInvariant() + " " + MySqlDialect.Instance.Quote(tokens[orderStart + 1].Text);
                }

                trigger.Body = AtEnd ? string.Empty : text[Peek().Start..].Trim();
                if (Schema(schemaName).Table(tableName) is { } table)
                {
                    table.Triggers.RemoveAll(t => t.Name == name);
                    table.Triggers.Add(trigger);
                }
            }
        }
    }
}
