using Dude.Core.Cli;
using Dude.Core.Connections;
using Microsoft.Extensions.Logging;

namespace Dude.Core.Tests;

public class CommandLineTests
{
    [Fact]
    [Feature("PLAT-0012", "PLAT-0027", "PLAT-0035", "PLAT-0046")]
    public void Parses_every_option()
    {
        var result = CommandLineParser.Parse([
            "--portable", "--config-dir", "/c", "--workspace", "/w", "--new-instance", "--lang", "pt-BR",
            "--log-level", "debug", "--clear-caches", "--reset-layout", "--version", "--help", "--screenshot", "s.png", "a.sql", "b.sql",
        ]);
        result.Success.ShouldBeTrue();
        var o = result.Options;
        o.Portable.ShouldBeTrue();
        o.ConfigDirectory.ShouldBe("/c");
        o.Workspace.ShouldBe("/w");
        o.NewInstance.ShouldBeTrue();
        o.Language.ShouldBe("pt-BR");
        o.LogLevel.ShouldBe(LogLevel.Debug);
        o.ClearCaches.ShouldBeTrue();
        o.ResetLayout.ShouldBeTrue();
        o.ShowVersion.ShouldBeTrue();
        o.ShowHelp.ShouldBeTrue();
        o.Screenshot.ShouldBe("s.png");
        o.Files.ShouldBe(["a.sql", "b.sql"]);
    }

    [Fact]
    public void Short_help_flag_works() => CommandLineParser.Parse(["-h"]).Options.ShowHelp.ShouldBeTrue();

    [Fact]
    public void Defaults_when_no_arguments()
    {
        var result = CommandLineParser.Parse([]);
        result.Success.ShouldBeTrue();
        result.Options.ShouldBe(new CommandLineOptions { Files = result.Options.Files, Urls = result.Options.Urls });
        result.Options.Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("--config-dir")]
    [InlineData("--workspace")]
    [InlineData("--lang")]
    [InlineData("--log-level")]
    [InlineData("--screenshot")]
    public void Option_without_value_is_an_error(string option)
    {
        CommandLineParser.Parse([option]).Errors.ShouldContain($"Option {option} needs a value.");
        CommandLineParser.Parse([option, "--portable"]).Errors.ShouldContain($"Option {option} needs a value.");
    }

    [Theory]
    [InlineData("loud")]
    [InlineData("None")]
    public void Invalid_log_level_is_an_error(string level) =>
        CommandLineParser.Parse(["--log-level", level]).Errors.ShouldContain($"Unknown log level '{level}'.");

    [Fact]
    public void Unknown_option_is_an_error() =>
        CommandLineParser.Parse(["--bogus"]).Errors.ShouldContain("Unknown option '--bogus'.");

    [Fact]
    public void Help_text_lists_options() => CommandLineOptions.HelpText.ShouldContain("--portable");

    [Fact]
    public void Null_arguments_are_rejected() => Should.Throw<ArgumentNullException>(() => CommandLineParser.Parse(null!));
}

