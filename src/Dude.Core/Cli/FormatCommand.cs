using Dude.Sdk.Dialects;
using Dude.Sql.Formatting;

namespace Dude.Core.Cli;

/// <summary><c>dude format [--write] files…</c>: formats SQL files with the code style from Settings.</summary>
public static class FormatCommand
{
    /// <summary>Prints each file formatted, or with <paramref name="write"/> rewrites changed files; 1 when a file is missing.</summary>
    public static int Run(IReadOnlyList<string> files, bool write, FormatOptions options, SqlDialect dialect, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var failed = false;
        foreach (var file in files)
        {
            if (!File.Exists(file))
            {
                error.WriteLine($"{file}: not found.");
                failed = true;
                continue;
            }

            var text = File.ReadAllText(file);
            var formatted = SqlFormatter.Format(text, dialect, options);
            if (!write)
            {
                output.WriteLine(formatted);
            }
            else if (formatted != text)
            {
                File.WriteAllText(file, formatted);
                output.WriteLine($"{file}: formatted.");
            }
        }

        return failed ? 1 : 0;
    }
}
