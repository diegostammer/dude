using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// File extensions mapped to editors in Settings: a .prc file opens as SQL, .dat as a table, .notes as Markdown and .sql
/// as plain text; lines that are not associations are left out.
/// </summary>
public sealed class FileAssociationUiTests
{
    private static string NewFile(Harness h, string name, string text)
    {
        var file = Path.Combine(h.Root, name);
        File.WriteAllText(file, text);
        return file;
    }

    private static void OpenFile(User u, string path)
    {
        u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.SelectAllAndType(path);
        u.Press(PhysicalKey.Enter);
    }

    [AvaloniaFact]
    [Feature("EDIT-0216")]
    public void Extensions_open_in_the_editor_the_user_chose()
    {
        using var h = new Harness();
        var u = new User(h);
        var prc = NewFile(h, "orders.prc", "select 1;");
        var dat = NewFile(h, "rows.dat", "a;b\n1;2\n");
        var notes = NewFile(h, "todo.notes", "# Todo");
        var sql = NewFile(h, "plain.sql", "select 2;");

        // Before: DUDE's own choice by extension.
        OpenFile(u, prc);
        var before = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        (before.IsSql, before.IsMarkdown).ShouldBe((false, false));
        OpenFile(u, sql);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().IsSql.ShouldBeTrue();
        foreach (var markdown in new[] { NewFile(h, "readme.md", "# Read"), NewFile(h, "guide.markdown", "# Guide") })
        {
            OpenFile(u, markdown);
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().IsMarkdown.ShouldBeTrue();
        }

        OpenFile(u, NewFile(h, "rows.csv", "a,b\n1,2\n"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CsvTableViewModel>();
        OpenFile(u, NewFile(h, "shop.xml", "<shop/>"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<XmlEditorViewModel>();
        OpenFile(u, Path.Combine(h.Root, "gone.xml"));
        h.Services.Notifications.History.ShouldContain(n => n.Message == Localization.Loc.Instance.Format("File.NotFound", Path.Combine(h.Root, "gone.xml")));
        u.RunCommand("Cmd.NewFile");
        var untitled = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        (untitled.Path, untitled.IsSql, untitled.IsMarkdown).ShouldBe((null, true, false), "a new file is SQL");
        h.ViewModel.Factory.CloseAllTabs();

        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.TypeInto(u.Find<TextBox>(T("Settings.FileAssociations")), "*.PRC = sql\n.dat = Table\nnotes = markdown\n.sql = text\nnot an association\n.x = spreadsheet\n = sql");
        u.Press(PhysicalKey.Tab);
        h.Services.Settings.Current.Text.FileAssociations.ShouldBe(new Dictionary<string, FileEditorKind>
        {
            ["prc"] = FileEditorKind.Sql,
            ["dat"] = FileEditorKind.Table,
            ["notes"] = FileEditorKind.Markdown,
            ["sql"] = FileEditorKind.Text,
        }, ignoreOrder: true);
        u.Find<TextBox>(T("Settings.FileAssociations")).Text.ShouldBe(string.Join(Environment.NewLine, ".dat = table", ".notes = markdown", ".prc = sql", ".sql = text"));

        OpenFile(u, prc);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().IsSql.ShouldBeTrue();
        u.Find<Button>(T("File.Format")).IsEffectivelyVisible.ShouldBeTrue();

        OpenFile(u, dat);
        var table = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CsvTableViewModel>();
        table.Columns.ShouldBe(["a", "b"]);

        OpenFile(u, notes);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().IsMarkdown.ShouldBeTrue();

        OpenFile(u, sql);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().IsSql.ShouldBeFalse();
        OpenFile(u, NewFile(h, "plain.md", "# Plain"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().IsMarkdown.ShouldBeTrue("no association: by extension");

        // No associations at all.
        h.ViewModel.Settings.FileAssociations = null!;
        h.Services.Settings.Current.Text.FileAssociations.ShouldBeEmpty();
    }
}
