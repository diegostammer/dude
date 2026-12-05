namespace Dude.Core.Files;

/// <summary>What to do with a script whose name is already taken in the folder it is exported to.</summary>
public enum ExportClash
{
    /// <summary>Replace the file in the folder.</summary>
    Overwrite,

    /// <summary>Keep both: the exported copy takes a free name with a number ("report (2).sql").</summary>
    KeepBoth,

    /// <summary>Leave the file in the folder and do not export this script.</summary>
    Skip,
}

/// <summary>What an export did: the files written, the scripts skipped and the ones that failed (with the reason).</summary>
public sealed record ExportReport(IReadOnlyList<string> Exported, IReadOnlyList<string> Skipped, IReadOnlyList<(string Script, string Error)> Failed);

/// <summary>Exports scripts (copies of their files) to a folder, asking what to do when a name is already taken there.</summary>
public static class ScriptExport
{
    /// <summary>
    /// Copies <paramref name="scripts"/> into <paramref name="folder"/> (created when missing). A name already in the
    /// folder asks <paramref name="clash"/> (with the name); <paramref name="writer"/> may give a way to write a
    /// script's unsaved text instead of copying its file (null copies the file).
    /// </summary>
    public static async Task<ExportReport> ExportAsync(
        IEnumerable<string> scripts, string folder, Func<string, Task<ExportClash>> clash, Func<string, Action<string>?>? writer = null)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(clash);
        List<string> exported = [];
        List<string> skipped = [];
        List<(string, string)> failed = [];
        folder = Path.GetFullPath(folder);
        foreach (var script in scripts.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal))
        {
            var destination = Path.Combine(folder, Path.GetFileName(script));
            if (File.Exists(destination))
            {
                var answer = await clash(Path.GetFileName(script)).ConfigureAwait(true);
                if (answer == ExportClash.Skip)
                {
                    skipped.Add(script);
                    continue;
                }

                if (answer == ExportClash.KeepBoth)
                {
                    destination = FreeName(destination);
                }
            }

            try
            {
                Directory.CreateDirectory(folder);
                if (destination != script)
                {
                    if (writer?.Invoke(script) is { } write)
                    {
                        write(destination);
                    }
                    else
                    {
                        File.Copy(script, destination, overwrite: true);
                    }
                }

                exported.Add(destination);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((script, e.Message));
            }
        }

        return new ExportReport(exported, skipped, failed);
    }

    /// <summary>The first "name (n).ext" (n from 2) not taken in the file's folder.</summary>
    public static string FreeName(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var number = 2;
        string candidate;
        do
        {
            candidate = Path.Combine(folder, $"{name} ({number++}){extension}");
        }
        while (File.Exists(candidate) || Directory.Exists(candidate));

        return candidate;
    }
}
