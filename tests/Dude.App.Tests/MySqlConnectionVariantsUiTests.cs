using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Connection variants: a data source keeps named variants of its connection settings (here another user); the editor
/// adds, renames and removes them, the explorer shows the active one and switches it, and consoles opened afterwards
/// connect with it.
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlConnectionVariantsUiTests(MySqlUi my)
{
    private const string Reader = "variant_reader";
    private const string ReaderPassword = "reader-pass";

    private static async Task<string> CurrentUser(User u, Harness h)
    {
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.Console"));
        var console = await u.RunInConsole(h, "SELECT CURRENT_USER()");
        return Convert.ToString(console.Results.Single().Rows.Single()[0], CultureInfo.InvariantCulture)!;
    }

    [AvaloniaFact]
    [Feature("CONN-0239")]
    public async Task A_data_source_keeps_variants_of_its_connection_and_new_consoles_use_the_active_one()
    {
        await my.ExecuteAsync($"CREATE USER IF NOT EXISTS '{Reader}'@'%' IDENTIFIED BY '{ReaderPassword}'; GRANT SELECT ON shop.* TO '{Reader}'@'%'");
        using var h = new Harness();
        var u = new User(h);
        var source = my.Add(h);
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.Edit"));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        editor.ActiveVariantText.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Variants.Active", T("Variants.Default")));

        // A new variant starts as a copy of the settings shown; another user goes into it.
        u.Click(T("Variants.Add"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the variant's name");
        u.AnswerPrompt("reader");
        await Until(() => editor.IsEditingVariant, "the new variant");
        editor.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Variants.Added", "reader"));
        u.TextOf(T("DataSource.User")).ShouldBe("root");
        u.FillField(T("DataSource.User"), Reader);
        u.FillField(T("DataSource.Password"), ReaderPassword);
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the variant's connection test", 60);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Diagnostics.ShouldNotBeNull().ShouldContain(Reader + "@", customMessage: "the variant shown is tested");
        h.Screenshot("connection-variants-editor");

        // The data source's own settings and the variant's each keep their user and password.
        u.Pick(T("Variants.Title"), T("Variants.Default"));
        u.TextOf(T("DataSource.User")).ShouldBe("root");
        u.Pick(T("Variants.Title"), "reader");
        (u.TextOf(T("DataSource.User")), editor.Password).ShouldBe((Reader, ReaderPassword));

        // Names are unique; a variant is renamed and removed (after a question).
        u.Click(T("Variants.Add"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the variant's name");
        u.AnswerPrompt(T("Variants.Default"));
        await Until(() => editor.Status == T("Variants.NameTaken"), "the refused name");
        u.Click(T("Variants.Add"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the variant's name");
        u.AnswerPrompt("spare");
        await Until(() => editor.EditedVariant?.Value == "spare", "the spare variant");
        u.Click(T("Variants.Rename"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the new name");
        u.AnswerPrompt("spare two");
        await Until(() => editor.EditedVariant?.Value == "spare two", "the renamed variant");
        u.Click(T("Variants.Use"));
        editor.ActiveVariant.ShouldBe("spare two");
        u.Click(T("Variants.Delete"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about the variant");
        u.Click("ConfirmNo");
        await Until(() => !h.ViewModel.Confirm.IsOpen, "the question to close");
        editor.VariantChoices.Count.ShouldBe(3);
        u.Click(T("Variants.Delete"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about the variant");
        u.Click("ConfirmYes");
        await Until(() => editor.VariantChoices.Count == 2, "the variant to go");
        editor.IsEditingVariant.ShouldBeFalse("the data source's own settings show again");
        editor.ActiveVariant.ShouldBeNull("the removed variant was the active one");

        // A form that does not build keeps showing what it shows.
        u.FillField(T("DataSource.Port"), "port");
        u.Pick(T("Variants.Title"), "reader");
        editor.IsEditingVariant.ShouldBeFalse();
        editor.StatusIsError.ShouldBeTrue();
        u.FillField(T("DataSource.Port"), my.Port.ToString(CultureInfo.InvariantCulture));
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.Find(source.Id)!;
        (saved.User, saved.ActiveVariant, saved.Variants.Single().User).ShouldBe(("root", null, Reader));
        h.Services.Secrets.Get(saved.SelfAndVariants()[1].SecretKey).ShouldBe(ReaderPassword);

        // The explorer switches the variant; the tree shows it, and the next console signs in as its user.
        (await CurrentUser(u, h)).ShouldStartWith("root@");
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.SwitchVariant"));
        h.ViewModel.Choice.Message.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Explorer.ChooseVariant", "My shop", T("Variants.Default")));
        u.Answer(h, "reader");
        await Until(() => h.Services.DataSources.Find(source.Id)!.ActiveVariant == "reader", "the switch");
        var node = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single();
        (node.HasVariant, node.Variant).ShouldBe((true, "reader"));
        node.ToolTip.ShouldContain("reader");
        h.Screenshot("connection-variants-tree");
        (await CurrentUser(u, h)).ShouldStartWith(Reader + "@");

        // Cancelling changes nothing; the default settings come back.
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.SwitchVariant"));
        u.Answer(h, T("Common.Cancel"));
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.SwitchVariant"));
        u.Answer(h, T("Variants.Default"));
        await Until(() => h.Services.DataSources.Find(source.Id)!.ActiveVariant is null, "the switch back");
        (await CurrentUser(u, h)).ShouldStartWith("root@");

        // Removing the variant forgets its password; a data source without variants says where to add them.
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.Edit"));
        editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        u.Pick(T("Variants.Title"), "reader");
        u.Click(T("Variants.Delete"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about the variant");
        u.Click("ConfirmYes");
        await Until(() => editor.VariantChoices.Count == 1, "the variant to go");
        u.Click(T("DataSource.Save"));
        h.Services.Secrets.Get(saved.SelfAndVariants()[1].SecretKey).ShouldBeNull();
        u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.SwitchVariant"));
        h.ViewModel.Choice.Message.ShouldBe(T("Explorer.NoVariants"));
        u.Answer(h, T("Common.Cancel"));
        await h.Services.Connections.DisconnectAllAsync();
    }
}
