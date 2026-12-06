using Avalonia.Controls;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A window with a data source "Ms" on the SQL Server test server, opened with the real SQL Server driver, and the
/// user's file pickers: the base of the SQL Server tools' end-to-end tests (Agent, Activity Monitor, Query Store,
/// Extended Events, reports, tSQLt).
/// </summary>
public abstract class SqlServerToolUiTests(SqlServerTestServer server)
{
    protected SqlServerTestServer Server { get; } = server;

    /// <summary>A name no other run uses (leftovers of a failed run do not get in the way).</summary>
    protected static string Unique(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..8];

    protected static string Format(string key, params object[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, T(key), values);

    protected (Harness H, User U, FakeFileDialogs Dialogs) Open(string? database = null)
    {
        var h = new Harness();
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "Ms",
            DriverId = "sqlserver",
            Host = Server.Host,
            Port = Server.Port,
            Database = database,
            User = "sa",
            PasswordSource = PasswordSource.Saved,
        });
        h.Services.Secrets.Set(source.SecretKey, SqlServerTestServer.SaPassword);
        h.ViewModel.Factory.Explorer.Rebuild();
        return (h, new User(h), dialogs);
    }

    /// <summary>Opens a SQL Server tool from the data source's menu and waits for it to load.</summary>
    protected static async Task<TTool> OpenTool<TTool>(Harness h, User u, string menuKey)
        where TTool : SqlServerToolDocument
    {
        u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.SqlServerTools"), T(menuKey));
        var tool = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TTool>();
        await Loaded(tool);
        return tool;
    }

    /// <summary>Waits until the tool has loaded (or failed, which fails the test).</summary>
    protected static async Task Loaded(SqlServerToolDocument tool)
    {
        await Until(() => !tool.IsBusy && tool.Status is not null, "the tool to load");
        tool.StatusIsError.ShouldBeFalse(tool.Status);
    }

    /// <summary>Waits for the tool to finish what it does, then for its status to be <paramref name="status"/>.</summary>
    protected static async Task Done(SqlServerToolDocument tool, string status)
    {
        await Until(() => !tool.IsBusy && (tool.Status == status || tool.StatusIsError), "the tool to finish");
        tool.StatusIsError.ShouldBeFalse(tool.Status);
        tool.Status.ShouldBe(status);
    }

    /// <summary>Clicks Refresh (as a user watching a list does) until <paramref name="done"/>.</summary>
    protected static async Task RefreshUntil(User u, SqlServerToolDocument tool, Func<bool> done, string what, int seconds = 90)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            await Until(() => !tool.IsBusy, "the refresh");
            if (done())
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}: {tool.Status}");
            }

            await Task.Delay(1000, TestContext.Current.CancellationToken);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
        }
    }

    /// <summary>Answers the open question with Yes.</summary>
    protected static async Task Yes(Harness h, User u)
    {
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>(T("Common.Yes")));
    }

    /// <summary>Answers the open question with No.</summary>
    protected static async Task No(Harness h, User u)
    {
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>(T("Common.No")));
        await Until(() => !h.ViewModel.Confirm.IsOpen, "the question to close");
    }

    /// <summary>Scrolls a list to the entry showing <paramref name="text"/> and clicks it.</summary>
    protected static void ClickItem(User u, string list, string text)
    {
        var box = u.Find<ListBox>(list);
        var entry = box.Items.Cast<object>().FirstOrDefault(i => i.ToString() == text) ?? throw new InvalidOperationException($"The list \"{list}\" has no \"{text}\".");
        box.ScrollIntoView(entry);
        Harness.Pump();
        u.Click((ListBoxItem)box.ContainerFromItem(entry)!);
    }

    /// <summary>The check box named <paramref name="name"/> in the row of an items list that shows <paramref name="row"/>.</summary>
    protected static CheckBox CheckIn(User u, string row, string name)
    {
        Harness.Pump();
        return u.Find<TextBlock>(row).GetVisualAncestors().OfType<StackPanel>().First().GetVisualDescendants().OfType<CheckBox>()
            .First(c => c.Content as string == name);
    }

    protected Task<List<object?[]>> Rows(string sql, string database = "msdb") => Server.RowsAsync(sql, database);

    protected async Task<object?> Scalar(string sql, string database = "msdb") => (await Rows(sql, database))[0][0];

    protected Task Sql(string sql, string database = "msdb") => Server.RowsAsync(sql, database);
}
