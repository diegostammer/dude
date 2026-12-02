using Dude.Core.Commands;
using Dude.Core.Search;

namespace Dude.Core.Tests;

public class SearchTests
{
    [Fact]
    [Feature("UIUX-0029")]
    public void Fuzzy_matcher_scores_subsequences()
    {
        FuzzyMatcher.Score(string.Empty, "anything").ShouldBe(0);
        FuzzyMatcher.Score("zz", "Open settings").ShouldBeNull();
        var prefix = FuzzyMatcher.Score("open", "Open settings").ShouldNotBeNull();
        var scattered = FuzzyMatcher.Score("ose", "Open settings").ShouldNotBeNull();
        prefix.ShouldBeGreaterThan(scattered);
        FuzzyMatcher.Score("os", "Open Settings").ShouldNotBeNull().ShouldBeGreaterThan(FuzzyMatcher.Score("os", "Opens").ShouldNotBeNull());
        FuzzyMatcher.Score("cp", "commandPalette").ShouldNotBeNull();
        FuzzyMatcher.Score("open set", "Open settings").ShouldNotBeNull();
        Should.Throw<ArgumentNullException>(() => FuzzyMatcher.Score(null!, "x"));
        Should.Throw<ArgumentNullException>(() => FuzzyMatcher.Score("x", null!));
    }

    [Theory]
    [InlineData("1+2*3", 7)]
    [InlineData("(1+2)*3", 9)]
    [InlineData("2^3^2", 512)]
    [InlineData("-3+5", 2)]
    [InlineData("10 % 4", 2)]
    [InlineData("7/2", 3.5)]
    [InlineData(" 2 * ( 3 + 4 ) ", 14)]
    [InlineData("--2+1", 3)]
    [InlineData("10-4-3", 3)]
    public void Calculator_evaluates(string expression, double expected)
    {
        Calculator.TryEvaluate(expression, out var value).ShouldBeTrue();
        value.ShouldBe((decimal)expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("42")]
    [InlineData("1/0")]
    [InlineData("(1+2")]
    [InlineData("1+2)")]
    [InlineData("1+abc")]
    [InlineData("10^1000")]
    public void Calculator_rejects(string expression) => Calculator.TryEvaluate(expression, out _).ShouldBeFalse();

    [Fact]
    public void Calculator_formats_without_trailing_zeros() => Calculator.Format(3.5000m).ShouldBe("3.5");

    [Fact]
    [Feature("UIUX-0018", "UIUX-0021", "UIUX-0060", "UIUX-0118", "UIUX-0010", "UIUX-0128")]
    public void Search_everywhere_finds_actions_with_shortcuts()
    {
        var registry = new CommandRegistry();
        var ran = false;
        registry.Register(new CommandDefinition(CommandIds.OpenSettings, "Open Settings", "Application", () => ran = true)
        {
            Keywords = ["preferences"],
        });
        registry.Register(new CommandDefinition("x.preview", "Preview thing", "Lab", () => { }) { IsPreview = true });
        var preview = false;
        var search = new SearchEverywhere([new CommandSearchProvider(registry, () => new Keymap(KeymapPresets.Default), () => preview)]);

        var hit = search.Search("prefs").Single();
        hit.Kind.ShouldBe(SearchResultKind.Action);
        hit.Title.ShouldBe("Open Settings");
        hit.Detail.ShouldBe("Application");
        hit.Shortcut.ShouldBe("Ctrl+Comma");
        hit.Activate();
        ran.ShouldBeTrue();

        search.Search("preview thing").ShouldBeEmpty();
        preview = true;
        search.Search("preview thing").ShouldHaveSingleItem();
        search.Search("qqqq").ShouldBeEmpty();
    }

    [Fact]
    [Feature("UIUX-0020")]
    public void Search_everywhere_evaluates_math_and_copies_the_result()
    {
        string? copied = null;
        var search = new SearchEverywhere([new CalculatorSearchProvider(t => copied = t)]);
        var result = search.Search("6*7").Single();
        result.Kind.ShouldBe(SearchResultKind.Calculation);
        result.Title.ShouldBe("= 42");
        result.Activate();
        copied.ShouldBe("42");
        search.Search("hello").ShouldBeEmpty();
    }

    [Fact]
    [Feature("UIUX-0029", "UIUX-0120")]
    public void Settings_search_finds_options_by_title_or_page()
    {
        var opened = string.Empty;
        var entries = new[]
        {
            new SettingsEntry("Theme", "Appearance", () => opened = "theme"),
            new SettingsEntry("Proxy", "Network", () => opened = "proxy"),
        };
        var search = new SearchEverywhere([]);
        search.Add(new SettingsSearchProvider(() => entries));
        search.Search("theme").Single().Activate();
        opened.ShouldBe("theme");
        search.Search("network proxy").Single().Detail.ShouldBe("Network");
    }

    [Fact]
    public void Results_are_filtered_ordered_and_limited()
    {
        var registry = new CommandRegistry();
        for (var i = 0; i < 5; i++)
        {
            registry.Register(new CommandDefinition($"c{i}", $"Command {i}", "C", () => { }));
        }

        var search = new SearchEverywhere([
            new CommandSearchProvider(registry, () => new Keymap(KeymapPresets.Default), () => false),
            new CalculatorSearchProvider(_ => { }),
        ]);
        search.Search("command", limit: 3).Count.ShouldBe(3);
        search.Search("1+1").First().Kind.ShouldBe(SearchResultKind.Calculation);
        search.Search("command", SearchResultKind.Setting).ShouldBeEmpty();
        search.Search("command").Select(r => r.Title).ShouldBe(["Command 0", "Command 1", "Command 2", "Command 3", "Command 4"]);
    }
}
