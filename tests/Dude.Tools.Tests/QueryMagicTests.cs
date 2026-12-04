using System.Globalization;
using Dude.Tools.Grid;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

public class QueryMagicTests
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    [Fact]
    public void Aliases_with_a_magic_are_parsed()
    {
        QueryMagic.Parse("url__format__link").ShouldBe(new QueryMagic("url", MagicKind.Link, []), new MagicComparer());
        QueryMagic.Parse("price__FORMAT__money__eur")!.Arguments.ShouldBe(["eur"]);
        QueryMagic.Parse("user__goto__public__users__id")!.Kind.ShouldBe(MagicKind.Goto);
        foreach (var plain in new[] { "url", "a__b", "url__format__nope", "__format__link", "a__format____x", "a__goto__a__b__c__d", "a__other__link" })
        {
            QueryMagic.Parse(plain).ShouldBeNull(plain);
        }

        Should.Throw<ArgumentNullException>(() => QueryMagic.Parse(null!));
    }

    [Fact]
    public void Goto_targets_tell_schemas_from_tables()
    {
        static bool IsSchema(string name) => name == "public";
        QueryMagic.Parse("u__goto__users")!.Target(IsSchema).ShouldBe((null, "users", null));
        QueryMagic.Parse("u__goto__public__users")!.Target(IsSchema).ShouldBe(("public", "users", null));
        QueryMagic.Parse("u__goto__products__user_id")!.Target(IsSchema).ShouldBe((null, "products", "user_id"));
        QueryMagic.Parse("u__goto__s__products__user_id")!.Target(IsSchema).ShouldBe(("s", "products", "user_id"));
        Should.Throw<ArgumentNullException>(() => QueryMagic.Parse("u__goto__users")!.Target(null!));
    }

    [Fact]
    public void Values_are_shown_the_magic_way()
    {
        string? Show(string alias, object? value, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? enums = null) => QueryMagic.Parse(alias)!.Text(value, En, enums);
        Show("a__format__link", null).ShouldBeNull();
        Show("a__format__link", "https://x.org").ShouldBe("https://x.org");
        Show("a__format__check", true).ShouldBe("✓");
        Show("a__format__check", false).ShouldBe("✗");
        Show("a__format__check", 1).ShouldBe("✓");
        Show("a__format__check", "0").ShouldBe("✗");
        Show("a__format__check", "maybe").ShouldBe("maybe");
        Show("a__format__money", 12.5m).ShouldBe("$12.50");
        Show("a__format__money__eur", 3).ShouldBe("€3.00");
        Show("a__format__money__xyz", 3).ShouldBe("XYZ3.00");
        Show("a__format__progress", 42).ShouldBe((0.42).ToString("P0", En));
        Show("a__format__progress__10", 4).ShouldBe("4 / 10");
        Show("a__format__stars", 3.6).ShouldBe("★★★★☆");
        Show("a__format__stars__3", 9).ShouldBe("★★★");
        Show("a__format__stars", -1).ShouldBe("☆☆☆☆☆");
        foreach (var magic in new[] { "money", "progress", "stars" })
        {
            Show("a__format__" + magic, "lots").ShouldBe("lots");
        }

        Show("a__format__unixtime__iso", 1).ShouldBe("1970-01-01T00:00:01.000Z");
        Show("a__format__unixtime__ms__iso", 1500L).ShouldBe("1970-01-01T00:00:01.500Z");
        Show("a__format__unixtime__us__iso", 2_000_000).ShouldBe("1970-01-01T00:00:02.000Z");
        Show("a__format__unixtime__ns__iso", 3_000_000_000d).ShouldBe("1970-01-01T00:00:03.000Z");
        Show("a__format__unixtime__utc", 0).ShouldBe("01/01/1970 00:00:00");
        Show("a__format__unixtime", 0).ShouldBe(DateTimeOffset.UnixEpoch.LocalDateTime.ToString("G", En));
        Show("a__format__unixtime", DateTime.MinValue).ShouldBe(Convert.ToString(DateTime.MinValue, CultureInfo.InvariantCulture));
        var enums = QueryMagic.ReadEnums("""[{ "name": "status", "variants": [{ "id": "1", "value": "Open" }, { "id": 2, "value": "Closed" }, { "id": 2, "value": "again" }, { "id": 3 }, 5] }, { "name": "x" }, { "name": null, "variants": [] }, 7]""");
        Show("a__format__enum__status", 1, enums).ShouldBe("Open");
        Show("a__format__enum__STATUS", 2, enums).ShouldBe("Closed");
        Show("a__format__enum__status", 3, enums).ShouldBe("3");
        Show("a__format__enum__other", 1, enums).ShouldBe("1");
        Show("a__format__enum__status", 1).ShouldBe("1");
        Show("a__format__enum", 1, enums).ShouldBe("1");
        enums[string.Empty].ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => QueryMagic.Parse("a__format__link")!.Text(1, null!));
        Should.Throw<ArgumentNullException>(() => QueryMagic.ReadEnums(null!));
    }

    [Fact]
    public void Progress_and_stars_have_a_maximum_and_a_fraction()
    {
        QueryMagic.Parse("a__format__progress")!.Maximum.ShouldBe(100);
        QueryMagic.Parse("a__format__progress__0")!.Maximum.ShouldBe(100);
        QueryMagic.Parse("a__format__stars__x")!.Maximum.ShouldBe(5);
        QueryMagic.Parse("a__format__link")!.Maximum.ShouldBe(0);
        var progress = QueryMagic.Parse("a__format__progress__50")!;
        progress.Fraction(25).ShouldBe(0.5);
        progress.Fraction(500).ShouldBe(1);
        progress.Fraction("x").ShouldBeNull();
        progress.Fraction(null).ShouldBeNull();
        progress.Fraction(new object()).ShouldBeNull();
        QueryMagic.Parse("a__format__link")!.Fraction(1).ShouldBeNull();
    }

    [Fact]
    public void Fixed_width_and_xml_files_are_read()
    {
        var fixedWidth = TabularReaders.ReadFixedWidth("id    name\r\n1     Ada\n\n2\n3     Grace Hopper", [0, 6]);
        fixedWidth.Columns.ShouldBe(["id", "name"]);
        fixedWidth.Rows.Select(r => r[1]).ShouldBe(["Ada", null, "Grace Hopper"]);
        var headless = TabularReaders.ReadFixedWidth("ab\n  cd", [0, 2], header: false);
        headless.Columns.ShouldBe(["column1", "column2"]);
        headless.Rows[1].ShouldBe([null, "cd"]);
        TabularReaders.ReadFixedWidth(" \nx", [0, 3]).Columns.ShouldBe(["x", "column2"]);
        TabularReaders.ReadFixedWidth("", [0]).Rows.ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => TabularReaders.ReadFixedWidth("x", []));
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadFixedWidth(null!, [0]));
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadFixedWidth("x", null!));

        var xml = TabularReaders.ReadXml("<rows><row><id>1</id><name>Ada</name></row><row><id>2</id><name/><extra>x</extra></row><row id=\"3\" name=\"Linus\" /></rows>");
        xml.Columns.ShouldBe(["id", "name", "extra"]);
        xml.Rows.Select(r => r[1]).ShouldBe(["Ada", null, "Linus"]);
        xml.Rows[0][2].ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadXml(null!));
    }

    private sealed class MagicComparer : IEqualityComparer<QueryMagic?>
    {
        public bool Equals(QueryMagic? x, QueryMagic? y) => x is not null && y is not null && x.Column == y.Column && x.Kind == y.Kind && x.Arguments.SequenceEqual(y.Arguments);

        public int GetHashCode(QueryMagic? obj) => 0;
    }
}
