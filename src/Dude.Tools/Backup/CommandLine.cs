using System.Text;

namespace Dude.Tools.Backup;

/// <summary>Quoting and splitting of command lines, the way a POSIX shell or Windows' argument parser reads them.</summary>
public static class CommandLine
{
    private const string PosixSafe = "-_./=:,+@%";

    /// <summary>One argument quoted for a shell: single quotes on POSIX, double quotes on Windows, only when needed.</summary>
    public static string Quote(string argument, bool windows = false)
    {
        ArgumentNullException.ThrowIfNull(argument);
        if (argument.Length > 0 && argument.All(c => char.IsAsciiLetterOrDigit(c) || PosixSafe.Contains(c, StringComparison.Ordinal) || (windows && c == '\\')))
        {
            return argument;
        }

        return windows
            ? "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : "'" + argument.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>Arguments quoted and joined by spaces.</summary>
    public static string Join(IEnumerable<string> arguments, bool windows = false) => string.Join(' ', arguments.Select(a => Quote(a, windows)));

    /// <summary>
    /// Splits a command line into arguments: whitespace separates them; single quotes keep text as it is; double quotes
    /// keep spaces and allow \" and \\; a backslash outside quotes escapes the next character (on POSIX; on Windows
    /// it is a path separator).
    /// </summary>
    public static IReadOnlyList<string> Split(string commandLine, bool windows = false)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var result = new List<string>();
        var current = new StringBuilder();
        var inArgument = false;
        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            switch (c)
            {
                case var space when char.IsWhiteSpace(space):
                    if (inArgument)
                    {
                        result.Add(current.ToString());
                        current.Clear();
                        inArgument = false;
                    }

                    break;
                case '\'':
                    inArgument = true;
                    var close = commandLine.IndexOf('\'', i + 1);
                    if (close < 0)
                    {
                        throw new FormatException("A single quote is not closed.");
                    }

                    current.Append(commandLine, i + 1, close - i - 1);
                    i = close;
                    break;
                case '"':
                    inArgument = true;
                    i++;
                    while (true)
                    {
                        if (i >= commandLine.Length)
                        {
                            throw new FormatException("A double quote is not closed.");
                        }

                        if (commandLine[i] == '"')
                        {
                            break;
                        }

                        if (commandLine[i] == '\\' && i + 1 < commandLine.Length && commandLine[i + 1] is '"' or '\\')
                        {
                            i++;
                        }

                        current.Append(commandLine[i]);
                        i++;
                    }

                    break;
                case '\\' when !windows && i + 1 < commandLine.Length:
                    inArgument = true;
                    current.Append(commandLine[++i]);
                    break;
                default:
                    inArgument = true;
                    current.Append(c);
                    break;
            }
        }

        if (inArgument)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
