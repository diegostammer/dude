using Dude.Tools.Values;
using Shouldly;

namespace Dude.Tools.Tests;

public sealed class ValueTreeTests
{
    private static string Dump(TreeNode node, string indent = "") =>
        indent + node.Label + string.Concat(node.Children.Select(c => "\n" + Dump(c, indent + "  ")));

    [Fact]
    public void Json_reads_into_a_tree_of_keys_and_values()
    {
        Dump(ValueTree.FromJson("""{"a": [1, "x"], "b": {"c": null, "d": true}}""")!).ShouldBe("""
            $ {2}
              a [2]
                0: 1
                1: "x"
              b {2}
                c: null
                d: true
            """.ReplaceLineEndings("\n"));
        ValueTree.FromJson("not json").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ValueTree.FromJson(null!));
    }

    [Fact]
    public void Php_serialized_values_read_into_a_tree()
    {
        var php = """a:3:{i:0;s:6:"héllo";s:1:"k";a:2:{s:1:"n";N;s:1:"f";d:1.5;}i:1;O:8:"stdClass":1:{s:2:"ok";b:1;}}""";
        Dump(ValueTree.FromPhp(php)!).ShouldBe("""
            $ [3]
              0: "héllo"
              k [2]
                n: null
                f: 1.5
              1 (stdClass) {1}
                ok: true
            """.ReplaceLineEndings("\n"));
        ValueTree.FromPhp("b:0;")!.Label.ShouldBe("$: false");
        ValueTree.FromPhp("i:7;")!.Label.ShouldBe("$: 7");
        ValueTree.FromPhp("i:7;x").ShouldBeNull(); // trailing text
        ValueTree.FromPhp("s:9:\"ab\";").ShouldBeNull(); // length past the end
        ValueTree.FromPhp("s:2:\"ab';").ShouldBeNull(); // wrong closing quote
        ValueTree.FromPhp("x:1;").ShouldBeNull(); // unknown type
        ValueTree.FromPhp("C:1;").ShouldBeNull();
        ValueTree.FromPhp("z:1;").ShouldBeNull();
        ValueTree.FromPhp("e:1;").ShouldBeNull();
        ValueTree.FromPhp("N").ShouldBeNull(); // cut short
        ValueTree.FromPhp("").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ValueTree.FromPhp(null!));
    }
}
