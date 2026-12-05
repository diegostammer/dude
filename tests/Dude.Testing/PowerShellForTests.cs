namespace Dude.Testing;

/// <summary>
/// PowerShell 7 and PowerShell Editor Services for the tests of the PowerShell editor. They come from the
/// environment variables DUDE_PWSH (the pwsh executable) and DUDE_PSES (the unzipped PSES release); pwsh falls back to
/// the PATH, and both fall back to the .tools folder of the main checkout, where scripts/fetch-powershell.sh puts them.
/// </summary>
public static class PowerShellForTests
{
    /// <summary>The pwsh executable.</summary>
    public static string Pwsh => Find("DUDE_PWSH", Path.Combine("powershell", OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh"), onPath: true);

    /// <summary>The PSES folder (it holds PowerShellEditorServices/Start-EditorServices.ps1).</summary>
    public static string EditorServices => Find("DUDE_PSES", "pses", onPath: false);

    private static string Find(string variable, string underTools, bool onPath)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } set)
        {
            return set;
        }

        var name = Path.GetFileName(underTools);
        var found = onPath
            ? (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists)
            : null;
        if (found is null && MainCheckout() is { } main && Path.Combine(main, ".tools", underTools) is var tools && Path.Exists(tools))
        {
            found = tools;
        }

        return found ?? throw new InvalidOperationException(
            $"The PowerShell editor tests need PowerShell 7 and PowerShell Editor Services: run scripts/fetch-powershell.sh or set {variable}.");
    }

    /// <summary>The main checkout of the repository the tests run from (a worktree's ".git" file names it).</summary>
    private static string? MainCheckout()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var git = Path.Combine(folder.FullName, ".git");
            if (Directory.Exists(git))
            {
                return folder.FullName;
            }

            if (File.Exists(git))
            {
                // "gitdir: <main>/.git/worktrees/<name>"
                var gitdir = File.ReadAllText(git).Trim()["gitdir:".Length..].Trim();
                return Path.GetFullPath(Path.Combine(gitdir, "..", "..", ".."));
            }
        }

        return null;
    }
}
