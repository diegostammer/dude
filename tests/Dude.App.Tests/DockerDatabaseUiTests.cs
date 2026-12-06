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

            // A port that is no number or out of range, or no container name, is asked for too.
            u.Fill(T("DataSource.Password"), "app-secret");
            var port = tab.Port;
            foreach (var wrong in new[] { "five", "0", "70000" })
            {
                tab.Status = string.Empty;
                u.Fill(T("Docker.Port"), wrong);
                u.Click(u.Find<Button>(T("Docker.Start")));
                tab.Status.ShouldBe(T("Docker.Missing"), wrong);
            }

            u.Fill(T("Docker.Port"), port);
            u.Fill(T("Docker.Name"), " ");
            tab.Status = string.Empty;
            u.Click(u.Find<Button>(T("Docker.Start")));
            tab.Status.ShouldBe(T("Docker.Missing"));
            tab.Status = string.Empty;
            u.Click(u.Find<Button>(T("Docker.Remove")));
            tab.Status.ShouldBe(T("Docker.Missing"), "nothing to remove without a name");
            tab.Log.ShouldBeEmpty();
            u.Fill(T("Docker.Name"), container);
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

    [AvaloniaFact]
    [Feature("EXTN-0035")]
    public async Task A_server_that_is_slow_to_start_or_a_name_docker_refuses_is_reported()
    {
        var container = $"dude-test-run-{Guid.NewGuid():N}"[..24];
        using var h = new Harness();
        try
        {
            // Not opened from the explorer: nobody is told when the server is ready.
            var tab = new DockerDatabaseViewModel(h.Services) { ContainerName = container, Password = "secret", ReadyTimeout = TimeSpan.Zero };

            // Started twice at once: the second start does nothing. The server is not ready at once: given no time, it times out.
            var first = tab.StartCommand.ExecuteAsync(null);
            tab.IsRunning.ShouldBeTrue();
            await tab.Start();
            await first;
            tab.StatusIsError.ShouldBeTrue(tab.Log);
            tab.Status.ShouldStartWith(T("Backup.Failed").Replace("{0}", string.Empty, StringComparison.Ordinal));

            // The name is taken now: docker refuses to run a second container under it.
            tab.ReadyTimeout = TimeSpan.FromSeconds(90);
            await tab.StartCommand.ExecuteAsync(null);
            tab.Status.ShouldStartWith(T("Backup.Failed").Replace("{0}", string.Empty, StringComparison.Ordinal));
            tab.Status.ShouldContain(T("Docker.ExitCode").Replace("{0}.", string.Empty, StringComparison.Ordinal));

            // Removed, it starts again and waits for the server this time.
            await tab.RemoveCommand.ExecuteAsync(null);
            tab.Status.ShouldBe(T("Docker.Removed"));
            await tab.StartCommand.ExecuteAsync(null);
            tab.StatusIsError.ShouldBeFalse(tab.Log);
            tab.Created.ShouldNotBeNull().Name.ShouldBe(container);
            await tab.RemoveCommand.ExecuteAsync(null);

            // A name docker takes for an option fails to be removed.
            tab.ContainerName = "--no-such-option";
            await tab.RemoveCommand.ExecuteAsync(null);
            tab.StatusIsError.ShouldBeTrue();
            tab.Status.ShouldStartWith(T("Docker.ExitCode").Replace("{0}.", string.Empty, StringComparison.Ordinal));
        }
        finally
        {
            Process.Start("docker", ["rm", "--force", container])!.WaitForExit();
        }
    }
}
