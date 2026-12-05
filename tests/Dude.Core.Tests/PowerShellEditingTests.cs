using Dude.Core.Scripting;

namespace Dude.Core.Tests;

/// <summary>DUDE's own PowerShell lexer and the editing help built on it: folding, bracket matching, comments.</summary>
public class PowerShellEditingTests
{
    private static List<(PsTokenKind Kind, string Text)> Lex(string text) =>
        [.. PowerShellLexer.Tokenize(text).Select(t => (t.Kind, text.Substring(t.Start, t.Length)))];

    [Fact]
    [Feature("EDIT-0014")]
    public void Comments_strings_and_here_strings_are_single_tokens()
    {
        Lex("<# block\n comment #> # line\n# last").ShouldBe([(PsTokenKind.Comment, "<# block\n comment #>"), (PsTokenKind.Comment, "# line"), (PsTokenKind.Comment, "# last")]);
        Lex("<# never closed").ShouldBe([(PsTokenKind.Comment, "<# never closed")]);
        Lex("@'  \nit's $raw\n'@ x").ShouldBe([(PsTokenKind.String, "@'  \nit's $raw\n'@")]);
        Lex("@\"\nsay \"hi\"\n\"@").ShouldBe([(PsTokenKind.String, "@\"\nsay \"hi\"\n\"@")]);
        Lex("@'\nnever closed").ShouldBe([(PsTokenKind.String, "@'\nnever closed")]);

        // "@'" with text after it on its line, or with no line after it, is no here-string.
        Lex("@'x'").ShouldBe([(PsTokenKind.String, "'x'")]);
        Lex("@'").ShouldBe([(PsTokenKind.String, "'")]);
        Lex("'it''s' \"say `\"hi`\" \"\"x\"\"\" 'back`tick' \"open").ShouldBe(
        [
            (PsTokenKind.String, "'it''s'"), (PsTokenKind.String, "\"say `\"hi`\" \"\"x\"\"\""), (PsTokenKind.String, "'back`tick'"), (PsTokenKind.String, "\"open"),
        ]);
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void Variables_take_braces_scopes_specials_and_splatting()
    {
        Lex("${my var} ${open").ShouldBe([(PsTokenKind.Variable, "${my var}"), (PsTokenKind.Variable, "${open")]);
        Lex("$$ $? $^ $_ $env:PATH $a:b:c $a: @splat $ x").ShouldBe(
        [
            (PsTokenKind.Variable, "$$"), (PsTokenKind.Variable, "$?"), (PsTokenKind.Variable, "$^"), (PsTokenKind.Variable, "$_"),
            (PsTokenKind.Variable, "$env:PATH"), (PsTokenKind.Variable, "$a:b"), (PsTokenKind.Variable, "$a"), (PsTokenKind.Variable, "@splat"),
        ]);
        Lex("`$escaped").ShouldBe([]);
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void Brackets_types_operators_parameters_numbers_keywords_and_commands()
    {
        Lex("[int]$n").ShouldBe([(PsTokenKind.Bracket, "["), (PsTokenKind.Type, "int"), (PsTokenKind.Bracket, "]"), (PsTokenKind.Variable, "$n")]);
        Lex("x [System.IO.Path]::Combine").Select(t => t.Kind).ShouldBe([PsTokenKind.Bracket, PsTokenKind.Type, PsTokenKind.Bracket]);

        // Indexing is no type: after a name, ")", "]" or "}"; nor is "[" before anything but a letter.
        Lex("$a[i] f(1)[x] $b[1][y] @{}[k] [ int] [1]").Where(t => t.Kind == PsTokenKind.Type).ShouldBeEmpty();
        Lex("$a -eq 1 -cNotLike -Path -f").ShouldBe(
        [
            (PsTokenKind.Variable, "$a"), (PsTokenKind.Operator, "-eq"), (PsTokenKind.Number, "1"), (PsTokenKind.Operator, "-cNotLike"),
            (PsTokenKind.Parameter, "-Path"), (PsTokenKind.Operator, "-f"),
        ]);
        Lex("0x1F 1.5 10kb 1..3 -1").ShouldBe(
        [
            (PsTokenKind.Number, "0x1F"), (PsTokenKind.Number, "1.5"), (PsTokenKind.Number, "10kb"), (PsTokenKind.Number, "1"), (PsTokenKind.Number, "3"), (PsTokenKind.Number, "1"),
        ]);
        Lex("Function Get-ChildItem foreach a-b-c a-b.c plain trailing- System.IO").ShouldBe(
        [
            (PsTokenKind.Keyword, "Function"), (PsTokenKind.Command, "Get-ChildItem"), (PsTokenKind.Keyword, "foreach"),
        ]);
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void Script_blocks_comments_here_strings_and_regions_fold_when_they_span_lines()
    {
        var text = "#region Setup\nfunction F {\n  if ($x) { 1 }\n}\n#endregion\n<#\nhelp\n#>\n<# one #>\n@'\nhere\n'@\n'plain'\n#region\n{\n}\n#endregion\n#endregion\n# note\n}";
        var folds = PowerShellEditing.Folds(text, PowerShellLexer.Tokenize(text));
        folds.Select(f => (f.Label, text[f.Start..f.End])).ShouldBe(
        [
            ("Setup", "#region Setup\nfunction F {\n  if ($x) { 1 }\n}\n#endregion"),
            ("{…}", "{\n  if ($x) { 1 }\n}"),
            ("<#…#>", "<#\nhelp\n#>"),
            ("@'…", "@'\nhere\n'@"),
            ("#region", "#region\n{\n}\n#endregion"),
            ("{…}", "{\n}"),
        ]);
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void A_bracket_at_the_caret_finds_its_partner_outside_strings_and_comments()
    {
        var text = "if ($a[0]) { '(' } # )";
        var tokens = PowerShellLexer.Tokenize(text);
        PowerShellEditing.MatchingBracket(text, tokens, 3).ShouldBe((3, 9));
        PowerShellEditing.MatchingBracket(text, tokens, 10).ShouldBe((3, 9), "just after the closing bracket");
        PowerShellEditing.MatchingBracket(text, tokens, 6).ShouldBe((6, 8));
        PowerShellEditing.MatchingBracket(text, tokens, 18).ShouldBe((11, 17));
        PowerShellEditing.MatchingBracket(text, tokens, 1).ShouldBeNull();
        var open = "f((1)";
        PowerShellEditing.MatchingBracket(open, PowerShellLexer.Tokenize(open), 1).ShouldBeNull("no partner");
        PowerShellEditing.MatchingBracket("1)", PowerShellLexer.Tokenize("1)"), 1).ShouldBeNull("no partner before it");
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void Comment_toggling_comments_and_uncomments_whole_lines()
    {
        static string Apply(string text, int start, int end)
        {
            var edit = PowerShellEditing.ToggleComment(text, start, end);
            return text.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Text);
        }

        var text = "a\n    b\n\n  c\nd";
        Apply(text, 4, 12).ShouldBe("a\n  #   b\n\n  # c\nd");
        Apply("a\n  #   b\n\n  # c\nd", 12, 4).ShouldBe(text, "uncommented again, the selection given backwards");
        Apply("#x\n# y\n#z", 0, 7).ShouldBe("x\ny\n#z", "a selection ending at a line's start leaves that line");
        Apply(string.Empty, 0, 0).ShouldBe("# ");
        Apply("  \n", 0, 1).ShouldBe("#   \n");
        Apply("a\nb", 3, 3).ShouldBe("a\n# b");
        Apply("x", -5, 99).ShouldBe("# x");
        Apply("#", 0, 1).ShouldBeEmpty();
    }
}
