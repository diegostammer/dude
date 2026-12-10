using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The PIN lock and the saved passwords, as a user sets them up in Settings → Passwords.</summary>
public class SecurityUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static void Answer(User u, Harness h, string text)
    {
        u.Click(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PromptText"));
        u.SelectAllAndType(text);
        u.Click(u.Find<Button>(T("Common.Ok")));
    }

    [AvaloniaFact]
    [Feature("ADMN-0007")]
    public async Task A_pin_set_in_settings_is_asked_before_the_first_connection_of_the_session()
    {
        using var h = new Harness();
        var u = new User(h);

        // A port that answers, so the password is asked (a server that is not there fails before any question).
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        h.Services.DataSources.Save(new DataSource { Name = "Locked", Host = "127.0.0.1", Port = port, PasswordSource = PasswordSource.Prompt });
        h.ViewModel.Factory.Explorer.Rebuild();

        u.OpenSettingsPage(T("Settings.Page.Passwords"));
        u.SetNumber(T("Settings.PinMinLength"), 6);
        u.Click(u.Find<Button>(T("Settings.SetPin")));
        h.ViewModel.Prompt.Title.ShouldBe(T("Pin.New"));
        Answer(u, h, "123");
        h.Services.Settings.Current.Security.PinHash.ShouldBeNull("too short");
        h.Services.Notifications.History[0].Message.ShouldBe(Loc.Instance.Format("Pin.TooShort", 6));
        u.Click(u.Find<Button>(T("Settings.SetPin")));
        u.Press(PhysicalKey.Escape);
        h.Services.Settings.Current.Security.PinHash.ShouldBeNull("cancelled");
        u.Click(u.Find<Button>(T("Settings.SetPin")));
        Answer(u, h, "123456");
        h.Services.Settings.Current.Security.PinHash.ShouldNotBeNull().ShouldNotContain("123456");
        u.Check(T("Settings.RequirePin"));
        h.Screenshot("70-settings-pin");

        u.Click(u.TreeRow("Locked"));
        u.Press(PhysicalKey.Q, Ctrl | RawInputModifiers.Shift);
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.Click(h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.DataContext == console));
        u.SelectAllAndType("select 1");

        // A wrong PIN stops the connection.
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => h.ViewModel.Prompt is { IsOpen: true, IsSecret: true }, "the PIN question");
        h.ViewModel.Prompt.Title.ShouldBe(Loc.Instance.Format("Pin.Ask", "Locked"));
        u.Type("000000");
        u.Press(PhysicalKey.Enter);
        await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains("PIN", StringComparison.Ordinal)), "the refused connection");

        // The right PIN lets it through: next comes the password question; the PIN is not asked again this session.
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => h.ViewModel.Prompt is { IsOpen: true, IsSecret: true }, "the PIN question again");
        u.Type("123456");
        u.Press(PhysicalKey.Enter);
        var pinTitle = Loc.Instance.Format("Pin.Ask", "Locked");
        await Until(() => h.ViewModel.Prompt is { IsOpen: true } prompt && prompt.Title != pinTitle, "the password question");
        u.Press(PhysicalKey.Escape);
        await Until(() => !console.IsRunning, "the cancelled connection");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => h.ViewModel.Prompt.IsOpen, "the next question");
        h.ViewModel.Prompt.Title.ShouldNotBe(pinTitle, "the PIN is asked once per session");
        u.Press(PhysicalKey.Escape);
        await Until(() => !console.IsRunning, "the second cancelled connection");
    }

    [AvaloniaFact]
    [Feature("ADMN-0023", "ADMN-0021", "ADMN-0044")]
    public void Saved_passwords_are_encrypted_in_the_keychain_protected_vault_listed_and_forgotten()
    {
        using var h = new Harness();
        var u = new User(h);
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Shop", Host = "db" });
        h.Services.Secrets.Set(shop.SecretKey, "shop-secret");
        h.Services.Secrets.Set(shop.SshSecretKey(0), "ssh-secret");
        h.Services.Secrets.Set(ConnectionManager.ProxySecretKey(shop), "proxy-secret");
        h.Services.Secrets.Set(ConnectionManager.TlsKeySecretKey(shop), "tls-secret");
        h.Services.Secrets.Set("custom:key", "other");
        var old = h.Services.DataSources.Save(new DataSource { Name = "Old", Host = "db" });
        h.Services.Secrets.Set($"{old.SecretPrefix}:ssh", "old-ssh-secret"); // saved without a hop number: the first hop

        u.OpenSettingsPage(T("Settings.Page.Network"));
        u.Pick(T("Settings.Proxy"), "Manual");
        u.Fill(T("Settings.ProxyPassword"), "global-secret");
        u.OpenSettingsPage(T("Settings.Page.Passwords"));
        u.Find<ComboBox>(T("Settings.PasswordStorage")).SelectedItem.ShouldBe(Dude.Core.Settings.PasswordStorage.OsKeychain);
        h.ViewModel.Settings.SavedSecrets.Select(s => s.Label).ShouldBe(
        [
            "custom:key", Loc.Instance.Format("Settings.SecretPassword", "Shop"), Loc.Instance.Format("Settings.SecretProxy", "Shop"),
            Loc.Instance.Format("Settings.SecretSsh", "Shop", 1), Loc.Instance.Format("Settings.SecretOther", "Shop", "tls-key"), T("Settings.ProxyPassword"),
            Loc.Instance.Format("Settings.SecretSsh", "Old", 1),
        ], ignoreOrder: true);
        h.Screenshot("71-saved-passwords");

        // On disk the passwords are encrypted: the vault holds none of them in clear text.
        File.Exists(h.Services.Paths.VaultFile).ShouldBeTrue();
        var vault = File.ReadAllText(h.Services.Paths.VaultFile);
        foreach (var secret in new[] { "shop-secret", "ssh-secret", "proxy-secret", "global-secret", "old-ssh-secret" })
        {
            vault.ShouldNotContain(secret);
        }

        u.Click(Loc.Instance.Format("Settings.ForgetSecret", Loc.Instance.Format("Settings.SecretPassword", "Shop")));
        h.Services.Secrets.Get(shop.SecretKey).ShouldBeNull();
        u.Click(Loc.Instance.Format("Settings.ForgetSecret", T("Settings.ProxyPassword")));
        h.Services.Secrets.Get(Dude.Core.Connections.GlobalProxy.SecretKey).ShouldBeNull();
        foreach (var row in h.ViewModel.Settings.SavedSecrets.ToList())
        {
            u.Click(row.ForgetName);
        }

        u.Find<TextBlock>(T("Settings.NoSavedSecrets")).ShouldNotBeNull();
    }
}
