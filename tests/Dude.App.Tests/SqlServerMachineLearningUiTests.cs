using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Machine Learning Services as a user manages them on SQL Server 2022 for Linux: external scripts switched on and off,
/// a package and a language extension added from a file of this computer and changed from a file of the server, a
/// script run (the test server has not accepted the Machine Learning Services licence, so the server says so), the runtimes'
/// statistics, a model imported twice and scored with PREDICT (the model is not a RevoScale one, so PREDICT refuses it).
/// A script that runs and a real model scored need a server with Machine Learning Services: see
/// <see cref="WindowsLiveTests"/>.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerMachineLearningUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    /// <summary>Runs a query form and waits for its error.</summary>
    private static async Task Fails(User u, MsAdminViewModel admin, string message)
    {
        admin.Status = null;
        u.Click(u.Find<Button>(T("Design.Run")));
        await Until(() => !admin.IsBusy && admin.Status is not null, message);
        admin.StatusIsError.ShouldBeTrue(admin.Status);
        admin.Status!.ShouldContain(message);
    }

    [AvaloniaFact]
    [Feature("AI-0002")]
    public async Task Packages_languages_scripts_and_models_are_managed_from_the_administration_tab()
    {
        var db = await Server.NewDatabaseAsync("ml", "CREATE USER ml_owner WITHOUT LOGIN;");
        var was = (int)(await Server.ScalarAsync("SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = 'external scripts enabled'"))!;
        await Server.ExecuteAsync("EXEC sp_configure 'external scripts enabled', 0; RECONFIGURE;");
        var package = Path.Combine(Path.GetTempPath(), $"dude-ml-{Guid.NewGuid():N}.zip");
        await File.WriteAllBytesAsync(package, [0x50, 0x4B, 0x05, 0x06, .. new byte[18]], TestContext.Current.CancellationToken);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "external-libraries");
                await u.Database(admin, db);

                // External scripts on, then left as they are (nothing to run), then off again.
                await u.Act(admin, "Ms.A.ExternalScripts");
                admin.Task!.Field("enabled").IsChecked.ShouldBeFalse();
                u.Check(T("Ms.F.ExternalScripts"), true);
                admin.Task!.Script.ShouldBe("EXEC sp_configure N'external scripts enabled', 1;\nRECONFIGURE;");
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = 'external scripts enabled'")).ShouldBe(1);
                await u.Act(admin, "Ms.A.ExternalScripts");
                admin.Task!.Field("enabled").IsChecked.ShouldBeTrue();
                admin.Task!.Statements.ShouldBeEmpty();

                // A package from this computer: the script names the file, the bytes go with the statement.
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "text_tools");
                u.Pick("LANGUAGE", "Python");
                u.Fill(T("Ms.F.LocalFile"), package);
                u.Pick("PLATFORM", "LINUX");
                u.Pick("AUTHORIZATION", "ml_owner");
                admin.Task!.Script.ShouldBe($"CREATE EXTERNAL LIBRARY [text_tools] AUTHORIZATION [ml_owner]\nFROM (CONTENT = 0x/* {package} */, PLATFORM = LINUX)\nWITH (LANGUAGE = 'Python');");
                h.Screenshot("mssql-ml-library");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldBe("Python  ·  PRIVATE  ·  ml_owner  ·  LINUX");
                (await Server.ScalarAsync("SELECT DATALENGTH(f.content) FROM sys.external_library_files f", db)).ShouldBe(22L);

                // Changed from a file of the server, for the server's own platform.
                u.Select(admin, "text_tools");
                await u.Act(admin, "Ms.A.EditSubplan");
                u.Fill(T("Ms.F.ServerFile"), "/etc/hostname");
                admin.Task!.Script.ShouldBe("ALTER EXTERNAL LIBRARY [text_tools] AUTHORIZATION [ml_owner]\nSET (CONTENT = N'/etc/hostname')\nWITH (LANGUAGE = 'Python');");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldBe("Python  ·  PRIVATE  ·  ml_owner  ·  LINUX");

                // A form without a file has nothing to run.
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "nothing");
                admin.Task!.Statements.ShouldBeEmpty();
                u.Click(u.Find<Button>(T("Design.Run")));
                admin.Status.ShouldBe(T("Ms.Incomplete"));

                // A script: the input query's rows in, the output rows typed; without the launchpad the server says so.
                await u.Act(admin, "Ms.A.RunScript");
                u.Pick("@language", "Python");
                u.Fill("@script", "df_out = df");
                u.Fill("@input_data_1", "SELECT 21 AS x");
                u.Fill("@input_data_1_name", "df");
                u.Fill("@output_data_1_name", "df_out");
                u.Fill("WITH RESULT SETS", "x int");
                admin.Task!.Script.ShouldBe("EXEC sp_execute_external_script @language = N'Python',\n  @script = N'df_out = df',\n  @input_data_1 = N'SELECT 21 AS x',\n  @input_data_1_name = N'df',\n  @output_data_1_name = N'df_out'\nWITH RESULT SETS ((x int));");
                h.Screenshot("mssql-ml-script");
                await Fails(u, admin, "Machine Learning Services");

                await u.Act(admin, "Ms.A.ScriptStats");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                admin.Results.Columns.ShouldBe(["language", "counter", "value"]);

                // A model from this computer, then the same name from a file of the server (replaced).
                await u.Act(admin, "Ms.A.ImportModel");
                u.Fill(T("Ms.F.ModelTable"), "dbo.models");
                u.Fill(T("DataSource.Name"), "flowers");
                u.Fill(T("Ms.F.LocalFile"), package);
                admin.Task!.Script.ShouldContain($"VALUES (N'flowers', 0x/* {package} */);");
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT DATALENGTH(model) FROM dbo.models WHERE name = N'flowers'", db)).ShouldBe(22L);
                await u.Act(admin, "Ms.A.ImportModel");
                u.Fill(T("DataSource.Name"), "flowers");
                u.Fill(T("Ms.F.ServerFile"), "/etc/hostname");
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.models", db)).ShouldBe(1);
                (await Server.ScalarAsync("SELECT DATALENGTH(model) FROM dbo.models WHERE name = N'flowers'", db)).ShouldBe(13L);

                // PREDICT runs and refuses a model that is not a RevoScale one; ONNX is not SQL Server's syntax.
                await u.Act(admin, "Ms.A.Predict");
                u.Fill(T("DataSource.Name"), "flowers");
                u.Fill("DATA", "SELECT 5.1 AS petal");
                u.Fill("WITH", "species float");
                admin.Task!.Script.ShouldBe("DECLARE @model varbinary(max) = (SELECT model FROM [dbo].[models] WHERE name = N'flowers');\nWITH data AS (SELECT 5.1 AS petal)\nSELECT d.*, p.* FROM PREDICT(MODEL = @model, DATA = data AS d) WITH (species float) AS p;");
                await Fails(u, admin, "Model is corrupt or invalid");
                u.Pick("RUNTIME", "ONNX");
                await Fails(u, admin, "RUNTIME");
                u.Fill("DATA", string.Empty);
                admin.Task!.Statements.ShouldBeEmpty();

                // The package dropped.
                u.Click(u.Find<Button>(T("Common.Cancel")));
                u.Select(admin, "text_tools");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();

                // External scripts off again.
                await u.Act(admin, "Ms.A.ExternalScripts");
                u.Check(T("Ms.F.ExternalScripts"), false);
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = 'external scripts enabled'")).ShouldBe(0);

                // Language extensions: the built-in ones stay; one added from this computer, changed and dropped.
                await u.Category(admin, "external-languages");
                admin.Objects.Select(o => o.Name).ShouldBe(["R", "Python"]);
                u.Select(admin, "Python");
                u.TryFind<Button>(T("Design.Action.drop")).ShouldBeNull();
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "dudeLang");
                u.Fill(T("Ms.F.LocalFile"), package);
                admin.Task!.Statements.ShouldBeEmpty();
                u.Fill("FILE_NAME", "libDude.so");
                u.Pick("PLATFORM", "LINUX");
                u.Fill("PARAMETERS", "mode=1");
                u.Fill("ENVIRONMENT_VARIABLES", "{\"DUDE\":\"1\"}");
                admin.Task!.Script.ShouldBe($"CREATE EXTERNAL LANGUAGE [dudeLang]\nFROM (CONTENT = 0x/* {package} */, FILE_NAME = 'libDude.so', PLATFORM = LINUX, PARAMETERS = 'mode=1', ENVIRONMENT_VARIABLES = '{{\"DUDE\":\"1\"}}');");
                h.Screenshot("mssql-ml-language");
                await u.RunForm(admin);
                admin.Objects.Select(o => o.Name).ShouldBe(["R", "Python", "dudeLang"]);
                admin.Objects[2].Detail.ShouldBe("EXTENSION  ·  LINUX libDude.so");

                u.Select(admin, "dudeLang");
                await u.Act(admin, "Ms.A.EditSubplan");
                u.Fill(T("Ms.F.ServerFile"), "/etc/hostname");
                u.Fill("FILE_NAME", "libDude2.so");
                u.Pick("PLATFORM", "LINUX");
                admin.Task!.Script.ShouldBe("ALTER EXTERNAL LANGUAGE [dudeLang]\nSET (CONTENT = N'/etc/hostname', FILE_NAME = 'libDude2.so', PLATFORM = LINUX);");
                await u.RunForm(admin);
                admin.Objects[2].Detail.ShouldBe("EXTENSION  ·  LINUX libDude2.so");

                u.Select(admin, "dudeLang");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.Select(o => o.Name).ShouldBe(["R", "Python"]);
            }
        }
        finally
        {
            File.Delete(package);
            await Server.ExecuteAsync($"EXEC sp_configure 'external scripts enabled', {was}; RECONFIGURE;");
            await Server.DropDatabaseAsync(db);
        }
    }
}
