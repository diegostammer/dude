using Dude.Sdk.Metadata;

namespace Dude.Sdk.Routines;

/// <summary>How a parameter passes its value.</summary>
public enum ParameterMode
{
    In,
    Out,
    InOut,
    Variadic,
}

/// <summary>A parameter of a function or procedure: its name (empty when unnamed), type, mode and default expression.</summary>
public sealed record RoutineParameter(string Name, string Type, ParameterMode Mode = ParameterMode.In, string? Default = null)
{
    /// <summary>The caller gives a value (every mode but OUT).</summary>
    public bool IsInput => Mode != ParameterMode.Out;
}

/// <summary>The value given for an input parameter: text (null for SQL NULL), or the parameter's default.</summary>
public sealed record RoutineArgument(string? Value, bool UseDefault = false);

/// <summary>Builds the statement that runs a function or procedure with argument values.</summary>
public interface IRoutineCaller
{
    /// <summary>Every parameter, in order (OUT ones included).</summary>
    IReadOnlyList<RoutineParameter> Parameters(DbObject routine);

    /// <summary>
    /// The statement (without a final semicolon) that calls <paramref name="routine"/>: one argument per input
    /// parameter, in order; missing ones use their default, or NULL without one.
    /// </summary>
    string CallSql(DbObject routine, IReadOnlyList<RoutineArgument> arguments);
}
