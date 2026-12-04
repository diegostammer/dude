using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>A PostgreSQL server started in Docker from the explorer, connected, and removed again.</summary>
public class DockerDatabaseUiTests
{
    private static bool Exists(string container)
    {
        var info = new ProcessStartInfo("docker") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in new[] { "ps", "--all", "--filter", "name=^" + container + "$", "--format", "{{.Names}}" })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Trim() == container;
    }

    [AvaloniaFact]
    [Feature("EXTN-0035")]
    public async Task A_database_runs_in_a_container_and_is_connected()
    {
        var container = $"dude-test-run-{Guid.NewGuid():N}"[..24];
        using var h = new Harness();
        var u = new User(h);
        try
        {
            h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Elsewhere", Host = "nowhere.invalid" });
            u.ChooseFromMenu(u.TreeRow("Elsewhere"), T("Explorer.RunInDocker"));
            var tab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DockerDatabaseViewModel>();
            u.Fill(T("Docker.Image"), "postgres:18-alpine");
            u.Fill(T("Docker.Name"), container);
            u.Fill(T("Docker.Port"), tab.Port); // the suggested free port, typed again
            u.Fill(T("DataSource.Password"), string.Empty);
            u.Click(u.Find<Button>(T("Docker.Start")));
            tab.Status.ShouldBe(T("Docker.Missing"));
            u.Fill(T("DataSource.User"), "app");
            u.Fill(T("DataSource.Password"), "app-secret");
            u.Fill(T("DataSource.Database"), "inventory");
            h.Screenshot("docker-database");
            u.Click(u.Find<Button>(T("Docker.Start")));
            await Until(() => !tab.IsRunning, "the server to start", 180);
            tab.StatusIsError.ShouldBeFalse(tab.Log);
            tab.Status.ShouldBe(T("Docker.Ready").Replace("{0}", container, StringComparison.Ordinal));
            var log = u.Find<TextBox>(T("Backup.Log"));
            u.Click(log);
            log.Text.ShouldNotBeNull().ShouldContain("docker run --detach --name " + container);

            // The new data source is in the explorer, connected, with its password saved.
            var source = h.Services.DataSources.FindByName(container).ShouldNotBeNull();
            (source.Database, source.User).ShouldBe(("inventory", "app"));
            h.Services.Secrets.Get(source.SecretKey).ShouldBe("app-secret");
            await Until(() => h.Services.Connections.IsConnected(source.Id), "the connection");

            u.Click(u.Find<Button>(T("Docker.Remove")));
            await Until(() => tab.Status == T("Docker.Removed"), "the container to go");
            Exists(container).ShouldBeFalse();
        }
        finally
        {
            Process.Start("docker", ["rm", "--force", container])!.WaitForExit();
        }
    }
}