public class DataSourceCommandTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private (int Code, string Output) Run(DataSourceStore store, string verb, string input = "")
    {
        using var output = new StringWriter();
        var code = DataSourceCommands.Run(verb, store, new StringReader(input), output);
        return (code, output.ToString());
    }

    [Fact]
    [Feature("CONN-0088", "CONN-0089")]
    public void Data_sources_are_listed_created_modified_and_deleted_from_json()
    {
        var store = new DataSourceStore(_dir.Combine("ds.json"));
        var kept = store.Save(new DataSource { Name = "kept", Host = "db1" });

        var (code, output) = Run(store, DataSourceCommands.List);
        code.ShouldBe(0);
        System.Text.Json.Nodes.JsonNode.Parse(output)!.AsArray().Single()!["name"]!.GetValue<string>().ShouldBe("kept");

        var fixedId = Guid.NewGuid();
        (code, output) = Run(store, DataSourceCommands.Apply, $$$"""
            [
              {"action": "create", "dataSource": {"name": "orders", "host": "db2", "port": 6543, "folder": "Work"}},
              {"action": "create", "dataSource": {"id": "{{{fixedId}}}", "name": "fixed"}},
              {"action": "modify", "name": "kept", "set": {"host": "db9", "readOnly": true}},
              {"action": "modify", "id": "{{{fixedId}}}", "set": {"comment": "by id", "notes": null}},
              {"action": "delete", "name": "orders"},
              {"action": "rename"},
              {"action": "create"},
              {"action": "create", "dataSource": {"name": ""}},
              {"action": "modify", "name": "kept"},
              {"action": "delete", "name": "missing"},
              {"action": 5},
              null
            ]
            """);
        code.ShouldBe(1, "some actions failed");
        var results = System.Text.Json.Nodes.JsonNode.Parse(output)!.AsArray();
        results.Select(r => r!["ok"]!.GetValue<bool>()).ShouldBe([true, true, true, true, true, false, false, false, false, false, false, false]);
        results[5]!["error"]!.GetValue<string>().ShouldContain("Unknown action");
        results[9]!["error"]!.GetValue<string>().ShouldContain("missing");
        store.FindByName("orders").ShouldBeNull();
        store.Find(fixedId)!.Comment.ShouldBe("by id");
        store.Find(kept.Id)!.ShouldSatisfyAllConditions(s => s.Host.ShouldBe("db9"), s => s.ReadOnly.ShouldBeTrue());

        // Everything fine: exit code 0; not an array or not JSON: 2.
        Run(store, DataSourceCommands.Apply, """[{"action":"delete","name":"fixed"}]""").Code.ShouldBe(0);
        Run(store, DataSourceCommands.Apply, """{"action":"delete"}""").Code.ShouldBe(2);
        var unknown = Run(store, DataSourceCommands.Apply, $$"""[{"action":"delete","id":"{{Guid.NewGuid()}}"},{"action":"delete"}]""");
        unknown.Code.ShouldBe(1);
        unknown.Output.ShouldContain("No data source named");
        Run(store, DataSourceCommands.Apply, "not json").Output.ShouldContain("\"ok\":false");
        Should.Throw<ArgumentNullException>(() => DataSourceCommands.Run("list", null!, TextReader.Null, TextWriter.Null));
        Should.Throw<ArgumentNullException>(() => DataSourceCommands.Run("list", store, null!, TextWriter.Null));
        Should.Throw<ArgumentNullException>(() => DataSourceCommands.Run("list", store, TextReader.Null, null!));
    }

    [Fact]
    [Feature("CONN-0088", "CONN-0089")]
    public void The_datasources_subcommand_is_parsed()
    {
        CommandLineParser.Parse(["datasources", "list", "--config-dir", "/tmp/x"]).Options.ShouldSatisfyAllConditions(
            o => o.DataSourcesCommand.ShouldBe("list"), o => o.ConfigDirectory.ShouldBe("/tmp/x"));
        CommandLineParser.Parse(["datasources", "apply"]).Options.DataSourcesCommand.ShouldBe("apply");
        CommandLineParser.Parse(["datasources", "drop"]).Success.ShouldBeFalse();
        CommandLineParser.Parse(["datasources"]).Success.ShouldBeFalse();
        CommandLineParser.Parse(["report.sql"]).Options.DataSourcesCommand.ShouldBeNull();
        CommandLineOptions.HelpText.ShouldContain("datasources apply");
    }
}

public class ModelCommandLineTests
{
    [Fact]
    [Feature("EXTN-0056")]
    public void Diagram_options_ask_for_a_diagram_and_its_image()
    {
        var options = CommandLineParser.Parse(["shop.dudemodel", "--diagram", "Orders", "--export-png", "out.png"]).Options;
        (options.Files.Single(), options.Diagram, options.ExportPng).ShouldBe(("shop.dudemodel", "Orders", "out.png"));
        new CommandLineOptions { Diagram = "Orders" }.HasActions.ShouldBeTrue();
        new CommandLineOptions { ExportPng = "out.png" }.HasActions.ShouldBeTrue();
        CommandLineParser.Parse(["--diagram"]).Errors.ShouldContain("Option --diagram needs a value.");
        CommandLineParser.Parse(["--export-png"]).Errors.ShouldContain("Option --export-png needs a value.");
        CommandLineOptions.HelpText.ShouldContain("--export-png <file>");
    }
}
