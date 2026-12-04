using Dude.Core.Cli;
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
