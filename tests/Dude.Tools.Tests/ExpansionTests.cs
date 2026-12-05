using Dude.Tools.Values;
using Shouldly;

namespace Dude.Tools.Tests;

public sealed class ExpansionTests
{
    [Fact]
    public void Arrays_json_and_composite_values_split_into_keyed_parts()
    {
        object?[] values = [new[] { 1, 2 }, new[] { 3, 4, 5 }, null, new byte[] { 1 }, 7];
        Expansion.Keys(values).ShouldBe(["[1]", "[2]", "[3]"]);
        Expansion.Part(values[1], "[3]").ShouldBe(5);
        Expansion.Part(values[0], "[3]").ShouldBeNull();
        Expansion.Part(values[0], "x").ShouldBeNull();

        object?[] json = ["""{"a": 1, "b": "x"}""", """{"c": null, "a": {"d": true}}""", "[1, \"two\"]", "{bad", "[]", "\"s\"", "plain"];
        Expansion.Keys(json).ShouldBe([".a", ".b", ".c", "[1]", "[2]"]);
        Expansion.Part(json[0], ".a").ShouldBe("1");
        Expansion.Part(json[0], ".b").ShouldBe("x");
        Expansion.Part(json[0], ".z").ShouldBeNull();
        Expansion.Part(json[1], ".c").ShouldBeNull();
        Expansion.Part(json[1], ".a").ShouldBe("""{"d": true}""");
        Expansion.Part(json[2], "[2]").ShouldBe("two");
        Expansion.Part(json[2], "[3]").ShouldBeNull();
        Expansion.Part(json[2], ".a").ShouldBeNull();
        Expansion.Part(json[0], "[1]").ShouldBeNull();
        Expansion.Part(json[3], ".a").ShouldBeNull();

        object?[] rows = ["(1,\"a b\",)", "(2,\"say \"\"hi\"\" \\\\ x\",\"\")", "()", "(x"];
        Expansion.Keys(rows).ShouldBe(["(1)", "(2)", "(3)"]);
        Expansion.Part(rows[0], "(2)").ShouldBe("a b");
        Expansion.Part(rows[0], "(3)").ShouldBeNull();
        Expansion.Part(rows[1], "(2)").ShouldBe("say \"hi\" \\ x");
        Expansion.Part(rows[1], "(3)").ShouldBe(string.Empty);
        Expansion.Part(rows[0], "(4)").ShouldBeNull();
        Expansion.Part(rows[0], "(0)").ShouldBeNull();
        Expansion.Part(rows[0], "(a)").ShouldBeNull();
        Expansion.Part(rows[3], "(1)").ShouldBeNull();
        Expansion.Part("(1,2)", "(2)").ShouldBe("2");
        Expansion.Part("(\"q\")", "(1)").ShouldBe("q");
        Expansion.Part(new byte[] { 1 }, "[1]").ShouldBeNull();
        Expansion.Part("(,x)", "(1)").ShouldBeNull();
        Expansion.Part("(\"\",x)", "(1)").ShouldBe(string.Empty);
        Expansion.Part("plain", "(1)").ShouldBeNull();
        Expansion.Part(5, "(1)").ShouldBeNull();
        var record = new Dude.Sdk.Sessions.UnreadableValue("addr", "(Paris,75000)", "no mapping");
        Expansion.Keys([record]).ShouldBe(["(1)", "(2)"]);
        Expansion.Part(record, "(2)").ShouldBe("75000");

        Expansion.Keys([new int[40]]).Count.ShouldBe(30);
        Expansion.Keys([new int[3], new int[5]], limit: 4).ShouldBe(["[1]", "[2]", "[3]", "[4]"]);
        Should.Throw<ArgumentNullException>(() => Expansion.Keys(null!));
        Should.Throw<ArgumentNullException>(() => Expansion.Part(1, null!));
    }
}
