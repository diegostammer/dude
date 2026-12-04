using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Testcontainers.PostgreSql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>A data source that reaches its server through a Unix domain socket.</summary>
public class SocketUiTests
{
    [AvaloniaFact]
    [Feature("CONN-0329", "CONN-0033")]
    public async Task A_socket_folder_as_host_connects_through_the_unix_socket()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // the server's socket folder is shared through a bind mount, which needs a Unix host
        }

        var parent = Directory.CreateTempSubdirectory("dude-sock").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(parent, "socket")).FullName;
        File.SetUnixFileMode(folder, (UnixFileMode)0x1FF);
        await using var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-sock-{Guid.NewGuid():N}"[..24])
            .WithDatabase("shop").WithUsername("dude").WithPassword(PostgresUi.Password)
            .WithBindMount(folder, "/var/run/postgresql")
            .Build();
        await server.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var editor = u.NewDataSource(h);
            u.FillField(T("DataSource.Name"), "Local socket");
            u.FillField(T("DataSource.Host"), folder);
            u.FillField(T("DataSource.Database"), "shop");
            u.FillField(T("DataSource.User"), "dude");
            u.FillField(T("DataSource.Password"), PostgresUi.Password);
            u.Click(T("DataSource.Save"));
            h.Services.DataSources.All.Single().Transport.ShouldBe(Sdk.Connections.Transport.Socket);

            u.Click(u.TreeRow("Local socket"));
            u.Click(u.Find<Button>(T("Explorer.Console")));
            // A socket connection has no client address.
            (await u.RunInConsole(h, "SELECT inet_client_addr() IS NULL;")).Results.Single().Rows.Single()[0].ShouldBe(true);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await server.StopAsync(TestContext.Current.CancellationToken);
            try
            {
                Directory.Delete(parent, recursive: true); // the server owns the socket folder now; it removed its socket when it stopped
            }
            catch (IOException)
            {
            }
        }
    }
}
