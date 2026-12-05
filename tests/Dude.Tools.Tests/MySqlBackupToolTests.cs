using System.Text;
using Dude.Sdk.Backup;
using Dude.Tools.Backup;

namespace Dude.Tools.Tests;

/// <summary>The parts of the native tool runner MySQL's clients need: DEFINER removal, standard input, "source" paths.</summary>
public class MySqlNativeToolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("BKUP-0019")]
    public void Definer_clauses_are_removed_from_views_routines_triggers_and_events()
    {
        DefinerStripper.Strip("/*!50013 DEFINER=`root`@`%` SQL SECURITY DEFINER */").ShouldBe("/*!50013 SQL SECURITY DEFINER */");
        DefinerStripper.Strip("CREATE DEFINER=`app`@`localhost` PROCEDURE `p`()").ShouldBe("CREATE PROCEDURE `p`()");
        DefinerStripper.Strip("/*!50003 CREATE*/ /*!50017 DEFINER=`root`@`%`*/ /*!50003 TRIGGER `t`").ShouldBe("/*!50003 CREATE*/ /*!50003 TRIGGER `t`");
        DefinerStripper.Strip("CREATE DEFINER='odd''one'@'10.0.0.%' EVENT e").ShouldBe("CREATE EVENT e");
        DefinerStripper.Strip("CREATE DEFINER=root@localhost VIEW v").ShouldBe("CREATE VIEW v");
        DefinerStripper.Strip("INSERT INTO t VALUES ('no definer here')").ShouldBe("INSERT INTO t VALUES ('no definer here')");
        Should.Throw<ArgumentNullException>(() => DefinerStripper.Strip(null!));
    }

    [Fact]
    [Feature("BKUP-0019")]
    public async Task A_dump_file_is_rewritten_without_its_definers()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dude-definer-{Guid.NewGuid():N}.sql");
        try
        {
            await File.WriteAllTextAsync(file, "CREATE DEFINER=`a`@`%` PROCEDURE p()\r\nSELECT 1;\n/*!50013 DEFINER=`b`@`%` SQL SECURITY DEFINER */\n", new UTF8Encoding(true), Ct);
            (await DefinerStripper.StripFileAsync(file, Ct)).ShouldBe(2);
            (await File.ReadAllTextAsync(file, Ct)).ShouldBe("CREATE PROCEDURE p()\nSELECT 1;\n/*!50013 SQL SECURITY DEFINER */\n");
            File.Exists(file + ".dude-tmp").ShouldBeFalse();
            await Should.ThrowAsync<ArgumentNullException>(() => DefinerStripper.StripFileAsync(null!, Ct));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    [Feature("BKUP-0011")]
    public void A_source_command_names_its_file_for_wsl()
    {
        var command = new NativeCommand("mysql", ["--protocol=TCP", "--execute=CREATE DATABASE x;\nUSE x;\nsource C:\\dumps\\a.sql"]) { PathArguments = [1], Input = "secret" };
        var plan = NativeTools.Plan(command, new ToolLocation { Host = ToolHost.Wsl }, windows: true);
        plan.Arguments[^1].ShouldBe("--execute=CREATE DATABASE x;\nUSE x;\nsource /mnt/c/dumps/a.sql");
        plan.Input.ShouldBe("secret");
        NativeTools.Plan(command, new ToolLocation { Host = ToolHost.Docker, Container = "db" }, windows: false).Input.ShouldBe("secret");
        NativeTools.Plan(command, new ToolLocation(), windows: false).Input.ShouldBe("secret");
    }

    [Fact]
    [Feature("BKUP-0009")]
    public async Task Standard_input_reaches_the_program_and_mysqldump_rows_move_the_progress()
    {
        var lines = new List<string>();
        (await ProcessRunner.RunAsync(new ProcessPlan("/bin/sh", ["-c", "read secret; echo \"got $secret\""]) { Input = "s3cret" }, lines.Add, Ct)).ShouldBe(0);
        lines.ShouldBe(["got s3cret"]);
        var progress = new NativeProgress(2);
        progress.Observe("-- Retrieving table structure for table customers...").ShouldBeNull();
        progress.Observe("-- Retrieving rows...").ShouldBe(0.5);
    }
}
