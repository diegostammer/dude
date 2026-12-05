using Dude.Core.Connections;
using Dude.Core.Files;

namespace Dude.Core.Tests;

/// <summary>Exporting scripts to a folder, where a SQL bookmark runs, and the data source's own watermark.</summary>
public class ScriptExportTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Script(string folder, string name, string text)
    {
        var path = _dir.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    [Feature("EDIT-0096")]
    public async Task Scripts_are_copied_to_a_folder_and_taken_names_are_overwritten_kept_both_or_skipped()
    {
        var a = Script("src", "a.sql", "select 'a';");
        var b = Script("src", "b.sql", "select 'b';");
        var c = Script("src", "c.sql", "select 'c';");
        var target = _dir.Combine("out", "new");
        List<string> asked = [];
        Task<ExportClash> Never(string name)
        {
            asked.Add(name);
            return Task.FromResult(ExportClash.Skip);
        }

        // A new folder is made; the same script twice is exported once.
        var first = await ScriptExport.ExportAsync([a, b, a], target, Never);
        first.Exported.ShouldBe([Path.Combine(target, "a.sql"), Path.Combine(target, "b.sql")]);
        first.Skipped.ShouldBeEmpty();
        first.Failed.ShouldBeEmpty();
        asked.ShouldBeEmpty();
        File.ReadAllText(Path.Combine(target, "b.sql")).ShouldBe("select 'b';");

        // Taken names: overwrite, keep both (a free numbered name), skip.
        File.WriteAllText(a, "select 'a2';");
        File.WriteAllText(b, "select 'b2';");
        File.WriteAllText(Path.Combine(target, "c.sql"), "theirs");
        var answers = new Dictionary<string, ExportClash> { ["a.sql"] = ExportClash.Overwrite, ["b.sql"] = ExportClash.KeepBoth, ["c.sql"] = ExportClash.Skip };
        var second = await ScriptExport.ExportAsync([a, b, c], target, name => Task.FromResult(answers[name]));
        File.ReadAllText(Path.Combine(target, "a.sql")).ShouldBe("select 'a2';");
        File.ReadAllText(Path.Combine(target, "b.sql")).ShouldBe("select 'b';");
        File.ReadAllText(Path.Combine(target, "b (2).sql")).ShouldBe("select 'b2';");
        File.ReadAllText(Path.Combine(target, "c.sql")).ShouldBe("theirs");
        second.Exported.Count.ShouldBe(2);
        second.Skipped.ShouldBe([c]);

        // Unsaved text is written instead of the file when the writer gives a way to.
        var third = await ScriptExport.ExportAsync([a], _dir.Combine("out", "unsaved"), Never, path => path == a ? destination => File.WriteAllText(destination, "typed") : null);
        File.ReadAllText(third.Exported.Single()).ShouldBe("typed");
        (await ScriptExport.ExportAsync([b], _dir.Combine("out", "unsaved"), Never, _ => null)).Exported.ShouldHaveSingleItem();

        // Exported over itself: nothing is copied (nor written), the script counts as exported.
        var written = false;
        var self = await ScriptExport.ExportAsync([a], Path.GetDirectoryName(a)!, _ => Task.FromResult(ExportClash.Overwrite), _ => _ => written = true);
        self.Exported.ShouldBe([a]);
        written.ShouldBeFalse();
        File.ReadAllText(a).ShouldBe("select 'a2';");

        // A failure (a folder holds the name) is reported and the rest goes on.
        var blocked = _dir.Combine("out", "blocked");
        Directory.CreateDirectory(Path.Combine(blocked, "a.sql"));
        var failing = await ScriptExport.ExportAsync([a, b], blocked, Never);
        failing.Failed.Single().Script.ShouldBe(a);
        failing.Failed.Single().Error.ShouldNotBeEmpty();
        failing.Exported.ShouldBe([Path.Combine(blocked, "b.sql")]);

        await Should.ThrowAsync<ArgumentNullException>(() => ScriptExport.ExportAsync(null!, target, Never));
        await Should.ThrowAsync<ArgumentException>(() => ScriptExport.ExportAsync([a], " ", Never));
        await Should.ThrowAsync<ArgumentNullException>(() => ScriptExport.ExportAsync([a], target, null!));
    }

    [Fact]
    [Feature("EDIT-0096")]
    public void A_free_name_skips_files_and_folders_already_there()
    {
        var path = Script("free", "report.sql", string.Empty);
        ScriptExport.FreeName(path).ShouldBe(_dir.Combine("free", "report (2).sql"));
        File.WriteAllText(_dir.Combine("free", "report (2).sql"), string.Empty);
        Directory.CreateDirectory(_dir.Combine("free", "report (3).sql"));
        ScriptExport.FreeName(path).ShouldBe(_dir.Combine("free", "report (4).sql"));
        ScriptExport.FreeName(_dir.Combine("free", "notes")).ShouldBe(_dir.Combine("free", "notes (2)"));
        Should.Throw<ArgumentException>(() => ScriptExport.FreeName(" "));
    }

    [Fact]
    [Feature("EDIT-0126")]
    public void A_bookmark_header_says_where_it_runs()
    {
        FrontMatter.Parse("/*---\ndatasource: Shop\ndatabase: archive\nschema: ledger\n---*/\nselect 1;").Location.ShouldBe("Shop · archive · ledger");
        FrontMatter.Parse("/*---\ndatasource: Shop\nschema: \ntitle: x\n---*/").Location.ShouldBe("Shop");
        FrontMatter.Parse("/*---\nschema: sales\n---*/").Location.ShouldBe("sales");
        FrontMatter.Parse("/*---\ntitle: only a title\n---*/").Location.ShouldBeNull();
        FrontMatter.Empty.Location.ShouldBeNull();
    }

    [Fact]
    [Feature("ADMN-0043")]
    public void A_data_source_watermark_wins_over_its_type_field_by_field()
    {
        List<ConnectionType> types = [new() { Name = "Staging", Color = "#123456", Watermark = true, WatermarkText = "STAGE", WatermarkSize = 60, WatermarkColor = "#ABCDEF" }];
        var plain = new DataSource { Name = "dev", ConnectionType = ConnectionTypes.Development };
        var staging = plain with { ConnectionType = "Staging" };

        // The type's watermark, or none.
        ConnectionTypes.WatermarkOf(plain, types).ShouldBeNull();
        ConnectionTypes.WatermarkOf(staging, types).ShouldBe(new WatermarkLook("STAGE", 60, "#ABCDEF"));
        ConnectionTypes.WatermarkOf(plain with { ConnectionType = ConnectionTypes.Production }).ShouldBe(new WatermarkLook(ConnectionTypes.Production, 44, "#F85149"));

        // The data source's own: shown where the type shows none, hidden where it shows one, its fields over the type's.
        ConnectionTypes.WatermarkOf(plain with { Watermark = new WatermarkOverride() }, types).ShouldBe(new WatermarkLook(ConnectionTypes.Development, 44, "#3FB950"));
        ConnectionTypes.WatermarkOf(staging with { Watermark = new WatermarkOverride { Show = false, Text = "ignored" } }, types).ShouldBeNull();
        ConnectionTypes.WatermarkOf(staging with { Watermark = new WatermarkOverride { Text = "CUSTOMERS", Size = 30, Color = "#00FF00" } }, types)
            .ShouldBe(new WatermarkLook("CUSTOMERS", 30, "#00FF00"));
        ConnectionTypes.WatermarkOf(staging with { Watermark = new WatermarkOverride { Size = 20 } }, types).ShouldBe(new WatermarkLook("STAGE", 20, "#ABCDEF"));
        Should.Throw<ArgumentNullException>(() => ConnectionTypes.WatermarkOf(null!));
    }

    [Fact]
    [Feature("ADMN-0043")]
    public void The_watermark_is_saved_exported_and_imported_with_the_data_source()
    {
        var store = new DataSourceStore(_dir.Combine("data-sources.json"));
        var own = new WatermarkOverride { Text = "CUSTOMERS", Size = 30, Color = "#00FF00" };
        var source = store.Save(new DataSource { Name = "crm", Watermark = own });
        new DataSourceStore(_dir.Combine("data-sources.json")).Find(source.Id)!.Watermark.ShouldBe(own);

        var text = store.ExportText([source.Id]);
        var imported = new DataSourceStore(_dir.Combine("other.json")).ImportText(text).Single();
        imported.Watermark.ShouldBe(own);
    }
}
