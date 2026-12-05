using Dude.Tools.Values;
using Shouldly;

namespace Dude.Tools.Tests;

public sealed class HighlighterTests
{
    private static string Kinds(string text, CodeLanguage language) =>
        string.Join(" ", Highlighter.Tokens(text, language).Where(t => t.Kind != TokenKind.Text).Select(t => $"{t.Kind}:{t.Text}"));

    [Fact]
    public void The_language_is_detected_from_the_start_of_the_text()
    {
        Highlighter.Detect("  {\"a\": 1}").ShouldBe(CodeLanguage.Json);
        Highlighter.Detect("[1]").ShouldBe(CodeLanguage.Json);
        Highlighter.Detect("<!DOCTYPE html><p>").ShouldBe(CodeLanguage.Html);
        Highlighter.Detect("<HTML>").ShouldBe(CodeLanguage.Html);
        Highlighter.Detect("<r/>").ShouldBe(CodeLanguage.Xml);
        Highlighter.Detect("plain").ShouldBe(CodeLanguage.None);
        Should.Throw<ArgumentNullException>(() => Highlighter.Detect(null!));
    }

    [Fact]
    public void Json_xml_html_and_css_split_into_coloured_pieces()
    {
        Kinds("""{"a": "x\"y", "n": -1.5e3, "ok": true}""", CodeLanguage.Json)
            .ShouldBe("""Punctuation:{ Attribute:"a" Punctuation:: String:"x\"y" Punctuation:, Attribute:"n" Punctuation:: Number:-1.5e3 Punctuation:, Attribute:"ok" Punctuation:: Keyword:true Punctuation:}""");
        Kinds("""<!-- c --><a href="x" b='y'>t</a>""", CodeLanguage.Xml)
            .ShouldBe("""Comment:<!-- c --> Tag:<a Attribute:href String:"x" Attribute:b String:'y' Tag:> Tag:</a Tag:>""");
        Kinds("<!DOCTYPE html><br/>", CodeLanguage.Html).ShouldBe("Tag:<!DOCTYPE Tag:> Tag:<br Tag:/>");
        Kinds("""/* c */ .x { color: "red"; width: 10px }""", CodeLanguage.Css)
            .ShouldBe("""Comment:/* c */ Tag:.x Punctuation:{ Attribute:color Punctuation:: String:"red" Punctuation:; Attribute:width Punctuation:: Number:10px Punctuation:}""");
        string.Concat(Highlighter.Tokens("""<a x="1">text</a> tail""", CodeLanguage.Xml).Select(t => t.Text)).ShouldBe("""<a x="1">text</a> tail""");
        Highlighter.Tokens("plain", CodeLanguage.None).ShouldBe([new Token("plain", TokenKind.Text)]);
        Highlighter.Tokens("", CodeLanguage.Json).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => Highlighter.Tokens(null!, CodeLanguage.Json));
    }
}
