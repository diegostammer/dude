using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Remote management over SSH: the server control tab runs its start, stop and status commands and reads and writes
/// the options file on the server's host through ssh, checking the host key against a known-hosts file of the user's
/// choice (here the test's own, never the user's ~/.ssh/known_hosts).
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlRemoteManagementUiTests(MySqlUi my)
{
    private static async Task<string> KeygenAsync(string file)
    {
        using var keygen = System.Diagnostics.Process.Start("ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-C", "dude-test", "-f", file])!;
        await keygen.WaitForExitAsync(TestContext.Current.CancellationToken);
        return await File.ReadAllTextAsync(file + ".pub", TestContext.Current.CancellationToken);
    }

    private static async Task ExecAsync(IContainer container, string script)
    {
        var result = await container.ExecAsync(["sh", "-c", script], TestContext.Current.CancellationToken);
        result.ExitCode.ShouldBe(0, result.Stderr);
    }

    [AvaloniaFact]
    [Feature("CONN-0238", "ADMN-0052", "ADMN-0053")]
    public async Task The_server_host_is_managed_over_ssh_with_its_own_known_hosts_file()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Integration.Tests", "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync(TestContext.Current.CancellationToken);
        await using var host = new ContainerBuilder(image)
            .WithName($"dude-test-myhost-{Guid.NewGuid():N}"[..24])
            .WithPortBinding(22, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"))
            .Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        using var h = new Harness();
        var key = Path.Combine(h.Root, "id_ed25519");
        await ExecAsync(host, $"echo '{(await KeygenAsync(key)).Trim()}' >> /etc/ssh/authorized_keys");
        await ExecAsync(host, "printf '[mysqld]\\nmax_connections = 151\\n' > /home/tunnel/my.cnf && chown tunnel /home/tunnel/my.cnf");
        var knownHosts = Path.Combine(h.Root, "known_hosts");

        var u = new User(h);
        my.Add(h);
        await u.ExpandSource(h, "My shop");
        u.ChooseFromSubmenu(u.TreeRow("My shop"), T("Explorer.AdminMenu"), T("Explorer.ServerControl"));
        var control = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlServerControlViewModel>();
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));
        u.Pick(T("Control.Where"), T("Control.Ssh"));
        u.TextOf(T("Control.SshKnownHosts")).ShouldBe("~/.ssh/known_hosts", "ssh's usual file by default");
        u.TypeInto(u.Find<TextBox>(T("Control.SshHost")), host.Hostname);
        u.Number(T("Control.SshPort"), host.GetMappedPublicPort(22));
        u.TypeInto(u.Find<TextBox>(T("Control.SshUser")), "tunnel");
        u.TypeInto(u.Find<TextBox>(T("Control.SshKey")), key);
        u.TypeInto(u.Find<TextBox>(T("Control.SshKnownHosts")), knownHosts);
        u.TypeInto(u.Find<TextBox>(T("Control.StartCommand")), "touch /tmp/mysqld.running && echo started");
        u.TypeInto(u.Find<TextBox>(T("Control.StopCommand")), "rm -f /tmp/mysqld.running");
        u.TypeInto(u.Find<TextBox>(T("Control.StatusCommand")), "test -f /tmp/mysqld.running");
        u.TypeInto(u.Find<TextBox>(T("Control.OptionsFile")), "/home/tunnel/my.cnf");
        h.Screenshot("mysql-remote-management");

        async Task Status(bool? expected)
        {
            var before = control.Log.Count;
            u.Click(u.Find<Button>(T("Control.CheckStatus")));
            await Until(() => !control.IsBusy && control.Log.Count > before, "the status command");
            control.IsServerRunning.ShouldBe(expected, string.Join('\n', control.Log));
        }

        // A host key ssh has never seen is refused (ssh never asks in batch mode) and nothing is recorded.
        await Status(expected: false);
        control.Log.ShouldContain(l => l.Contains("Host key verification failed", StringComparison.Ordinal));
        File.Exists(knownHosts).ShouldBeFalse("nothing went into the test's file, and nothing into the user's");

        // Accepting new keys records the host in the chosen file; the status command then runs on the host.
        u.Click(u.Find<CheckBox>(T("Control.SshAcceptNew")));
        await Status(expected: false);
        control.State.ShouldBe(T("Control.Stopped"));
        (await File.ReadAllTextAsync(knownHosts, TestContext.Current.CancellationToken)).ShouldContain("ssh-ed25519");
        u.Click(u.Find<Button>(T("Control.Start")));
        await Until(() => control.IsServerRunning == true, "the started state");
        control.Log.ShouldContain("started");
        u.Click(u.Find<Button>(T("Control.Stop")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => control.IsServerRunning == false, "the stopped state");

        // The recorded key is checked from now on, without accepting new ones.
        u.Click(u.Find<CheckBox>(T("Control.SshAcceptNew")));
        u.Click(u.Find<Button>(T("Control.SaveSettings")));
        control.Settings().SshAcceptNewHostKeys.ShouldBeFalse();
        control.Settings().SshKnownHosts.ShouldBe(knownHosts);

        // The options file is read and written on the host over ssh.
        u.Click(u.Find<TabItem>(T("Options.Tab")));
        u.Click(u.Find<Button>(T("Options.Load")));
        await Until(() => control.IsFileLoaded, "the options file from the host");
        u.Click(u.Find<TabItem>(T("Options.Category.Networking")));
        u.TypeInto(u.Find<TextBox>(string.Format(CultureInfo.InvariantCulture, T("Options.ValueOf"), "max_connections")), "300");
        u.Click(u.Find<Button>(T("Options.Save")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => control.Status == string.Format(CultureInfo.InvariantCulture, T("Options.Saved"), "/home/tunnel/my.cnf"), "the options file to be written");
        var written = await host.ExecAsync(["cat", "/home/tunnel/my.cnf"], TestContext.Current.CancellationToken);
        written.Stdout.ShouldContain("max_connections = 300");

        // A host that shows another key than the recorded one is refused.
        var other = (await KeygenAsync(Path.Combine(h.Root, "other"))).Split(' ');
        var port = host.GetMappedPublicPort(22).ToString(CultureInfo.InvariantCulture);
        await File.WriteAllTextAsync(knownHosts, $"[{host.Hostname}]:{port} {other[0]} {other[1]}\n", TestContext.Current.CancellationToken);
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));
        await Status(expected: false);
        control.Log.ShouldContain(l => l.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", StringComparison.Ordinal) || l.Contains("Host key verification failed", StringComparison.Ordinal));
    }
}
