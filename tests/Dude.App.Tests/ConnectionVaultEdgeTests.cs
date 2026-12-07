using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.Services;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The password vault's start-up and unlock questions when the vault file is damaged, a question is already open or one is cancelled; connection commands cancelled.</summary>
public class ConnectionVaultEdgeTests
{
    private static void NoKeychain(AppServices s) => s.Vault.Protectors = TestKeychain.Protectors(s.Paths, keychain: false);

    [AvaloniaFact]
    [Feature("CONN-0190")]
    public async Task A_damaged_vault_is_reported_at_start_up_and_when_unlocked()
    {
        using var h = new Harness();
        var u = new User(h);
        Harness.Pump();
        Directory.CreateDirectory(Path.GetDirectoryName(h.Services.Paths.VaultFile)!);
        await File.WriteAllTextAsync(h.Services.Paths.VaultFile, "not a vault", TestContext.Current.CancellationToken);

        // With the keychain: opening fails, the reason and the reset hint are shown.
        await ConnectionCommands.StartAsync(h.ViewModel);
        h.Services.Vault.Problem.ShouldNotBeNull();
        h.Services.Notifications.History.ShouldContain(n => n.Message.Contains(T("Vault.ResetHint"), StringComparison.Ordinal));

        // With a master password: the password is asked, then the damage reported.
        h.Services.Settings.Current.Security.PasswordStorage = Dude.Core.Settings.PasswordStorage.MasterPassword;
        var unlock = ConnectionCommands.UnlockAsync(h.ViewModel);
        h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Enter"));
        u.AnswerPrompt("anything");
        (await unlock).ShouldBeFalse();
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("CONN-0190")]
    public async Task A_second_unlock_question_waits_for_the_first_and_a_cancelled_repeat_keeps_the_vault_locked()
    {
        using var h = new Harness(NoKeychain);
        var u = new User(h);
        Harness.Pump();
        h.Services.Vault.Exists.ShouldBeFalse();

        h.Services.Vault.Asking = true;
        (await ConnectionCommands.UnlockAsync(h.ViewModel)).ShouldBeFalse();
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
        h.Services.Vault.Asking = false;

        var unlock = ConnectionCommands.UnlockAsync(h.ViewModel);
        h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Choose"));
        u.AnswerPrompt("master-1");
        h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Repeat"));
        u.Press(PhysicalKey.Escape);
        (await unlock).ShouldBeFalse();
        h.ViewModel.Toasts.ShouldContain(t => t.Message == T("Vault.StillLocked"));
        h.Services.Vault.State.ShouldBe(VaultState.Locked);
    }

    [AvaloniaFact]
    [Feature("CONN-0315", "CONN-0160")]
    public void Finding_and_importing_connections_cancelled_does_nothing()
    {
        using var h = new Harness();
        var u = new User(h);
        u.RunCommand("Cmd.FindDatabases");
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        u.RunCommand("Cmd.ImportConnections");
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
        h.Services.DataSources.All.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("CONN-0190", "CONN-0315")]
    public async Task The_keychain_unlocks_the_vault_once_and_a_workspace_is_scanned_without_asking()
    {
        using var h = new Harness();
        Harness.Pump();

        // Opened by the keychain, then already open.
        (await ConnectionCommands.UnlockAsync(h.ViewModel)).ShouldBeTrue();
        h.Services.Vault.State.ShouldBe(VaultState.Open);
        (await ConnectionCommands.UnlockAsync(h.ViewModel)).ShouldBeTrue();

        // With a workspace open, its folder is scanned: nothing is asked.
        var folder = Path.Combine(h.Root, "ws");
        h.Services.Workspaces.Create(folder, "ws");
        await File.WriteAllBytesAsync(Path.Combine(folder, "shop.sqlite"), [], TestContext.Current.CancellationToken);
        await ConnectionCommands.FindInFolderAsync(h.ViewModel);
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Housekeeping_rounds_never_overlap_and_a_failing_round_is_reported()
    {
        using var h = new Harness();
        var monitor = new ConnectionMonitor(h.Services);
        Task? overlapping = null;
        monitor.Clock = () =>
        {
            overlapping = monitor.TickAsync(); // asked again while the round runs: skipped
            return DateTimeOffset.UtcNow;
        };
        await monitor.TickAsync();
        overlapping.ShouldNotBeNull().IsCompletedSuccessfully.ShouldBeTrue();

        monitor.Clock = () => throw new InvalidOperationException("the clock stopped");
        await monitor.TickAsync();
        h.Services.Notifications.History.ShouldContain(n => n.Message == "the clock stopped");
        monitor.Dispose();
    }

    [AvaloniaFact]
    [Feature("CONN-0128", "CONN-0001")]
    public async Task Connection_types_and_profiles_at_their_edges()
    {
        using var h = new Harness();
        var types = new ViewModels.ConnectionTypesViewModel(h.Services) { Selected = null };
        await types.DeleteCommand.ExecuteAsync(null); // nothing selected
        types.AskAppearance = (_, _, _, _) => Task.FromResult<ViewModels.Appearance?>(new ViewModels.Appearance(null, "Star"));
        types.Color = "#123456";
        await types.ChooseAppearanceCommand.ExecuteAsync(null);
        types.Color.ShouldBe(Core.Connections.ConnectionTypes.NeutralColor, "no colour chosen: the neutral one");

        // Profiles count the data sources using them, not those without one.
        var store = h.Services.DataSources;
        var network = store.SaveNetworkProfile(new Core.Connections.NetworkProfile { Name = "net" });
        var credential = store.SaveCredentialProfile(new Core.Connections.CredentialProfile { Name = "cred" });
        store.Save(new Core.Connections.DataSource { Name = "with", NetworkProfileId = network.Id, CredentialProfileId = credential.Id });
        store.Save(new Core.Connections.DataSource { Name = "without" });
        var profiles = new ViewModels.ConnectionProfilesViewModel(h.Services);
        profiles.Reload();
        profiles.NetworkProfiles.Single().DataSources.ShouldBe(1);
        profiles.CredentialProfiles.Single().DataSources.ShouldBe(1);
    }
}
