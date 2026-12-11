using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Insights dashboards: the built-in ones, JSON settings, hex colours and the bars of a chart.</summary>
public sealed class InsightsTests
{
    [Fact]
    public void The_built_in_dashboards_are_named_by_the_caller_and_round_trip_as_json()
    {
        var tabs = Insights.Default(key => "<" + key + ">");
        tabs.Select(t => t.ToString()).ShouldBe(["<server>", "<database>"]);
        tabs[0].Widgets.ShouldHaveSingleItem().Type.ShouldBe("count");
        tabs[1].Widgets.Select(w => (w.Name, w.Type, w.Database)).ShouldBe([("<slow-queries>", "table", true), ("<table-space>", "bar", true)]);
        tabs[1].Widgets[0].Query.ShouldContain("sys.query_store_runtime_stats");
        tabs[1].Widgets[1].Details.ShouldContain("sys.indexes");
        var json = Insights.Serialize(tabs);
        json.ShouldContain("\"widgets\": [");
        Insights.Parse(json).SelectMany(t => t.Widgets).Select(w => w.Query).ShouldBe(tabs.SelectMany(t => t.Widgets).Select(w => w.Query));
        Should.Throw<ArgumentNullException>(() => Insights.Default(null!));
    }

    [Fact]
    public void Settings_that_are_not_valid_say_why()
    {
        Insights.Parse("""[ { "name": "t", /* no widgets */ }, ]""").ShouldHaveSingleItem().Widgets.ShouldBeEmpty();
        Should.Throw<FormatException>(() => Insights.Parse("{")).InnerException.ShouldNotBeNull();
        Should.Throw<FormatException>(() => Insights.Parse("null")).Message.ShouldBe("The settings hold no dashboards.");
        Should.Throw<FormatException>(() => Insights.Parse("""[{"name":"t","widgets":[{"name":"w","query":" "}]}]""")).Message.ShouldBe("The widget \"w\" of \"t\" has no query.");
        Should.Throw<FormatException>(() => Insights.Parse("""[{"name":"t","widgets":[{"name":"w","query":"SELECT 1","type":"pie"}]}]""")).Message.ShouldContain("\"pie\"");
        Should.Throw<FormatException>(() => Insights.Parse("""[{"name":"t","widgets":[{"name":"w","query":"SELECT 1","colors":["#fff","red"]}]}]""")).Message.ShouldContain("\"red\"");
        Should.Throw<ArgumentNullException>(() => Insights.Parse(null!));
    }

    [Fact]
    public void Hex_colours_are_detected_and_widened()
    {
        Insights.Color("#abc").ShouldBe("#AABBCC");
        Insights.Color(" 12ab34 ").ShouldBe("#12AB34");
        Insights.Color("#80FF0000").ShouldBe("#80FF0000");
        Insights.Color("#12345").ShouldBeNull();
        Insights.Color("#ggg").ShouldBeNull();
        Insights.Color(null).ShouldBeNull();
    }

    [Fact]
    public void Bars_take_labels_values_and_colours_from_the_rows()
    {
        var bars = Insights.Bars(["name", "note", "mb", "Color"], [["a", "x", "10", "#0f0"], ["b", "y", "-5", "nope"], ["c", null, "2.5", null], [null, "z", "?", "#00f"]], ["#111", "#222"]);
        bars.Select(b => b.Label).ShouldBe(["a", "b", "c", ""]);
        bars.Select(b => b.Value).ShouldBe([10, -5, 2.5, 0]);
        bars.Select(b => b.Length).ShouldBe([1, 0.5, 0.25, 0]);
        bars.Select(b => b.Color).ShouldBe(["#00FF00", "#222222", "#111111", "#0000FF"]);
        bars[3].Text.ShouldBe("?");
        Insights.Bars(["n", "v"], [["a", "1"], ["b", null]], [])[1].Text.ShouldBeEmpty();
        Insights.Bars(["n", "v"], [["a", "1"]], []).ShouldHaveSingleItem().Color.ShouldBeNull();
        Insights.Bars(["n", "v"], [], []).ShouldBeEmpty();
        Insights.Bars(["n", "v"], [["a", "0"]], []).ShouldHaveSingleItem().Length.ShouldBe(0);
        Insights.Bars(["n", "t"], [["a", "x"]], []).ShouldBeEmpty();
        Insights.Bars(["n"], [["a"]], []).ShouldBeEmpty();
        Insights.Bars([], [], []).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => Insights.Bars(null!, [], []));
        Should.Throw<ArgumentNullException>(() => Insights.Bars([], null!, []));
        Should.Throw<ArgumentNullException>(() => Insights.Bars([], [], null!));
    }
}
