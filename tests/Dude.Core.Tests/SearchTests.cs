using Dude.Core.Commands;
using Dude.Core.Connections;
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

    [Fact]
    [Feature("UIUX-0018", "UIUX-0019")]
    public void Items_are_found_by_title_detail_or_keyword()
    {
        var opened = new List<string>();
        var items = new[]
        {
            new SearchItem("orders", "Table · sales", () => opened.Add("orders")) { Keywords = ["purchases"] },
            new SearchItem("customers", "Table · sales", () => opened.Add("customers")),
        };
        var search = new SearchEverywhere([new ItemSearchProvider(SearchResultKind.DatabaseObject, () => items)]);
        search.Search("ordrs").Single().Title.ShouldBe("orders");
        search.Search("purchases").Single().Activate();
        opened.ShouldBe(["orders"]);
        search.Search("sales").Count.ShouldBe(2);
        search.Search("sales").ShouldAllBe(r => r.Kind == SearchResultKind.DatabaseObject);
        search.Search("zzz").ShouldBeEmpty();
    }

    [Fact]
    [Feature("UIUX-0018")]
    public void Data_sources_are_found_by_name_or_any_field()
    {
        using var dir = new TempDir();
        var store = new DataSourceStore(dir.Combine("ds.json"));
        var shop = store.Save(new DataSource { Name = "Shop", Host = "db1", Database = "shop" });
        store.Save(new DataSource { Name = "Crm", Host = "crm.internal", Comment = "customer data" });
        var opened = new List<DataSource>();
        var search = new SearchEverywhere([new DataSourceSearchProvider(store, opened.Add)]);
        var hit = search.Search("shp").Single();
        hit.Kind.ShouldBe(SearchResultKind.DataSource);
        hit.Detail.ShouldBe("shop@db1");
        hit.Activate();
        opened.Single().Id.ShouldBe(shop.Id);
        var byComment = search.Search("customer").Single();
        byComment.Title.ShouldBe("Crm");
        byComment.Detail.ShouldBe("crm.internal");
        byComment.Score.ShouldBe(0);
        search.Search("nothing like it").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => new DataSourceSearchProvider(store, _ => { }).Search(null!).ToList());
    }

    [Fact]
    [Feature("EXPL-0088")]
    public void Results_carry_a_preview_of_what_was_found()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDefinition(CommandIds.ZoomIn, "Zoom in", "View", () => { }));
        registry.Register(new CommandDefinition("x.none", "No keys", "View", () => { }));
        var commands = new CommandSearchProvider(registry, () => new Keymap(KeymapPresets.Default), () => false);
        commands.Search("zoom in").Single().Preview!().ShouldBe($"View: Zoom in{Environment.NewLine}Ctrl+Plus{Environment.NewLine}{CommandIds.ZoomIn}");
        commands.Search("no keys").Single().Preview!().ShouldBe($"View: No keys{Environment.NewLine}x.none");
        new SettingsSearchProvider(() => [new SettingsEntry("Proxy", "Network", () => { })]).Search("proxy").Single().Preview!().ShouldBe("Network → Proxy");
        new ItemSearchProvider(SearchResultKind.File, () => [new SearchItem("a.sql", "/x/a.sql", () => { }) { Preview = () => "select 1;" }])
            .Search("a").Single().Preview!().ShouldBe("select 1;");

        using var dir = new TempDir();
        var store = new DataSourceStore(dir.Combine("ds.json"));
        store.Save(new DataSource { Name = "Shop", Host = "db1", Port = 5433, Database = "shop", User = "ada", Folder = "Clients", Comment = "main" });
        store.Save(new DataSource { Name = "Bare", Host = "db2" });
        var sources = new DataSourceSearchProvider(store, _ => { });
        sources.Search("shop").Single().Preview!().ShouldBe(string.Join(Environment.NewLine, "Shop", "postgresql://db1:5433/shop", "ada", "Clients", "main"));
        sources.Search("bare").Single().Preview!().ShouldBe(string.Join(Environment.NewLine, "Bare", "postgresql://db2/"));
    }
}
