using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// A SQL Server tool tab (Agent, Activity Monitor, Query Store, Extended Events, reports): its own auto-commit
/// session, and what it asks of the window (texts, files, the clipboard, a console).
/// </summary>
public abstract partial class SqlServerToolDocument : AdminDocument
{
    protected SqlServerToolDocument(AppServices services, DataSource source, string kind, string id, string titleKey)
        : base(services, source, kind, id, Loc.Instance.Format(titleKey, source.Name))
    {
        TitleKey = titleKey;
    }

    private string TitleKey { get; }

    public override string ObjectKey => Id;

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format(TitleKey, source.Name);

    /// <summary>Asks for a text (title, suggested text); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Chooses a file to save to (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    /// <summary>Chooses files to open (title, several); empty when cancelled.</summary>
    public Func<string, bool, Task<IReadOnlyList<string>>>? PickFiles { get; set; }

    /// <summary>Puts text on the clipboard.</summary>
    public Action<string>? Copy { get; set; }

    /// <summary>Opens a console of the data source with a script in it.</summary>
    public Action<string>? OpenConsole { get; set; }

    /// <summary>Opens another tab (a plan, a job made from a script, a live view).</summary>
    public Action<DudeDocument>? OpenDocument { get; set; }

    /// <summary>The first result set of a query as text.</summary>
    protected async Task<TextTable> TableAsync(string sql) => await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), sql).ConfigureAwait(true);

    private int _busy;

    /// <summary>Runs work, reporting a failure in the status line; true when it worked. Busy until every work that overlaps is done.</summary>
    protected async Task<bool> TryAsync(Func<Task> work, string? done = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        _busy++;
        IsBusy = true;
        try
        {
            await work().ConfigureAwait(true);
            if (done is not null)
            {
                Status = done;
                StatusIsError = false;
            }

            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
            return false;
        }
        finally
        {
            IsBusy = --_busy > 0; // busy until the last of the works that overlap is done
        }
    }

    /// <summary>Saves text to a file the user picks; the status says where.</summary>
    protected async Task SaveTextAsync(string title, string suggested, Func<string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (SaveFile is not null && await SaveFile(title, suggested).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, text()).ConfigureAwait(true);
            Status = Loc.Instance.Format("Reports.Saved", path);
            StatusIsError = false;
        }
    }
}
