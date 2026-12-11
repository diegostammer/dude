using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.App.Tests;

/// <summary>The data source editor's connection variants and certificate wizard, for the cases a user rarely meets.</summary>
public class ConnectionVariantsUnitTests
{
    private static string T(string key) => Loc.Instance[key];

    private static DataSourceEditorViewModel Editor(Harness h, DataSource source, params string?[] answers)
    {
        var queue = new Queue<string?>(answers);
        return new DataSourceEditorViewModel(h.Services, h.Services.DataSources.Save(source)) { AskText = (_, _) => Task.FromResult(queue.Dequeue()) };
    }

    [AvaloniaFact]
    [Feature("CONN-0239")]
    public async Task Variants_load_what_was_saved_refuse_odd_names_and_keep_secrets_as_the_storage_says()
    {
        using var h = new Harness();
        var readers = h.Services.DataSources.SaveCredentialProfile(new CredentialProfile { Name = "readers", User = "ro" });
        var source = new DataSource
        {
            Name = "v",
            Host = "primary",
            Port = 5432,
            ActiveVariant = "gone",
            Variants =
            [
                new ConnectionVariant
                {
                    Name = "sock", Transport = Transport.Socket, SocketPath = null, Host = "fallback", CredentialProfileId = readers.Id,
                    NetworkProfileId = Guid.NewGuid(), Tls = new TlsSettings { MinimumProtocol = "TLS9" },
                    Ssh = new SshSettings { Hops = [new SshHop { Host = "jump" }] },
                },
            ],
        };
        h.Services.Secrets.Set(source.SelfAndVariants()[1].SshSecretKey(0), "jump-pw");
        var editor = Editor(h, source, "  ", "sock", "SOCK", null, "spare", "spare");
        editor.ActiveVariant.ShouldBeNull("a variant that no longer exists is not active");

        // A stored socket variant without a path shows its host; unknown profiles and protocols fall back to the first choice.
        editor.EditedVariant = editor.VariantChoices[1];
        (editor.Host, editor.Port, editor.CredentialProfile.Value, editor.NetworkProfile.Value).ShouldBe(("fallback", string.Empty, readers.Id, (Guid?)null));
        editor.TlsVersion.ShouldBe(editor.TlsVersions[0]);
        editor.Network.Hops.Single().Secret.ShouldBe("jump-pw");
        editor.EditedVariant = null;
        editor.EditedVariant.ShouldBe(editor.VariantChoices[1], "choosing nothing keeps the variant shown");
        editor.UseVariant();
        (editor.ActiveVariant, editor.IsEditingActive).ShouldBe(("sock", true));
        editor.EditedVariant = editor.VariantChoices[0];
        editor.UseVariant();
        editor.ActiveVariant.ShouldBeNull();

        // Empty, taken (in any case) and cancelled names add nothing; renaming or deleting the data source itself does nothing.
        for (var i = 0; i < 4; i++)
        {
            await editor.AddVariant();
        }

        editor.VariantChoices.Count.ShouldBe(2);
        editor.Status.ShouldBe(T("Variants.NameTaken"));
        await editor.RenameVariant();
        await editor.DeleteVariant();
        editor.VariantChoices.Count.ShouldBe(2);
        await editor.AddVariant();
        await editor.RenameVariant(); // the same name again
        editor.EditedVariant!.Value.ShouldBe("spare");
        editor.AskText = null;
        await editor.AddVariant();
        await editor.RenameVariant();
        editor.Confirm = null;
        await editor.DeleteVariant(); // nobody to ask: removed at once
        editor.VariantChoices.Count.ShouldBe(2);

        // Never kept, kept until restart, or not saved because the password comes from elsewhere.
        editor.EditedVariant = editor.VariantChoices[1];
        editor.Password = "sock-pw";
        editor.StorageChoice = editor.StorageOptions.First(o => o.Value == PasswordStorage.Never);
        editor.Save();
        var key = h.Services.DataSources.All.Single(s => s.Name == "v").SelfAndVariants()[1].SecretKey;
        h.Services.Secrets.Get(key).ShouldBeNull();
        editor.StorageChoice = editor.StorageOptions.First(o => o.Value == PasswordStorage.UntilRestart);
        editor.Save();
        h.Services.SessionSecrets.Get(key).ShouldBe("sock-pw");
        editor.PasswordSourceChoice = editor.PasswordSources.First(p => p.Value == PasswordSource.Prompt);
        editor.Save();
        h.Services.SessionSecrets.Get(key).ShouldBeNull();

        // An empty active name is no variant; a variant whose credential profile is gone shows the form's own credentials.
        var other = Editor(h, new DataSource { Name = "w", ActiveVariant = "", Variants = [new ConnectionVariant { Name = "x", CredentialProfileId = Guid.NewGuid() }] });
        other.ActiveVariant.ShouldBeNull();
        other.EditedVariant = other.VariantChoices[1];
        other.CredentialProfile.ShouldBe(other.CredentialProfiles[0]);
        Editor(h, new DataSource { Name = "y", ActiveVariant = "x", Variants = [new ConnectionVariant { Name = "x" }] }).ActiveVariant.ShouldBe("x");

        // The explorer shows where the active variant connects, and names it in the tooltip.
        var node = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single(n => n.Label == "y");
        (node.Detail, node.HasVariant).ShouldBe(("localhost", true));
        node.ToolTip.ShouldEndWith(Loc.Instance.Format("Variants.Active", "x"));

        // A form that does not build is not saved.
        editor.Port = "port";
        editor.Save();
        editor.StatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("CONN-0233")]
    public void The_certificate_wizard_starts_from_defaults_and_uses_nothing_before_it_made_certificates()
    {
        using var h = new Harness();
        var editor = Editor(h, new DataSource { Name = "c", DriverId = "mysql", Host = " ", User = null, Tls = new TlsSettings { Mode = TlsMode.Prefer } });
        editor.OpenCertificateWizard();
        (editor.CertificateServerNames, editor.CertificateClientName).ShouldBe(("localhost", "client"));
        editor.UseCertificates();
        (editor.Tls, editor.CertificateStatus).ShouldBe((TlsMode.Prefer, null));
        editor.IsMySql.ShouldBeTrue();
        editor.DriverChoice = null;
        editor.IsMySql.ShouldBeTrue("the data source's own driver counts while none is chosen");

        var remote = Editor(h, new DataSource { Name = "r", DriverId = "mysql", Host = "db.example.com", User = "app" });
        remote.OpenCertificateWizard();
        (remote.CertificateServerNames, remote.CertificateClientName).ShouldBe(("db.example.com, localhost", "app"));
    }

    [AvaloniaFact]
    [Feature("CONN-0233")]
    public async Task Certificates_that_cannot_be_written_where_asked_say_why()
    {
        using var h = new Harness();
        var editor = Editor(h, new DataSource { Name = "c", DriverId = "mysql", Host = "localhost", User = "app" });
        editor.OpenCertificateWizard();
        var occupied = Path.Combine(h.Root, "occupied");
        await File.WriteAllTextAsync(occupied, "a file where the folder would go", TestContext.Current.CancellationToken);
        editor.CertificateFolder = Path.Combine(occupied, "certificates");
        await editor.GenerateCertificatesCommand.ExecuteAsync(null);
        editor.CertificateStatusIsError.ShouldBeTrue();
        editor.CertificateStatus.ShouldNotBeNullOrEmpty();
    }
}
