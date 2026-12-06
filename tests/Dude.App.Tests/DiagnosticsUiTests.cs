using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Connection problems diagnosed from the explorer: what happened, what to check, and a report to copy.</summary>
[Collection(PostgresUiCollection.Name)]
public class DiagnosticsUiTests(PostgresUi pg)
{
    private static async Task<ConnectionDiagnosticsViewModel> Diagnose(User u, Harness h, string name)
    {
        u.ChooseFromMenu(u.TreeRow(name), T("Explorer.Diagnose"));
        var tab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionDiagnosticsViewModel>();
        await Until(() => !tab.IsBusy && tab.Report.Length > 0, "the diagnosis");
        return tab;
    }

    [AvaloniaFact]
    [Feature("PLAT-0018")]
    public async Task Failed_connections_say_what_to_check_and_the_report_can_be_copied()
    {
        using var h = new Harness();
        var u = new User(h);
        var shop = pg.Add(h);
        h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "Wrong password").Id)! with { });
        h.Services.Secrets.Set(h.Services.DataSources.FindByName("Wrong password")!.SecretKey, "nope");
        h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "Wants TLS").Id)! with { Tls = new TlsSettings { Mode = TlsMode.Require } });
        h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "Closed port").Id)! with { Port = 1 });
        h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "No database").Id)! with { Database = "nowhere" });

        var ok = await Diagnose(u, h, "Shop");
        ok.Failed.ShouldBeFalse();
        ok.Summary.ShouldBe(T("Diagnostics.Ok"));
        ok.HasAdvice.ShouldBeFalse();
        var details = u.Find<TextBox>(T("Diagnostics.Log"));
        u.Click(details); // the user clicks into the details to read or select them
        details.Text.ShouldNotBeNull().ShouldContain("Connected in");

        var password = await Diagnose(u, h, "Wrong password");
        password.Failed.ShouldBeTrue();
        password.Advice.ShouldContain(T("Diagnostics.Advice.password"));
        h.Screenshot("diagnostics-password");
        u.Click(T("Diagnostics.Copy"));
        (await h.ClipboardText()).ShouldNotBeNull().ShouldContain("- " + T("Diagnostics.Advice.password"));

        (await Diagnose(u, h, "Wants TLS")).Advice.ShouldContain(T("Diagnostics.Advice.tls"));
        u.Click(T("Diagnostics.Copy"));
        (await h.ClipboardText()).ShouldNotBeNull().ShouldContain("- " + T("Diagnostics.Advice.tls"));
        (await Diagnose(u, h, "Closed port")).Advice.ShouldContain(T("Diagnostics.Advice.refused"));
        (await Diagnose(u, h, "No database")).Advice.ShouldContain(T("Diagnostics.Advice.database"));

        // Fixed: running again shows it works.
        h.Services.DataSources.Save(h.Services.DataSources.FindByName("No database")! with { Database = "shop" });
        var fixedTab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionDiagnosticsViewModel>();
        u.Click(T("Diagnostics.Run"));
        await Until(() => !fixedTab.IsBusy && !fixedTab.Failed, "the second try");
        h.Services.DataSources.Find(shop.Id).ShouldNotBeNull();
    }

    [AvaloniaFact]
    public void A_report_copied_with_nobody_listening_goes_nowhere()
    {
        using var h = new Harness();
        var diagnosis = new ConnectionDiagnosticsViewModel(h.Services, new DataSource { Name = "Alone" });
        diagnosis.CopyReport();
        diagnosis.Report.ShouldBeEmpty("nothing was run");
    }
}
