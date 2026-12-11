using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Machine Learning Services as DUDE writes it: the setting, external scripts, libraries, languages, models and PREDICT.</summary>
public sealed class MachineLearningTests
{
    [Fact]
    public void External_scripts_are_switched_and_run_with_only_the_parameters_given()
    {
        MachineLearning.Enable(true).ShouldBe("EXEC sp_configure N'external scripts enabled', 1;\nRECONFIGURE;");
        MachineLearning.Enable(false).ShouldStartWith("EXEC sp_configure N'external scripts enabled', 0;");
        MachineLearning.Execute("Python", "OutputDataSet = InputDataSet", " SELECT 1 AS x ", "InputDataSet", "OutputDataSet", " x int ").ShouldBe(
            "EXEC sp_execute_external_script @language = N'Python',\n  @script = N'OutputDataSet = InputDataSet',\n  @input_data_1 = N'SELECT 1 AS x'\nWITH RESULT SETS ((x int));");
        MachineLearning.Execute("R", "out <- data.frame(n = 'it''s')", "", "", "", "").ShouldBe(
            "EXEC sp_execute_external_script @language = N'R',\n  @script = N'out <- data.frame(n = ''it''''s'')';");
        MachineLearning.Execute("Python", "df_out = df", "SELECT 2 AS y", "df", "df_out", "").ShouldBe(
            "EXEC sp_execute_external_script @language = N'Python',\n  @script = N'df_out = df',\n  @input_data_1 = N'SELECT 2 AS y',\n  @input_data_1_name = N'df',\n  @output_data_1_name = N'df_out';");
    }

