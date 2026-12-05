using Dude.App.Localization;
using Dude.Core.Search;

namespace Dude.App.ViewModels;

/// <summary>The scripts opened or saved lately, to open again from a list.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>How many recent scripts are kept.</summary>
    public const int RecentScriptCount = 20;

    /// <summary>Puts a script first in the recent list.</summary>
    public void RememberScript(string path)
    {
        var recent = _services.Settings.Current.RecentScripts;
        recent.RemoveAll(p => string.Equals(p, path, StringComparison.Ordinal));
        recent.Insert(0, path);
        if (recent.Count > RecentScriptCount)
        {
            recent.RemoveRange(RecentScriptCount, recent.Count - RecentScriptCount);
        }

        _services.Settings.Save();
    }

    /// <summary>A quick list of the recent scripts that still exist; picking one opens it.</summary>
    public void OpenRecentScripts()
    {
        var scripts = _services.Settings.Current.RecentScripts.Where(File.Exists)
            .Select(path => new SearchResult(SearchResultKind.Action, Path.GetFileName(path), Path.GetDirectoryName(path) ?? string.Empty, 0, () => OpenFiles([path])));
        Palette.OpenQuickList(Loc.Instance["Cmd.OpenRecentScript"], [.. scripts]);
    }
}
