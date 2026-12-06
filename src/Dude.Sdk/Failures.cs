using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace Dude.Sdk;

/// <summary>Helpers for exceptions.</summary>
public static class Failures
{
    /// <summary>
    /// Throws <paramref name="exception"/> again with its stack trace, as <c>throw;</c> does; write
    /// <c>throw e.Rethrow();</c>. For catch blocks that await (closing tunnels, sessions, files) before rethrowing: the
    /// compiler turns a <c>throw;</c> there into code with a branch that no exception can take, which coverage counts as
    /// untested.
    /// </summary>
    /// <returns>Never returns: the type lets callers write <c>throw</c> before it, so the compiler knows the block ends.</returns>
    [DoesNotReturn]
    [ExcludeFromCodeCoverage(Justification = "ExceptionDispatchInfo.Throw always throws: the return after it only satisfies the compiler and cannot run.")]
    public static Exception Rethrow(this Exception exception)
    {
        ExceptionDispatchInfo.Throw(exception);
        return exception;
    }
}