    [Fact]
    public async Task Libraries_and_languages_come_from_a_server_path_bytes_or_a_local_file_read_in()
    {
        var path = new ExternalContent("/opt/pkgs/text_tools.zip", null);
        MachineLearning.AddLibrary("text_tools", "Python", path).ShouldBe(
            "CREATE EXTERNAL LIBRARY [text_tools]\nFROM (CONTENT = N'/opt/pkgs/text_tools.zip')\nWITH (LANGUAGE = 'Python');");
        MachineLearning.AddLibrary("lib]x", "R", new ExternalContent(null, [0xAB, 0x01], "LINUX"), "dbo").ShouldBe(
            "CREATE EXTERNAL LIBRARY [lib]]x] AUTHORIZATION [dbo]\nFROM (CONTENT = 0xAB01, PLATFORM = LINUX)\nWITH (LANGUAGE = 'R');");
        MachineLearning.UpdateLibrary("text_tools", "Python", path with { Platform = "WINDOWS" }).ShouldBe(
            "ALTER EXTERNAL LIBRARY [text_tools]\nSET (CONTENT = N'/opt/pkgs/text_tools.zip', PLATFORM = WINDOWS)\nWITH (LANGUAGE = 'Python');");
        MachineLearning.DropLibrary("text_tools").ShouldBe("DROP EXTERNAL LIBRARY [text_tools];");
        MachineLearning.DropLibrary("text_tools", "ml").ShouldBe("DROP EXTERNAL LIBRARY [text_tools] AUTHORIZATION [ml];");
        MachineLearning.UpdateLibrary("text_tools", "Python", path, "ml").ShouldStartWith("ALTER EXTERNAL LIBRARY [text_tools] AUTHORIZATION [ml]\nSET (");

        MachineLearning.AddLanguage("myPython", path, "libPythonExtension.so.1.2").ShouldBe(
            "CREATE EXTERNAL LANGUAGE [myPython]\nFROM (CONTENT = N'/opt/pkgs/text_tools.zip', FILE_NAME = 'libPythonExtension.so.1.2');");
        MachineLearning.UpdateLanguage("myPython", path with { Platform = "LINUX" }, "lib'x.so", "a=1", "{\"X\":\"1\"}").ShouldBe(
            "ALTER EXTERNAL LANGUAGE [myPython]\nSET (CONTENT = N'/opt/pkgs/text_tools.zip', FILE_NAME = 'lib''x.so', PLATFORM = LINUX, PARAMETERS = 'a=1', ENVIRONMENT_VARIABLES = '{\"X\":\"1\"}');");
        MachineLearning.DropLanguage("myPython").ShouldBe("DROP EXTERNAL LANGUAGE [myPython];");

        // A local file shows its name until it is read; then its bytes are sent.
        var file = Path.Combine(Path.GetTempPath(), $"dude-ml-{Guid.NewGuid():N}.zip");
        await File.WriteAllBytesAsync(file, [0x50, 0x4B], TestContext.Current.CancellationToken);
        try
        {
            var local = new ExternalContent(null, null, "", file + "*/");
            MachineLearning.AddLibrary("l", "Python", local).ShouldContain($"CONTENT = 0x/* {file}* / */");
            var read = await new ExternalContent(null, null, "LINUX", file).ReadAsync(TestContext.Current.CancellationToken);
            read.ShouldBe(read with { LocalFile = null });
            MachineLearning.AddLibrary("l", "Python", read).ShouldContain("FROM (CONTENT = 0x504B, PLATFORM = LINUX)");
            (await path.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeSameAs(path);
        }
        finally
        {
            File.Delete(file);
        }

        new ExternalContent(null, null).Content().ShouldBe("CONTENT = N''");
        MachineLearning.Platforms.ShouldBe(["", "WINDOWS", "LINUX"]);
        MachineLearning.Runtimes.ShouldBe(["", "ONNX"]);
        MachineLearning.SettingQuery.ShouldContain("external scripts enabled");
        MachineLearning.StatisticsQuery.ShouldContain("sys.dm_external_script_execution_stats");
    }

    [Fact]
    public void Models_are_kept_in_a_table_and_scored_with_predict()
    {
        var bytes = MachineLearning.ImportModel("[dbo].[models]", "iris", new ExternalContent(null, [0x01, 0x02]));
        bytes[0].ShouldBe("IF OBJECT_ID(N'[dbo].[models]', N'U') IS NULL\n  CREATE TABLE [dbo].[models] (name nvarchar(128) NOT NULL PRIMARY KEY, model varbinary(max) NOT NULL, imported datetime2 NOT NULL DEFAULT SYSUTCDATETIME());");
        bytes[1].ShouldBe("DELETE FROM [dbo].[models] WHERE name = N'iris';\nINSERT INTO [dbo].[models] (name, model) VALUES (N'iris', 0x0102);");
        MachineLearning.ImportModel("[dbo].[models]", "iris", new ExternalContent("/models/iris.bin", null))[1]
            .ShouldEndWith("VALUES (N'iris', (SELECT BulkColumn FROM OPENROWSET(BULK N'/models/iris.bin', SINGLE_BLOB) AS f));");
        MachineLearning.ImportModel("[dbo].[models]", "iris", new ExternalContent(null, null, "", "C:\\m.onnx"))[1].ShouldEndWith("(N'iris', 0x/* C:\\m.onnx */);");
        MachineLearning.ImportModel("[dbo].[models]", "iris", new ExternalContent(null, null))[1].ShouldContain("OPENROWSET(BULK N''");

        MachineLearning.Predict("SELECT model FROM dbo.models WHERE name = N'iris';", " SELECT * FROM dbo.flowers; ", "score float").ShouldBe(
            "DECLARE @model varbinary(max) = (SELECT model FROM dbo.models WHERE name = N'iris');\nWITH data AS (SELECT * FROM dbo.flowers)\nSELECT d.*, p.* FROM PREDICT(MODEL = @model, DATA = data AS d) WITH (score float) AS p;");
        MachineLearning.Predict("SELECT 0x01", "SELECT 1 AS x", "y real", "ONNX").ShouldContain("DATA = data AS d, RUNTIME = ONNX) WITH (y real) AS p;");
    }
}
