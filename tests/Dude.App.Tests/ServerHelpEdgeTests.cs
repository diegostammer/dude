using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>The server help browser of a server that does not answer: it says why instead of listing anything.</summary>
public class ServerHelpEdgeTests
{
    [AvaloniaFact]
    [Feature("CODE-0121")]
    public async Task A_server_that_does_not_answer_is_reported()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Gone", DriverId = "mysql", Host = "127.0.0.1", Port = 1, User = "nobody", PasswordSource = PasswordSource.None });
        var browser = new ServerHelpViewModel(h.Services, source);
        await browser.ContentsCommand.ExecuteAsync(null);
        browser.Status.ShouldNotBeNull().ShouldStartWith(Localization.Loc.Instance.Format("Help.Failed", string.Empty).TrimEnd());
        browser.Entries.ShouldBeEmpty();
    }
}
