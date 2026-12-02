using Dude.Core.Commands;

namespace Dude.Core.Tests;

public class CommandTests
{
    [Fact]
    public void Registry_registers_finds_and_executes()
    {
        var registry = new CommandRegistry();
        var ran = 0;
        CommandDefinition? executed = null;
        registry.Executed += (_, c) => executed = c;
        var command = new CommandDefinition("x.run", "Run", "Test", () => ran++);
        registry.Register(command);
        registry.All.ShouldContain(command);
        registry.Find("x.run").ShouldBe(command);
        registry.Find("nope").ShouldBeNull();
        registry.TryExecute("x.run").ShouldBeTrue();
        ran.ShouldBe(1);
        executed.ShouldBe(command);
        registry.TryExecute("nope").ShouldBeFalse();
    }

    [Fact]
    public void Disabled_command_does_not_run()
    {
        var registry = new CommandRegistry();
        var ran = false;
        registry.Register(new CommandDefinition("x", "X", "T", () => ran = true) { CanExecute = () => false });
        registry.TryExecute("x").ShouldBeFalse();
        ran.ShouldBeFalse();
    }

    [Fact]
    public void Duplicate_and_null_registrations_are_rejected()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDefinition("x", "X", "T", () => { }));
        Should.Throw<InvalidOperationException>(() => registry.Register(new CommandDefinition("x", "Y", "T", () => { })));
        Should.Throw<ArgumentNullException>(() => registry.Register(null!));
    }

    [Fact]
    public void Definition_defaults()
    {
        var command = new CommandDefinition("x", "X", "T", () => { });
        command.Keywords.ShouldBeEmpty();
        command.CanExecute().ShouldBeTrue();
        command.IsPreview.ShouldBeFalse();
    }

    [Theory]
    [InlineData("shift+ctrl+p", "Ctrl+Shift+P")]
    [InlineData("Control+Option+Command+k", "Ctrl+Alt+Meta+K")]
    [InlineData("win+e", "Meta+E")]
    [InlineData("super+space", "Meta+Space")]
    [InlineData("cmd+comma", "Meta+Comma")]
    [InlineData("ctrl+x  ctrl+c", "Ctrl+X Ctrl+C")]
    [InlineData("Shift Shift", "Shift Shift")]
    [InlineData("f11", "F11")]
    public void Gestures_are_normalised(string input, string expected) => Keymap.Normalize(input).ShouldBe(expected);

    [Fact]
    public void Normalize_rejects_null() => Should.Throw<ArgumentNullException>(() => Keymap.Normalize(null!));

    [Fact]
    [Feature("UIUX-0001", "UIUX-0031")]
    public void Preset_bindings_apply_without_overrides()
    {
        var keymap = new Keymap(KeymapPresets.Default);
        keymap.Name.ShouldBe("Default");
        keymap.GesturesFor(CommandIds.CommandPalette).ShouldBe(["Ctrl+Shift+P", "F1"]);
        keymap.GesturesFor("unknown").ShouldBeEmpty();
        keymap.CommandsFor("ctrl+shift+p").ShouldBe([CommandIds.CommandPalette]);
        keymap.Conflicts().ShouldBeEmpty();
    }

    [Fact]
    [Feature("UIUX-0009", "UIUX-0130")]
    public void User_overrides_replace_or_remove_shortcuts_and_reveal_conflicts()
    {
        var overrides = new Dictionary<string, List<string>>
        {
            [CommandIds.ShowLog] = ["Ctrl+Shift+P"],
            [CommandIds.Exit] = [],
            ["custom.command"] = ["Alt+1"],
        };
        var keymap = new Keymap(KeymapPresets.Default, overrides);
        keymap.GesturesFor(CommandIds.ShowLog).ShouldBe(["Ctrl+Shift+P"]);
        keymap.GesturesFor(CommandIds.Exit).ShouldBeEmpty();
        keymap.GesturesFor("custom.command").ShouldBe(["Alt+1"]);
        keymap.CommandsFor("Ctrl+Shift+P").ShouldBe([CommandIds.ShowLog, CommandIds.CommandPalette], ignoreOrder: true);
        keymap.Conflicts().ShouldContainKey("Ctrl+Shift+P");
    }

    [Fact]
    [Feature("UIUX-0031")]
    public void Every_preset_resolves_by_name_and_differs_where_expected()
    {
        KeymapPresets.All.Count.ShouldBe(6);
        KeymapPresets.ByName("ide-style").ShouldBe(KeymapPresets.IdeStyle);
        KeymapPresets.ByName("missing").ShouldBe(KeymapPresets.Default);
        KeymapPresets.ByName(null).ShouldBe(KeymapPresets.Default);
        KeymapPresets.IdeStyle.Bindings[CommandIds.SearchEverywhere].ShouldBe(["Shift Shift"]);
        KeymapPresets.StudioStyle.Bindings[CommandIds.SearchEverywhere].ShouldBe(["Ctrl+Q"]);
        KeymapPresets.EmacsStyle.Bindings[CommandIds.Exit].ShouldBe(["Ctrl+X Ctrl+C"]);
        KeymapPresets.MacOS.Bindings[CommandIds.CommandPalette].ShouldBe(["Meta+Shift+P", "F1"]);
        foreach (var preset in KeymapPresets.All)
        {
            preset.Description.ShouldNotBeNullOrWhiteSpace();
            new Keymap(preset).Conflicts().ShouldBeEmpty();
        }
    }

    [Fact]
    public void Keymap_rejects_null_preset() => Should.Throw<ArgumentNullException>(() => new Keymap(null!));
}
