using Avalonia.Headless.XUnit;
using Dude.Core.Connections;
using Dude.Core.Secrets;

namespace Dude.App.Tests;

/// <summary>
/// The PIN lock and the password question at their edges: nobody to ask, no answer, a wrong PIN, the right one (asked
/// once per session); a password asked with nobody to ask it, then answered.
/// </summary>
public class SecurityPinEdgeTests
{
    [AvaloniaFact]
    [Feature("CONN-0190")]
    public async Task The_pin_is_asked_until_it_is_right_and_a_password_needs_someone_to_ask()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var token = TestContext.Current.CancellationToken;

        // Something listening where the source points: the server is checked as reachable before the password is asked.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Pinned", DriverId = "scripted", Host = "127.0.0.1", Port = port, User = "u", PasswordSource = PasswordSource.Prompt });

        // The PIN: nobody to ask it, no answer, a wrong one, the right one; then it is not asked again.
        var security = h.Services.Settings.Current.Security;
        security.PinHash = PinLock.Hash("1234");
        security.RequirePin = true;
        h.Services.PinPrompt = null;
        (await h.Services.UnlockAsync(source, token)).ShouldBeFalse();
        var pins = new Queue<string?>([null, "0000", "1234"]);
        h.Services.PinPrompt = (_, _) => Task.FromResult(pins.Dequeue());
        (await h.Services.UnlockAsync(source, token)).ShouldBeFalse();
        (await h.Services.UnlockAsync(source, token)).ShouldBeFalse();
        (await h.Services.UnlockAsync(source, token)).ShouldBeTrue();
        (await h.Services.UnlockAsync(source, token)).ShouldBeTrue();
        pins.ShouldBeEmpty();

        // The password: nobody to ask it stops the connection; an answer lets it open.
        h.Services.PasswordPrompt = null;
        Exception? refused = null;
        try
        {
            await using var none = await h.Services.Connections.OpenAsync(source, h.Services.DataSources, cancellationToken: token);
        }
        catch (Exception e)
        {
            refused = e;
        }

        refused.ShouldNotBeNull();
        h.Services.PasswordPrompt = (_, _) => Task.FromResult<PasswordAnswer?>(new PasswordAnswer("pw", false));
        await using var connection = await h.Services.Connections.OpenAsync(source, h.Services.DataSources, cancellationToken: token);
        connection.ShouldNotBeNull();
        listener.Stop();
    }
}
