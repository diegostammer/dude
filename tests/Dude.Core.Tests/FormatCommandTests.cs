using Dude.Core.Cli;
using Dude.Sdk.Dialects;
using Dude.Sql.Formatting;

namespace Dude.Core.Tests;

public class FormatCommandTests
{
    [Fact]
    [Feature("EDIT-0043")]
    public void Sql_files_are_formatted_from_the_command_line()
    {
        var parsed = CommandLineParser.Parse(["format", "--write", "a.sql", "b.sql"]);
        parsed.Success.ShouldBeTrue();
        parsed.Options.FormatFiles.ShouldBe(["a.sql", "b.sql"]);
        parsed.Options.FormatWrite.ShouldBeTrue();
        CommandLineParser.Parse(["format"]).Success.ShouldBeFalse();
        CommandLineParser.Parse(["format", "x.sql"]).Options.FormatWrite.ShouldBeFalse();
        CommandLineOptions.HelpText.ShouldContain("dude format");

        var folder = Path.Combine(Path.GetTempPath(), $"dude-format-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var messy = Path.Combine(folder, "messy.sql");
            var tidy = Path.Combine(folder, "tidy.sql");
            File.WriteAllText(messy, "select a,b from t where x=1");
            var dialect = new SqlDialect { Name = "test" };
            var options = new FormatOptions();
            var expected = SqlFormatter.Format("select a,b from t where x=1", dialect, options);
            File.WriteAllText(tidy, expected);
            var output = new StringWriter();
            var error = new StringWriter();
            FormatCommand.Run([messy], write: false, options, dialect, output, error).ShouldBe(0);
            output.ToString().TrimEnd().ShouldBe(expected.TrimEnd());
            File.ReadAllText(messy).ShouldBe("select a,b from t where x=1");

            output = new StringWriter();
            FormatCommand.Run([messy, tidy, Path.Combine(folder, "missing.sql")], write: true, options, dialect, output, error).ShouldBe(1);
            File.ReadAllText(messy).ShouldBe(expected);
            output.ToString().Trim().ShouldBe($"{messy}: formatted.");
            error.ToString().ShouldContain("missing.sql: not found.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Should.Throw<ArgumentNullException>(() => FormatCommand.Run(null!, false, new FormatOptions(), new SqlDialect { Name = "x" }, TextWriter.Null, TextWriter.Null));
        Should.Throw<ArgumentNullException>(() => FormatCommand.Run([], false, new FormatOptions(), new SqlDialect { Name = "x" }, null!, TextWriter.Null));
        Should.Throw<ArgumentNullException>(() => FormatCommand.Run([], false, new FormatOptions(), new SqlDialect { Name = "x" }, TextWriter.Null, null!));
    }
}
