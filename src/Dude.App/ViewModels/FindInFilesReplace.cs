using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;

namespace Dude.App.ViewModels;

/// <summary>Where Find in Files looks: every searched folder, the workspace, or one data source's query files.</summary>
public sealed record FindScope(string Label, IReadOnlyList<string>? Folders)
{
    public override string ToString() => Label;
}

/// <summary>Find in Files: the scope searched, and replacing the matches (one, or all of them) in the files.</summary>
public sealed partial class FindInFilesViewModel
{
    /// <summary>The scopes on offer: all files, the workspace when one is open, then each data source's query files.</summary>
    public IReadOnlyList<FindScope> Scopes => _scopes ??= ScopesNow();

    private IReadOnlyList<FindScope>? _scopes;

    /// <summary>The scope searched; null searches every folder (as "all files").</summary>
    [ObservableProperty] public partial FindScope? SelectedScope { get; set; }

    /// <summary>What matches are replaced with; with regular expressions, $1 and ${name} take groups.</summary>
    [ObservableProperty] public partial string Replacement { get; set; } = string.Empty;

    private IReadOnlyList<FindScope> ScopesNow()
    {
        var scopes = new List<FindScope> { new(Loc.Instance["Files.ScopeAll"], null) };
        if (_files.Services.Workspaces.Current is { } workspace)
        {
            scopes.Add(new FindScope(Loc.Instance.Format("Files.ScopeWorkspace", workspace.Name), [workspace.Directory]));
        }

        scopes.AddRange(_files.Services.DataSources.All.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new FindScope(Loc.Instance.Format("Files.ScopeQueries", s.Name), [_files.QueryFolderOf(s)])));
        return scopes;
    }

    /// <summary>Replaces the matches on the selected match's line, then searches again.</summary>
    [RelayCommand]
    public Task ReplaceAsync() => SelectedMatch is { } match ? ReplaceInAsync([match.Path], match.Line) : Task.CompletedTask;

    /// <summary>Replaces every match in every file found, then searches again.</summary>
    [RelayCommand]
    public Task ReplaceAllAsync() => Results.Count == 0 ? Task.CompletedTask : ReplaceInAsync([.. Results.Select(m => m.Path).Distinct()], null);

    private async Task ReplaceInAsync(IReadOnlyList<string> paths, int? line)
    {
        if (Pattern() is not { } pattern)
        {
            return;
        }

        var replaced = 0;
        foreach (var path in paths)
        {
            Encoding encoding;
            string text;
            using (var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true))
            {
                text = await reader.ReadToEndAsync().ConfigureAwait(true);
                encoding = reader.CurrentEncoding;
            }

            // Lines keep their own breaks; only the chosen line, or all of them, change.
            var lines = Regex.Split(text, "(?<=\n)", RegexOptions.None, TimeSpan.FromSeconds(1));
            for (var i = 0; i < lines.Length; i++)
            {
                if (line is null || line == i + 1)
                {
                    replaced += pattern.Matches(lines[i]).Count;
                    lines[i] = UseRegex ? pattern.Replace(lines[i], Replacement) : pattern.Replace(lines[i], _ => Replacement);
                }
            }

            await File.WriteAllTextAsync(path, string.Concat(lines), encoding).ConfigureAwait(true);
        }

        await SearchAsync().ConfigureAwait(true);
        Status = Loc.Instance.Format("Files.Replaced", replaced, paths.Count);
    }

    /// <summary>The search text as a pattern (escaped unless it is a regular expression); null, with the reason shown, when it is not valid.</summary>
    private Regex? Pattern()
    {
        try
        {
            return new Regex(UseRegex ? Query : Regex.Escape(Query), (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e)
        {
            Status = e.Message;
            return null;
        }
    }
}
