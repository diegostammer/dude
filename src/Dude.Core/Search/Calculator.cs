using System.Globalization;

namespace Dude.Core.Search;

/// <summary>Small recursive-descent evaluator: + - * / % ^, parentheses, unary minus, decimals.</summary>
public static class Calculator
{
    public static bool TryEvaluate(string expression, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(expression) || !expression.Any(c => "+-*/%^".Contains(c, StringComparison.Ordinal)))
        {
            return false; // a bare number is not a calculation
        }

        try
        {
            var parser = new Parser(expression);
            value = parser.ParseExpression();
            parser.SkipSpaces();
            return parser.AtEnd;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (DivideByZeroException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    public static string Format(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    private sealed class Parser(string text)
    {
        private int _pos;

        public bool AtEnd => _pos >= text.Length;

        public void SkipSpaces()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
            {
                _pos++;
            }
        }

        public decimal ParseExpression()
        {
            var value = ParseTerm();
            while (TryConsume('+', '-') is { } op)
            {
                var right = ParseTerm();
                value = op == '+' ? value + right : value - right;
            }

            return value;
        }

        private decimal ParseTerm()
        {
            var value = ParsePower();
            while (TryConsume('*', '/', '%') is { } op)
            {
                var right = ParsePower();
                value = op switch
                {
                    '*' => value * right,
                    '/' => value / right,
                    _ => value % right,
                };
            }

            return value;
        }

        private decimal ParsePower()
        {
            var value = ParseUnary();
            if (TryConsume('^') is not null)
            {
                var exponent = ParsePower();
                value = (decimal)Math.Pow((double)value, (double)exponent);
            }

            return value;
        }

        private decimal ParseUnary() => TryConsume('-') is not null ? -ParseUnary() : ParsePrimary();

        private decimal ParsePrimary()
        {
            if (TryConsume('(') is not null)
            {
                var value = ParseExpression();
                if (TryConsume(')') is null)
                {
                    throw new FormatException("Missing ')'.");
                }

                return value;
            }

            SkipSpaces();
            var start = _pos;
            while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.'))
            {
                _pos++;
            }

            return decimal.Parse(text.AsSpan(start, _pos - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }

        private char? TryConsume(params char[] options)
        {
            SkipSpaces();
            if (_pos < text.Length && Array.IndexOf(options, text[_pos]) >= 0)
            {
                return text[_pos++];
            }

            return null;
        }
    }
}
