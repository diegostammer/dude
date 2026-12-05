using System.Globalization;
using System.Text;

namespace Dude.Tools.Import;

/// <summary>
/// Reads the rows of a file of INSERT statements (as DUDE's SQL export and dump tools write them): the column list of
/// the first statement names the columns, and every VALUES row becomes a row. Literals keep their kind: NULL, booleans,
/// numbers, text, and binary (X'…', 0x…, '\x…'::bytea); other expressions stay as their SQL text.
/// </summary>
public static class SqlInsertReader
{
    /// <param name="backslashEscapes">Backslashes escape characters inside strings (MySQL's default).</param>
    public static TabularData Read(string text, bool backslashEscapes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reader = new Cursor(text, backslashEscapes);
        List<string>? columns = null;
        var rows = new List<object?[]>();
        while (reader.NextInsert())
        {
            reader.Name(); // the table
            var names = reader.Peek('(') ? reader.Names() : null;
            reader.Expect("VALUES");
            do
            {
                var row = reader.Row();
                columns ??= names ?? [.. Enumerable.Range(1, row.Length).Select(i => "column" + i.ToString(CultureInfo.InvariantCulture))];
                if (row.Length != columns.Count)
                {
                    throw new FormatException($"Row {rows.Count + 1} has {row.Length} values for {columns.Count} columns.");
                }

                rows.Add(row);
            }
            while (reader.Skip(','));
        }

        return columns is null ? throw new FormatException("The file holds no INSERT statements.") : new TabularData(columns, rows);
    }

    private sealed class Cursor(string text, bool backslashEscapes)
    {
        private int _at;

        private char Current => _at < text.Length ? text[_at] : '\0';

        private char Next => _at + 1 < text.Length ? text[_at + 1] : '\0';

        /// <summary>Skips spaces and comments.</summary>
        private void Space()
        {
            while (_at < text.Length)
            {
                if (char.IsWhiteSpace(text[_at]))
                {
                    _at++;
                }
                else if (text[_at] == '#' || Starts("--"))
                {
                    var end = text.IndexOf('\n', _at);
                    _at = end < 0 ? text.Length : end + 1;
                }
                else if (Starts("/*"))
                {
                    var end = text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                    _at = end < 0 ? text.Length : end + 2;
                }
                else
                {
                    return;
                }
            }
        }

        private bool Starts(string word) => string.CompareOrdinal(text, _at, word, 0, word.Length) == 0;

