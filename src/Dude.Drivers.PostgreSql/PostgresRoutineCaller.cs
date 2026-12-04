using System.Text.RegularExpressions;
using Dude.Sdk.Metadata;
using Dude.Sdk.Routines;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// Runs PostgreSQL functions (SELECT * FROM f(…)) and procedures (CALL p(…)) with argument values: numbers and booleans
/// as they are, other values as typed literals ('…'::type), skipped defaults by leaving them out or by naming the
/// arguments after them.
/// </summary>
public sealed partial class PostgresRoutineCaller : IRoutineCaller
{
    public static PostgresRoutineCaller Instance { get; } = new();

    /// <summary>Type names made of several words, which a parameter list does not separate from a parameter name.</summary>
    private static readonly string[] MultiWordTypes =
        ["character varying", "double precision", "timestamp with", "timestamp without", "time with", "time without", "bit varying", "national character"];

    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "smallint", "integer", "int", "int2", "int4", "int8", "bigint", "numeric", "decimal", "real", "double precision", "float4", "float8",
    };

    [GeneratedRegex(@"^[+-]?(\d+(\.\d*)?|\.\d+)([eE][+-]?\d+)?$")]
    private static partial Regex Number();

    /// <summary>
    /// The parameters, from the full argument list (with modes and defaults, kept by the inspector as the "arguments"
    /// property) or else from the identity arguments.
    /// </summary>
    public IReadOnlyList<RoutineParameter> Parameters(DbObject routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var text = routine.Properties.GetValueOrDefault("arguments") ?? routine.Routine?.Arguments ?? string.Empty;
        return [.. Split(text, ',').Select(Parse)];
    }

    public string CallSql(DbObject routine, IReadOnlyList<RoutineArgument> arguments)
    {
        ArgumentNullException.ThrowIfNull(routine);
        ArgumentNullException.ThrowIfNull(arguments);
        var procedure = routine.Kind == ObjectKind.Procedure;

        // A function takes its input parameters; a procedure takes every one (NULL stands for an OUT one).
        var slots = new List<(RoutineParameter Parameter, string? Value, bool Skipped)>();
        var next = 0;
        foreach (var parameter in Parameters(routine))
        {
            if (!parameter.IsInput)
            {
                if (procedure)
                {
                    slots.Add((parameter, "NULL", false));
                }

                continue;
            }

            var argument = next < arguments.Count ? arguments[next] : new RoutineArgument(null, UseDefault: true);
            next++;
            slots.Add(argument.UseDefault && parameter.Default is not null ? (parameter, null, true) : (parameter, Literal(parameter, argument), false));
        }

        // Trailing defaults are left out; a default before a given value is skipped by naming what follows, or written out.
        while (slots.Count > 0 && slots[^1].Skipped)
        {
            slots.RemoveAt(slots.Count - 1);
        }

        var firstSkipped = slots.FindIndex(s => s.Skipped);
        var named = firstSkipped >= 0 && slots.Skip(firstSkipped).All(s => s.Skipped || s.Parameter.Name.Length > 0);
        var values = slots.Select((s, i) => s.Skipped
                ? named ? null : s.Parameter.Default
                : named && i > firstSkipped ? $"{PostgresDialect.Instance.QuoteIfNeeded(s.Parameter.Name)} => {s.Value}" : s.Value)
            .Where(v => v is not null);
        var call = $"{PostgresDdl.Name(routine)}({string.Join(", ", values)})";
        return procedure ? $"CALL {call}" : $"SELECT * FROM {call}";
    }

    private static string Literal(RoutineParameter parameter, RoutineArgument argument)
    {
        if (argument.Value is not { } value)
        {
            return "NULL";
        }

        var prefix = parameter.Mode == ParameterMode.Variadic ? "VARIADIC " : string.Empty;
        var baseType = parameter.Type.Split('(')[0].Trim();
        if (NumericTypes.Contains(baseType) && Number().IsMatch(value.Trim()))
        {
            return prefix + value.Trim();
        }

        if (baseType.Equals("boolean", StringComparison.OrdinalIgnoreCase) && value.Trim().ToUpperInvariant() is "TRUE" or "FALSE")
        {
            return prefix + value.Trim().ToUpperInvariant();
        }

        return $"{prefix}{PostgresDialect.Instance.StringLiteral(value)}::{parameter.Type}";
    }

    /// <summary>One parameter of an argument list: [mode] [name] type [DEFAULT expression | = expression].</summary>
    private static RoutineParameter Parse(string part)
    {
        var text = part.Trim();
        string? defaultValue = null;
        var words = Split(text, ' ').ToList();
        var defaultAt = words.FindIndex(w => w.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase) || w == "=");
        if (defaultAt > 0)
        {
            defaultValue = string.Join(' ', words.Skip(defaultAt + 1));
            words = words.Take(defaultAt).ToList();
        }

        var mode = ParameterMode.In;
        if (words.Count > 1 && words[0].ToUpperInvariant() switch
        {
            "IN" => ParameterMode.In,
            "OUT" => ParameterMode.Out,
            "INOUT" => ParameterMode.InOut,
            "VARIADIC" => ParameterMode.Variadic,
            _ => (ParameterMode?)null,
        } is { } given)
        {
            mode = given;
            words.RemoveAt(0);
        }

        var rest = string.Join(' ', words);
        var multiWord = MultiWordTypes.Any(t => rest.StartsWith(t, StringComparison.OrdinalIgnoreCase));
        return words.Count < 2 || multiWord
            ? new RoutineParameter(string.Empty, rest, mode, defaultValue)
            : new RoutineParameter(PostgresDialect.Instance.Unquote(words[0]), string.Join(' ', words.Skip(1)), mode, defaultValue);
    }

    /// <summary>Splits at <paramref name="separator"/> outside quotes and brackets; empty pieces are dropped.</summary>
    private static IEnumerable<string> Split(string text, char separator)
    {
        var depth = 0;
        char? quote = null;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is { } open)
            {
                quote = c == open ? null : quote;
                continue;
            }

            switch (c)
            {
                case '\'' or '"':
                    quote = c;
                    break;
                case '(' or '[':
                    depth++;
                    break;
                case ')' or ']':
                    depth--;
                    break;
                default:
                    if (c == separator && depth == 0)
                    {
                        if (text[start..i].Trim().Length > 0)
                        {
                            yield return text[start..i].Trim();
                        }

                        start = i + 1;
                    }

                    break;
            }
        }

        if (text[start..].Trim().Length > 0)
        {
            yield return text[start..].Trim();
        }
    }

}
