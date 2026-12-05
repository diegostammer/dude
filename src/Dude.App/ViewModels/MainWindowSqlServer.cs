using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The SQL Server tools' tabs: Agent, Activity Monitor, Query Store, Extended Events, reports, tSQLt.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>A SQL Server tool tab of a kind for a data source; null when the kind is not a SQL Server tool or the source is gone.</summary>
    internal DudeDocument? SqlServerDocument(string kind, DataSource? source, string? id = null)
    {
        if (source is null)
        {
            return null;
        }

        SqlServerToolDocument? document = kind switch
        {
            SqlAgentViewModel.KindName => new SqlAgentViewModel(_services, source, id),
            ActivityMonitorViewModel.KindName => new ActivityMonitorViewModel(_services, source, id),
            QueryStoreViewModel.KindName => new QueryStoreViewModel(_services, source, id),
            XEventSessionsViewModel.KindName => new XEventSessionsViewModel(_services, source, id),
            TSqltViewModel.KindName => new TSqltViewModel(_services, source, id),
            ReportsViewModel.KindName => new ReportsViewModel(_services, source, id),
            _ => null,
        };
        return document is null ? null : WireSqlServer(document);
    }

    /// <summary>Gives a SQL Server tool what it asks of the window.</summary>
    internal T WireSqlServer<T>(T document)
        where T : SqlServerToolDocument
    {
        document.Confirm = Confirm.AskAsync;
        document.AskText = (title, text) => Prompt.AskAsync(title, text);
        document.SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null);
        document.PickFiles = (title, multiple) => FileDialogs?.OpenFilesAsync(title, multiple) ?? Task.FromResult<IReadOnlyList<string>>([]);
        document.Copy = CopyToClipboard;
        document.OpenConsole = sql => OpenConsole(document.Source, sql);
        document.OpenDocument = tab => Factory.OpenDocument(tab switch
        {
            SqlPlanViewModel plan => WirePlan(plan),
            SqlServerToolDocument tool => WireSqlServer(tool),
            _ => tab,
        });
        return document;
    }

    /// <summary>Gives a showplan tab the window's file pickers.</summary>
    internal SqlPlanViewModel WirePlan(SqlPlanViewModel plan)
    {
        plan.SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null);
        plan.PickFiles = (title, multiple) => FileDialogs?.OpenFilesAsync(title, multiple) ?? Task.FromResult<IReadOnlyList<string>>([]);
        plan.Copy = CopyToClipboard;
        return plan;
    }
}