        private bool Word(string word)
        {
            Space();
            if (_at + word.Length <= text.Length && string.Compare(text, _at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (_at + word.Length == text.Length || !IsWordChar(text[_at + word.Length])))
            {
                _at += word.Length;
                return true;
            }

            return false;
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

        /// <summary>Moves to the next INSERT (or REPLACE) INTO; false at the end.</summary>
        public bool NextInsert()
        {
            while (true)
            {
                Space();
                if (_at >= text.Length)
                {
                    return false;
                }

                if (Word("INSERT") || Word("REPLACE"))
                {
                    while (Word("IGNORE") || Word("LOW_PRIORITY") || Word("DELAYED") || Word("HIGH_PRIORITY"))
                    {
                    }

                    Expect("INTO");
                    return true;
                }

                SkipStatement();
            }
        }

        /// <summary>Skips a statement that is no INSERT (SET, LOCK TABLES, CREATE …) up to its semicolon.</summary>
        private void SkipStatement()
        {
            while (_at < text.Length && Current != ';')
            {
                if (Current is '\'' or '"' or '`')
                {
                    Quoted(Current);
                }
                else
                {
                    _at++;
                    Space();
                }
            }

            _at++;
        }

        public void Expect(string word)
        {
            if (!Word(word))
            {
                throw new FormatException($"Expected {word} at character {_at}.");
            }
        }

        public bool Peek(char c)
        {
            Space();
            return Current == c;
        }

        public bool Skip(char c)
        {
            if (Peek(c))
            {
                _at++;
                return true;
            }

            return false;
        }

        /// <summary>A name, maybe qualified (schema.table), quoted or not; returns its last part.</summary>
        public string Name()
        {
            string part;
            do
            {
                Space();
                part = Current switch
                {
                    '`' or '"' => Quoted(Current),
                    '[' => Bracketed(),
                    _ => Bare(),
                };
            }
            while (Skip('.'));

            return part;
        }

        private string Bare()
        {
            var start = _at;
            while (_at < text.Length && IsWordChar(text[_at]))
            {
                _at++;
            }

            return start == _at ? throw new FormatException($"Expected a name at character {_at}.") : text[start.._at];
        }

        private string Bracketed()
        {
            var end = text.IndexOf(']', _at);
            var name = text[(_at + 1)..end];
            _at = end + 1;
            return name;
        }

        public List<string> Names()
        {
            Skip('(');
            var names = new List<string>();
            do
            {
                names.Add(Name());
            }
            while (Skip(','));

            Expect(')');
            return names;
        }

        private void Expect(char c)
        {
            if (!Skip(c))
            {
                throw new FormatException($"Expected '{c}' at character {_at}.");
            }
        }

        public object?[] Row()
        {
            Expect('(');
            var values = new List<object?>();
            do
            {
                values.Add(Value());
            }
            while (Skip(','));

            Expect(')');
            return [.. values];
        }

        private object? Value()
        {
            Space();
            var start = _at;
            if (Word("NULL"))
            {
                return null;
            }

            if (Word("TRUE"))
            {
                return true;
            }

            if (Word("FALSE"))
            {
                return false;
            }

            if (char.ToUpperInvariant(Current) == 'X' && Next == '\'')
            {
                _at++;
                return Convert.FromHexString(Quoted('\''));
            }

            if (Starts("0x") || Starts("0X"))
            {
                _at += 2;
                return Convert.FromHexString(Bare());
            }

            if (char.ToUpperInvariant(Current) is 'N' or 'E' && Next == '\'')
            {
                _at++; // N'…' (national) and E'…' (escaped) strings
            }

            if (Current == '\'')
            {
                var value = Quoted('\'');
                if (Skip(':') && Skip(':'))
                {
                    var type = Bare();
                    if (type.Equals("bytea", StringComparison.OrdinalIgnoreCase) && value.StartsWith("\\x", StringComparison.Ordinal) && IsHex(value[2..]))
                    {
                        return Convert.FromHexString(value[2..]);
                    }
                }

                return value;
            }

            if (Current is '-' or '+' or '.' || char.IsDigit(Current))
            {
                var number = Number();
                if (number is not null && (Peek(',') || Peek(')')))
                {
                    return number;
                }
            }

            // Any other expression (a function call, a cast): its SQL text up to the next comma or closing parenthesis.
            _at = start;
            var depth = 0;
            while (_at < text.Length && !(depth == 0 && Current is ',' or ')'))
            {
                if (Current == '\'')
                {
                    Quoted('\'');
                    continue;
                }

                depth += Current == '(' ? 1 : Current == ')' ? -1 : 0;
                _at++;
            }

            return text[start.._at].Trim();
        }

        /// <summary>Digits, a point, an exponent, and the exponent's sign.</summary>
        private static bool IsNumberChar(char c, char before) => char.IsAsciiDigit(c) || ".eE".Contains(c) || ("+-".Contains(c) && "eE".Contains(before));

        private static bool IsHex(string text) => text.Length % 2 == 0 && text.All(char.IsAsciiHexDigit);

        private object? Number()
        {
            var start = _at;
            if (Current is '-' or '+')
            {
                _at++;
            }

            while (_at < text.Length && IsNumberChar(text[_at], text[_at - 1]))
            {
                _at++;
            }

            var literal = text[start.._at];
            return long.TryParse(literal, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) ? whole
                : decimal.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact
                : double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var approximate) ? approximate
                : null;
        }

        /// <summary>A quoted string or name: doubled quotes, and backslash escapes in strings when the dialect has them.</summary>
        private string Quoted(char quote)
        {
            var value = new StringBuilder();
            _at++;
            while (_at < text.Length)
            {
                var c = text[_at++];
                if (c == quote)
                {
                    if (Current != quote)
                    {
                        return value.ToString();
                    }

                    _at++;
                    value.Append(quote);
                }
                else if (c == '\\' && backslashEscapes && quote == '\'' && _at < text.Length)
                {
                    var next = text[_at++];
                    value.Append(next switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '0' => '\0',
                        'b' => '\b',
                        'Z' => '\u001a',
                        _ => next,
                    });
                }
                else
                {
                    value.Append(c);
                }
            }

            throw new FormatException("A quoted value has no end.");
        }
    }
}
