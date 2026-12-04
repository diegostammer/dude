using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Shared SSH tunnels, the tunnel explorer, and tunnels opened by OpenSSH.</summary>
[Collection(SshUiCollection.Name)]
public class SshTunnelsUiTests(SshUi ssh)
{
    /// <summary>A data source of the database behind the bastion, reached with a password login.</summary>
    private DataSource Tunnelled(Harness h, string name)
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            Host = ssh.DbAddress,
            Database = "shop",
            User = "dude",
            Ssh = new SshSettings
            {
                Enabled = true,
                UseSshConfig = false,
                Hops = [new SshHop { Host = ssh.BastionHost, Port = ssh.BastionPort, User = "tunnel", Auth = SshAuth.Password }],
            },
        });
        h.Services.Secrets.Set(source.SecretKey, PostgresUi.Password);
        h.Services.Secrets.Set(source.SshSecretKey(0), SshUi.SshPassword);
        return source;
    }

    [AvaloniaFact]
    [Feature("CONN-0138")]
    public async Task Connections_with_the_same_ssh_settings_share_one_tunnel_shown_in_the_tunnel_explorer()
    {
        using var h = new Harness();
        h.Services.TrustHostKey = (_, _) => true;
        var u = new User(h);
        Tunnelled(h, "Orders");
        Tunnelled(h, "Billing");
        u.RunCommand("Cmd.Tunnels");
        var tunnels = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TunnelsViewModel>();
        u.Find<TextBlock>(T("Tunnels.None")).ShouldNotBeNull();

        foreach (var name in new[] { "Orders", "Billing" })
        {
            u.Click(u.TreeRow(name));
            u.Click(u.Find<Button>(T("Explorer.Console")));
            (await u.RunInConsole(h, "SELECT 1;")).Results.Single().Rows.Single()[0].ShouldBe(1);
        }

        h.Services.Connections.SshTunnels.Count.ShouldBe(1);
        u.RunCommand("Cmd.Tunnels");
        h.ViewModel.Factory.ActiveDocument.ShouldBe(tunnels);
        u.Click(T("Tunnels.Refresh"));
        var item = tunnels.Tunnels.Single();
        item.UsedBy.ShouldBe("Orders, Billing");
        item.Target.ShouldBe($"{ssh.DbAddress}:5432");
        item.IsAlive.ShouldBeTrue();
        u.Find<SelectableTextBlock>(item.Local).ShouldNotBeNull();
        h.Screenshot("86-ssh-tunnels");

        // The tunnel closes with its last connection.
        await h.Services.Connections.DisconnectAllAsync();
        await Until(() => tunnels.NoTunnels, "the tunnel to close");
    }

    [AvaloniaFact]
    [Feature("CONN-0216")]
    public async Task The_openssh_program_opens_the_tunnel_with_a_key()
    {
        using var h = new Harness();
        var key = Path.Combine(h.Root, "id_ed25519");
        var keygen = System.Diagnostics.Process.Start("ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-f", key])!;
        await keygen.WaitForExitAsync(TestContext.Current.CancellationToken);
        await ssh.AuthorizeKeyAsync(await File.ReadAllTextAsync(key + ".pub", TestContext.Current.CancellationToken));

        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "Through OpenSSH");
        u.FillField(T("DataSource.Host"), ssh.DbAddress);
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        u.FillField(T("DataSource.Password"), PostgresUi.Password);
        u.Tab("DataSource.TabSsh");
        u.Check(T("DataSource.SshUse"));
        u.Check(T("Ssh.UseConfig"), false);
        u.Pick(T("Ssh.Client"), T("Ssh.Client.OpenSsh"));
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), ssh.BastionHost);
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.FillField(T("DataSource.SshPort"), ssh.BastionPort.ToString(CultureInfo.InvariantCulture));
        u.FillField(T("Ssh.User"), "tunnel");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.KeyFile));
        u.FillField(T("DataSource.SshKey"), key);
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test", 120);
        editor.StatusIsError.ShouldBeFalse(editor.Diagnostics);
        editor.Diagnostics.ShouldNotBeNull().ShouldContain("ssh -N");
        File.ReadAllText(Path.Combine(h.Services.Paths.Data, "known_hosts")).ShouldNotBeEmpty("ssh records the new host key in DUDE's file");
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().Ssh.Client.ShouldBe(SshClientKind.OpenSsh);
    }
}
