using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class FileAssociationsTests
{
    [Fact]
    [Feature("EDIT-0216")]
    public void Associations_are_read_written_and_looked_up_by_extension()
    {
        var map = FileAssociations.Parse("*.PRC = sql\r\n.dat=table\nbad\n.x = sheet\n = text\n.y = 7");
        map.ShouldBe(new Dictionary<string, FileEditorKind> { ["prc"] = FileEditorKind.Sql, ["dat"] = FileEditorKind.Table }, ignoreOrder: true);
        FileAssociations.Format(map).ShouldBe(".dat = table" + Environment.NewLine + ".prc = sql");
        FileAssociations.For(map, "/a/b/Orders.PRC").ShouldBe(FileEditorKind.Sql);
        FileAssociations.For(map, "/a/b/readme").ShouldBeNull();
        FileAssociations.For(map, "/a/b/x.sql").ShouldBeNull();
        FileAssociations.Key(" .Md ").ShouldBe("md");
        Should.Throw<ArgumentNullException>(() => FileAssociations.Key(null!));
        Should.Throw<ArgumentNullException>(() => FileAssociations.For(null!, "x"));
        Should.Throw<ArgumentNullException>(() => FileAssociations.For(map, null!));
        Should.Throw<ArgumentNullException>(() => FileAssociations.Parse(null!));
        Should.Throw<ArgumentNullException>(() => FileAssociations.Format(null!));
    }
}
