using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Building SQL projects into dacpacs with DacFx: references, deployment scripts, variables and problems.</summary>
public sealed class SqlProjectBuildTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DacFxLibrary Library(TempFolder temp) => new(temp["vendor"]);

    private static void Write(SqlProject project, string relative, string text)
    {
        var path = project.PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    [Feature("COLB-0001", "COLB-0065")]
    public async Task A_project_builds_with_references_variables_and_deployment_scripts()
    {
        using var temp = new TempFolder();
        var library = Library(temp);

        // A library project, referenced as a project, and a dacpac built from a third one.
        var core = SqlProject.Create(temp["Core"], "Core", SqlPlatform.Default);
        Write(core, "dbo/Tables/Currency.sql", "CREATE TABLE dbo.Currency (Code CHAR(3) NOT NULL PRIMARY KEY);");
        var other = SqlProject.Create(temp["Other"], "Other", SqlPlatform.Default);
        Write(other, "dbo/Tables/Rates.sql", "CREATE TABLE dbo.Rates (Code CHAR(3) NOT NULL, Rate DECIMAL(9,4) NOT NULL);");
        var rates = await SqlProjectBuilder.BuildAsync(other, library, Ct);
        rates.Succeeded.ShouldBeTrue(string.Join("\n", rates.Problems));
        Directory.CreateDirectory(temp["Shop/lib"]);
        File.Copy(rates.Dacpac!, temp["Shop/lib/Other.dacpac"]);

        var shop = SqlProject.Create(temp["Shop"], "Shop", SqlPlatform.Default);
        shop.References.Add(new SqlReference(SqlReferenceKind.Project, "../Core/Core.sqlproj"));
        shop.References.Add(new SqlReference(SqlReferenceKind.Dacpac, "lib/Other.dacpac") { DatabaseVariable = "OtherDb" });
        shop.References.Add(SqlReference.ForSystemDatabase(SqlPlatform.Default, "master")!);
        shop.Variables.Add(new SqlCmdVariable("Env", "dev"));
        shop.PreDeploy = "Scripts/Pre.sql";
        shop.PostDeploy = "Scripts/Post.sql";
        shop.Save();
        Write(shop, "dbo/Tables/Orders.sql", """
            CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Currency CHAR(3) NOT NULL REFERENCES dbo.Currency (Code), Note NVARCHAR(100) NULL);
            """);
        Write(shop, "dbo/Views/OrderRates.sql", """
            CREATE VIEW dbo.OrderRates AS
            SELECT o.Id, r.Rate, d.name AS DatabaseName
            FROM dbo.Orders o JOIN [$(OtherDb)].dbo.Rates r ON r.Code = o.Currency CROSS JOIN master.sys.databases d;
            """);
        Write(shop, "Scripts/Pre.sql", "PRINT 'pre';");
        Write(shop, "Scripts/Post.sql", "PRINT 'post';\n:r ./Data/Seed.sql\n:r \"Data/More Seed.sql\"\n");
        Write(shop, "Scripts/Data/Seed.sql", "INSERT INTO dbo.Currency VALUES ('EUR');");
        Write(shop, "Scripts/Data/More Seed.sql", "INSERT INTO dbo.Currency VALUES ('$(Env)');");

        var built = await SqlProjectBuilder.BuildAsync(shop, library, Ct);
        built.Problems.Where(p => p.IsError).ShouldBeEmpty(string.Join("\n", built.Problems));
        built.Dacpac.ShouldBe(shop.DacpacPath);
        var info = DacTasks.Inspect(built.Dacpac!);
        info.Name.ShouldBe("Shop");
        info.Variables.ShouldBe(["Env", "OtherDb"], ignoreOrder: true);
        info.HasPreDeploy.ShouldBeTrue();
        info.HasPostDeploy.ShouldBeTrue();
        info.Platform.ShouldBe("Sql160");
        using (var zip = System.IO.Compression.ZipFile.OpenRead(built.Dacpac!))
        {
            using var reader = new StreamReader(zip.GetEntry("postdeploy.sql")!.Open());
            var post = await reader.ReadToEndAsync(Ct);
            post.ShouldContain("INSERT INTO dbo.Currency VALUES ('EUR');");
            post.ShouldContain("VALUES ('$(Env)')");
            post.ShouldNotContain(":r");
        }

        // The same model on another platform with only a pre-deployment script: no variables are written.
        shop.PostDeploy = null;
        shop.SetExcluded("Scripts/Post.sql", true);
        shop.SetExcluded("Scripts/Data/Seed.sql", true);
        shop.SetExcluded("Scripts/Data/More Seed.sql", true);
        shop.Variables.Clear();
        shop.References.RemoveAt(1);
        File.Delete(shop.PathOf("dbo/Views/OrderRates.sql"));
        shop.Save();
        var again = await SqlProjectBuilder.BuildAsync(shop, library, Ct);
        again.Succeeded.ShouldBeTrue(string.Join("\n", again.Problems));
        DacTasks.Inspect(again.Dacpac!).Variables.ShouldBeEmpty();
        DacTasks.Inspect(again.Dacpac!).HasPostDeploy.ShouldBeFalse();
    }

    [Fact]
    [Feature("COLB-0001")]
    public async Task Syntax_and_model_errors_point_at_their_file_and_line_and_stop_the_build()
    {
        using var temp = new TempFolder();
        var project = SqlProject.Create(temp.Path, "Bad", SqlPlatform.Default);
        Write(project, "Tables/t.sql", "CREATE TABLE dbo.t (id INT PRIMARY KEY, name NVARCHAR(40));");
        Write(project, "Tables/broken.sql", "CREATE TABLE dbo.broken (\n  id INT,,\n);");
        Write(project, "Views/v.sql", "-- the view\nCREATE VIEW dbo.v AS SELECT nope FROM dbo.t;");
        var result = await SqlProjectBuilder.BuildAsync(project, Library(temp), Ct);
        result.Succeeded.ShouldBeFalse();
        result.Dacpac.ShouldBeNull();
        var syntax = result.Problems.Single(p => p.File == "Tables/broken.sql");
        (syntax.Line, syntax.Code, syntax.IsError).ShouldBe((2, "SQL46010", true));
        syntax.ToString().ShouldStartWith("Tables/broken.sql(2,");
        var unresolved = result.Problems.First(p => p.Code == "SQL71501");
        (unresolved.File, unresolved.Line).ShouldBe(("Views/v.sql", 2));
        unresolved.Message.ShouldContain("[dbo].[t].[nope]");

        // An object defined twice: DacFx refuses the second file.
        File.Delete(project.PathOf("Tables/broken.sql"));
        File.Delete(project.PathOf("Views/v.sql"));
        Write(project, "Tables/t2.sql", "CREATE TABLE dbo.t (id INT PRIMARY KEY);");
        var twice = await SqlProjectBuilder.BuildAsync(project, Library(temp), Ct);
        twice.Succeeded.ShouldBeFalse();
        twice.Problems.ShouldContain(p => p.File == "Tables/t2.sql" || p.Code == "SQL71508", string.Join("\n", twice.Problems));

        // A statement that changes an object instead of defining it: DacFx refuses the file.
        File.Delete(project.PathOf("Tables/t2.sql"));
        Write(project, "Tables/alter.sql", "ALTER TABLE dbo.t ADD extra INT NULL;");
        var altered = await SqlProjectBuilder.BuildAsync(project, Library(temp), Ct);
        altered.Problems.ShouldContain(p => p.File == "Tables/alter.sql" && p.Code == "SQL70001" && p.IsError, string.Join("\n", altered.Problems));
    }

    [Fact]
    [Feature("COLB-0001")]
    public void Model_messages_point_at_the_first_object_they_name_that_comes_from_a_file()
    {
        var located = new Dictionary<string, (string File, int Line, int Column)>(StringComparer.OrdinalIgnoreCase)
        {
            ["[dbo].[v]"] = ("Views/v.sql", 3, 1),
            ["[dbo].[t]"] = ("Tables/t.sql", 1, 1),
        };
        var none = ("P.sqlproj", 0, 0);
        SqlProjectBuilder.Locate("Error validating element [dbo].[v].[c]: Computed Column: [dbo].[v].[c] has an unresolved reference", located, none).ShouldBe(("Views/v.sql", 3, 1));
        SqlProjectBuilder.Locate("Procedure: [dbo].[p] has an unresolved reference to object [dbo].[t].[x].", located, none).ShouldBe(("Tables/t.sql", 1, 1));
        SqlProjectBuilder.Locate("[x] differs from [y]", located, none).ShouldBe(none);
        SqlProjectBuilder.Locate("nothing named", located, none).ShouldBe(none);
    }

    [Fact]
    [Feature("COLB-0001")]
    public void Packages_without_a_model_header_get_one_and_keep_their_content_types()
    {
        using var temp = new TempFolder();
        var path = temp["p.dacpac"];
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }

            Add("model.xml", "<DataSchemaModel xmlns=\"urn:x\"><Model /></DataSchemaModel>");
            Add("Origin.xml", "<DacOrigin xmlns=\"urn:x\"><Checksums><Checksum Uri=\"/model.xml\">0</Checksum><Checksum Uri=\"/other.xml\">1</Checksum></Checksums></DacOrigin>");
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"SQL\" ContentType=\"text/plain\" /></Types>");
        }

        SqlProjectBuilder.Finish(path, ["Env"], new Dictionary<string, string> { ["postdeploy.sql"] = "PRINT 1;" });
        using var read = System.IO.Compression.ZipFile.OpenRead(path);
        string Text(string name)
        {
            using var reader = new StreamReader(read.GetEntry(name)!.Open());
            return reader.ReadToEnd();
        }

        Text("model.xml").ShouldContain("<Header><CustomData Category=\"SqlCmdVariables\"");
        Text("Origin.xml").ShouldContain(">1</Checksum>");
        Text("Origin.xml").ShouldNotContain(">0</Checksum>");
        System.Text.RegularExpressions.Regex.Matches(Text("[Content_Types].xml"), "Default").Count.ShouldBe(1);
        Text("postdeploy.sql").ShouldBe("PRINT 1;");
    }

    [Fact]
    [Feature("COLB-0065")]
    public async Task References_and_scripts_that_are_missing_or_broken_are_problems()
    {
        using var temp = new TempFolder();
        var library = Library(temp);
        var a = SqlProject.Create(temp["A"], "A", SqlPlatform.Default);
        var b = SqlProject.Create(temp["B"], "B", SqlPlatform.Default);
        Write(b, "x.sql", "CREATE TABLE dbo.x (id INT,,);");
        a.References.Add(new SqlReference(SqlReferenceKind.Project, "../Missing/Missing.sqlproj"));
        a.References.Add(new SqlReference(SqlReferenceKind.Project, "../B/B.sqlproj"));
        a.References.Add(new SqlReference(SqlReferenceKind.Dacpac, "none.dacpac"));
        a.References.Add(new SqlReference(SqlReferenceKind.SystemDatabase, "Microsoft.SqlServer.Dacpacs.Master") { Version = "1.0.0" });
        a.PreDeploy = "Pre.sql";
        a.PostDeploy = "Post.sql";
        a.SetExcluded("Loop.sql", true);
        a.Save();
        Write(a, "Post.sql", ":r Missing.sql\n:r Loop.sql\n");
        Write(a, "Loop.sql", ":r Loop.sql\n");
        var result = await SqlProjectBuilder.BuildAsync(a, library, Ct);
        result.Succeeded.ShouldBeFalse();
        result.Problems.Select(p => p.Code).ShouldBe(["DUDE002", "DUDE003", "DUDE005", "DUDE004", "DUDE006", "DUDE007", "DUDE007"], ignoreOrder: true);
        result.Problems.Count(p => p.Message.Contains("nested", StringComparison.Ordinal)).ShouldBe(1);

        // Two projects that reference each other.
        var c = SqlProject.Create(temp["C"], "C", SqlPlatform.Default);
        var d = SqlProject.Create(temp["D"], "D", SqlPlatform.Default);
        c.References.Add(new SqlReference(SqlReferenceKind.Project, "../D/D.sqlproj"));
        c.Save();
        d.References.Add(new SqlReference(SqlReferenceKind.Project, "../C/C.sqlproj"));
        d.Save();
        var cycle = await SqlProjectBuilder.BuildAsync(c, library, Ct);
        cycle.Succeeded.ShouldBeFalse();
        cycle.Problems.Select(p => p.Code).ShouldContain("DUDE003");
    }
}
