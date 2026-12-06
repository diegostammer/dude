using System.IO.Compression;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>A temporary folder deleted afterwards.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("dude-sqlproj-").FullName;

    public string this[string relative] => System.IO.Path.Combine(Path, relative);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

public sealed class SqlProjectTests
{
    [Fact]
    [Feature("COLB-0001", "COLB-0004")]
    public void A_new_project_is_sdk_style_with_its_platform_and_reads_back()
    {
        using var temp = new TempFolder();
        var project = SqlProject.Create(temp["Shop"], "Shop", SqlPlatform.All[1]);
        project.FilePath.ShouldBe(temp["Shop/Shop.sqlproj"]);
        SqlProject.IsSdkStyle(project.FilePath).ShouldBeTrue();
        var text = File.ReadAllText(project.FilePath);
        text.ShouldContain("Sdk=\"Microsoft.Build.Sql/" + SqlProject.SdkVersion + "\"");
        text.ShouldContain("Sql140DatabaseSchemaProvider");
        var again = SqlProject.Load(project.FilePath);
        again.Name.ShouldBe("Shop");
        again.Platform.Name.ShouldBe("SQL Server 2017");
        again.Collation.ShouldBe("1033, CI");
        again.DacpacPath.ShouldBe(temp["Shop/bin/Debug/Shop.dacpac"]);
        Should.Throw<IOException>(() => SqlProject.Create(temp["Shop"], "Shop", SqlPlatform.Default));
        Should.Throw<ArgumentException>(() => SqlProject.Create(temp.Path, " ", SqlPlatform.Default));
    }

    [Fact]
    [Feature("COLB-0001", "COLB-0065", "COLB-0003")]
    public void Variables_references_deployment_scripts_and_removed_files_are_saved_and_read()
    {
        using var temp = new TempFolder();
        var project = SqlProject.Create(temp.Path, "App", SqlPlatform.Default);
        project.Name = "App2";
        project.Platform = SqlPlatform.All[5];
        project.Collation = null;
        project.Variables.Add(new SqlCmdVariable("Env", "dev"));
        project.Variables.Add(new SqlCmdVariable("Other", string.Empty));
        project.References.Add(new SqlReference(SqlReferenceKind.Dacpac, "lib/Lib.dacpac") { DatabaseVariable = "Other", ServerVariable = "Srv", SuppressMissing = true });
        project.References.Add(new SqlReference(SqlReferenceKind.Project, "../Core/Core.sqlproj") { DatabaseLiteral = "core" });
        project.References.Add(SqlReference.ForSystemDatabase(SqlPlatform.All[5], "master")!);
        project.PreDeploy = "Scripts/Pre.sql";
        project.PostDeploy = "Scripts/Post.sql";
        project.SetExcluded("Scripts\\Old.sql", true);
        project.SetExcluded("Scripts/Gone.sql", true);
        project.SetExcluded("Scripts/Gone.sql", false);
        project.Connections.Add(new ProjectConnection(Guid.Parse("8b0f7c8e-1d1f-4a55-9f66-9f2f5b0e8a11"), "app"));
        project.Save();

        var again = SqlProject.Load(project.FilePath);
        again.Name.ShouldBe("App2");
        again.Platform.Provider.ShouldBe("SqlAzureV12");
        again.Collation.ShouldBeNull();
        again.Variables.ShouldBe([new SqlCmdVariable("Env", "dev"), new SqlCmdVariable("Other", string.Empty)]);
        again.References.Count.ShouldBe(3);
        again.References[0].ShouldBe(new SqlReference(SqlReferenceKind.Dacpac, "lib/Lib.dacpac") { DatabaseVariable = "Other", ServerVariable = "Srv", SuppressMissing = true });
        again.References[0].Name.ShouldBe("Lib");
        again.References[1].Name.ShouldBe("Core");
        again.References[1].DatabaseLiteral.ShouldBe("core");
        again.References[2].Kind.ShouldBe(SqlReferenceKind.SystemDatabase);
        again.References[2].Name.ShouldBe("master");
        again.References[2].Version.ShouldBe("170.0.5");
        again.PreDeploy.ShouldBe("Scripts/Pre.sql");
        again.PostDeploy.ShouldBe("Scripts/Post.sql");
        again.Excluded.ShouldBe(["Scripts/Old.sql"]);
        again.IsExcluded("./Scripts/Old.sql").ShouldBeTrue();
        again.Connections.ShouldBe([new ProjectConnection(Guid.Parse("8b0f7c8e-1d1f-4a55-9f66-9f2f5b0e8a11"), "app")]);

        // Saving again does not duplicate the items; an empty connection list empties the existing file.
        again.Connections.Clear();
        again.Save();
        again.Save();
        var third = SqlProject.Load(project.FilePath);
        third.References.Count.ShouldBe(3);
        third.Variables.Count.ShouldBe(2);
        third.Connections.ShouldBeEmpty();
        File.Exists(project.UserFile).ShouldBeTrue();

        // A connection without a database reads as none; one that names no data source is left out.
        File.WriteAllText(project.UserFile, "<Project><ProjectExtensions><DudeConnections><Connection DataSource=\"8b0f7c8e-1d1f-4a55-9f66-9f2f5b0e8a11\" /><Connection DataSource=\"x\" Database=\"d\" /></DudeConnections></ProjectExtensions></Project>");
        SqlProject.Load(project.FilePath).Connections.ShouldBe([new ProjectConnection(Guid.Parse("8b0f7c8e-1d1f-4a55-9f66-9f2f5b0e8a11"), string.Empty)]);
        SqlReference.ForSystemDatabase(SqlPlatform.All[6], "master").ShouldBeNull();
        third.References.Add(new SqlReference(SqlReferenceKind.SystemDatabase, "Microsoft.SqlServer.Dacpacs.Msdb"));
        third.Save();
        SqlProject.Load(project.FilePath).References.Last().Version.ShouldBeEmpty();
        SqlReference.ForSystemDatabase(SqlPlatform.Default, "msdb")!.Version.ShouldBe("160.1.4");
    }

    [Fact]
    [Feature("COLB-0001")]
    public void Projects_written_by_other_tools_keep_their_other_content()
    {
        using var temp = new TempFolder();
        var path = temp["Legacy.sqlproj"];
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="utf-8"?>
            <Project DefaultTargets="Build">
              <Sdk Name="Microsoft.Build.Sql" Version="1.0.0" />
              <ItemGroup>
                <None Include="readme.txt" />
                <PackageReference Include="Some.Other.Package" Version="1.0.0" />
                <PackageReference Include="Microsoft.SqlServer.Dacpacs.Msdb">
                  <Version>160.1.4</Version>
                  <DatabaseVariableLiteralValue>msdb</DatabaseVariableLiteralValue>
                </PackageReference>
                <SqlCmdVariable Include="NoDefault" />
                <ArtifactReference Include="x.dacpac"><SuppressMissingDependenciesErrors>false</SuppressMissingDependenciesErrors></ArtifactReference>
                <SqlCmdVariable />
                <ArtifactReference /><ProjectReference /><PackageReference /><PreDeploy /><PostDeploy /><Build Include="x.sql" />
                <ProjectReference Include="p.sqlproj"><DatabaseSqlCmdVariable></DatabaseSqlCmdVariable></ProjectReference>
                <Connection Bogus="1" />
              </ItemGroup>
            </Project>
            """);
        SqlProject.IsSdkStyle(path).ShouldBeTrue();
        var project = SqlProject.Load(path);
        project.Name.ShouldBe("Legacy");
        project.Platform.ShouldBe(SqlPlatform.Default);
        project.Variables.ShouldBe([new SqlCmdVariable("NoDefault", string.Empty)]);
        project.References.Select(r => (r.Kind, r.Version)).ShouldBe([(SqlReferenceKind.SystemDatabase, "160.1.4"), (SqlReferenceKind.Dacpac, null), (SqlReferenceKind.Project, null)]);
        project.References[2].DatabaseVariable.ShouldBeNull();
        project.PreDeploy.ShouldBeNull();
        project.Name = "Renamed";
        project.Save();
        var text = File.ReadAllText(path);
        text.ShouldContain("<None Include=\"readme.txt\" />");
        text.ShouldContain("Some.Other.Package");
        text.ShouldContain("<Name>Renamed</Name>");

        File.WriteAllText(temp["plain.sqlproj"], "<Project><PropertyGroup><Name>p</Name></PropertyGroup></Project>");
        SqlProject.IsSdkStyle(temp["plain.sqlproj"]).ShouldBeFalse();
        File.WriteAllText(temp["nameless.sqlproj"], "<Project><Sdk /></Project>");
        SqlProject.IsSdkStyle(temp["nameless.sqlproj"]).ShouldBeFalse();
        File.WriteAllText(temp["sdk.sqlproj"], "<Project Sdk=\"Microsoft.Build.Sql/2.4.0\" />");
        SqlProject.IsSdkStyle(temp["sdk.sqlproj"]).ShouldBeTrue();
        var bare = SqlProject.Load(temp["sdk.sqlproj"]);
        bare.Collation = "1033, CS";
        bare.Save();
        SqlProject.Load(temp["sdk.sqlproj"]).Collation.ShouldBe("1033, CS");
        File.WriteAllText(temp["bad.sqlproj"], "<NotAProject />");
        Should.Throw<InvalidDataException>(() => SqlProject.Load(temp["bad.sqlproj"]));
        File.WriteAllText(temp["bad.sqlproj.user"], "<Project><ProjectExtensions><DudeConnections><Connection DataSource=\"nope\" /></DudeConnections></ProjectExtensions></Project>");
        File.WriteAllText(temp["bad.sqlproj"], "<Project />");
        SqlProject.Load(temp["bad.sqlproj"]).Connections.ShouldBeEmpty();
    }

    [Fact]
    [Feature("COLB-0001")]
    public void The_project_lists_its_files_and_builds_every_sql_file_but_scripts_and_removed_ones()
    {
        using var temp = new TempFolder();
        var project = SqlProject.Create(temp.Path, "P", SqlPlatform.Default);
        foreach (var file in new[] { "dbo/Tables/a.sql", "dbo/Views/v.sql", "bin/Debug/x.sql", "obj/y.sql", ".git/config", "Scripts/Old.sql", "Scripts/Post.sql", "notes.md", "Dev.publish.xml" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(temp[file])!);
            File.WriteAllText(temp[file], "-- x");
        }

        project.SetExcluded("Scripts/Old.sql", true);
        project.PostDeploy = "Scripts/Post.sql";
        project.Connections.Add(new ProjectConnection(Guid.NewGuid(), "db"));
        project.Save();
        project.Files().ShouldBe(["dbo/Tables/a.sql", "dbo/Views/v.sql", "Dev.publish.xml", "notes.md", "Scripts/Old.sql", "Scripts/Post.sql"]);
        project.SqlFiles().ShouldBe(["dbo/Tables/a.sql", "dbo/Views/v.sql"]);
        project.Relative(temp["dbo/Tables/a.sql"]).ShouldBe("dbo/Tables/a.sql");
        project.PathOf("dbo\\Tables\\a.sql").ShouldBe(temp["dbo/Tables/a.sql"]);
    }

    [Fact]
    [Feature("COLB-0001")]
    public void Item_templates_add_objects_scripts_and_deployment_scripts()
    {
        using var temp = new TempFolder();
        var project = SqlProject.Create(temp.Path, "P", SqlPlatform.Default);
        SqlItemTemplates.All.Select(t => t.Id).ShouldBeUnique();
        SqlItemTemplates.Add(project, SqlItemTemplates.Get("Table"), "Customers", "sales").ShouldBe("Tables/Customers.sql");
        File.ReadAllText(temp["Tables/Customers.sql"]).ShouldContain("CREATE TABLE [sales].[Customers]");
        SqlItemTemplates.Add(project, SqlItemTemplates.Get("View"), "Names", folder: "/dbo/Views/").ShouldBe("dbo/Views/Names.sql");
        SqlItemTemplates.Add(project, SqlItemTemplates.Get("Script"), "Seed").ShouldBe("Scripts/Seed.sql");
        SqlItemTemplates.Add(project, SqlItemTemplates.Get("PreDeploy"), "Pre");
        SqlItemTemplates.Add(project, SqlItemTemplates.Get("PostDeploy"), "Post");
        var again = SqlProject.Load(project.FilePath);
        again.IsExcluded("Scripts/Seed.sql").ShouldBeTrue();
        again.PreDeploy.ShouldBe("Scripts/Pre.sql");
        again.PostDeploy.ShouldBe("Scripts/Post.sql");
        again.SqlFiles().ShouldBe(["dbo/Views/Names.sql", "Tables/Customers.sql"]);
        Should.Throw<IOException>(() => SqlItemTemplates.Add(project, SqlItemTemplates.Get("Table"), "Customers"));
        Should.Throw<ArgumentException>(() => SqlItemTemplates.Add(project, SqlItemTemplates.Get("Table"), "a/b"));
        Should.Throw<ArgumentException>(() => SqlItemTemplates.Add(project, SqlItemTemplates.Get("Table"), "a\0b"));
        foreach (var template in SqlItemTemplates.All.Where(t => t.Role == SqlItemRole.Object))
        {
            SqlProjectBuilder.Parse(template.Expand("dbo", "X"), SqlPlatform.Default).ShouldBeEmpty(template.Id);
        }
    }

    [Fact]
    [Feature("COLB-0004")]
    public void Platforms_map_to_providers_versions_parsers_and_system_databases()
    {
        SqlPlatform.All.Count.ShouldBe(10);
        SqlPlatform.FromDsp("Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider ").ShouldBe(SqlPlatform.Default);
        SqlPlatform.FromDsp("Microsoft.Data.Tools.Schema.Sql.Sql90DatabaseSchemaProvider").ShouldBeNull();
        SqlPlatform.FromDsp(null).ShouldBeNull();
        SqlPlatform.ForMajorVersion(12).Provider.ShouldBe("Sql130");
        SqlPlatform.ForMajorVersion(16).Provider.ShouldBe("Sql160");
        SqlPlatform.ForMajorVersion(18).Provider.ShouldBe("Sql170");
        SqlPlatform.Default.SystemDatabases.ShouldBe(["master", "msdb"]);
        SqlPlatform.All[5].SystemDatabases.ShouldBe(["master"]);
        SqlPlatform.Default.SystemPackage("MSDB")!.Id.ShouldBe("Microsoft.SqlServer.Dacpacs.Msdb");
        SqlPlatform.Default.SystemPackage("model").ShouldBeNull();
        SqlPlatform.FindSystemPackage("microsoft.sqlserver.dacpacs.master", "160.2.9").ShouldNotBeNull();
        SqlPlatform.FindSystemPackage("Microsoft.SqlServer.Dacpacs.Master", "1.0").ShouldBeNull();
        SqlPlatform.Default.ToString().ShouldBe("SQL Server 2022");
        SqlPlatform.All.Select(p => SqlProjectBuilder.Parser(p).GetType().Name).Distinct().Count().ShouldBe(6);
        new SqlProblem("a.sql", 1, 2, "SQL71502", "unresolved", false).ToString().ShouldBe("a.sql(1,2): warning SQL71502: unresolved");
    }
}

public sealed class PublishProfileTests
{
    [Fact]
    [Feature("COLB-0003")]
    public void Profiles_keep_the_target_switches_variables_and_other_properties()
    {
        using var temp = new TempFolder();
        var profile = new PublishProfile { TargetDatabaseName = "shop", TargetConnectionString = "Data Source=db,1433;User ID=sa", DataSourceId = Guid.Parse("11111111-2222-3333-4444-555555555555") };
        profile.Options.Set("BlockOnPossibleDataLoss", false);
        profile.Options.Set("DropObjectsNotInSource", true);
        profile.Options.Set("IgnoreWhitespace", true); // the default: not written
        profile.Options.Variables["Env"] = "prod";
        profile.Other["DeployReportFileName"] = "r.xml";
        var path = temp["Prod" + PublishProfile.Extension];
        profile.Save(path);
        var text = File.ReadAllText(path);
        text.ShouldContain("<BlockOnPossibleDataLoss>False</BlockOnPossibleDataLoss>");
        text.ShouldNotContain("IgnoreWhitespace");

        var again = PublishProfile.Load(path);
        again.TargetDatabaseName.ShouldBe("shop");
        again.TargetConnectionString.ShouldBe("Data Source=db,1433;User ID=sa");
        again.DataSourceId.ShouldBe(profile.DataSourceId);
        again.Options.Get("BlockOnPossibleDataLoss").ShouldBeFalse();
        again.Options.Get("DropObjectsNotInSource").ShouldBeTrue();
        again.Options.Get("IgnoreWhitespace").ShouldBeTrue();
        again.Options.Variables["Env"].ShouldBe("prod");
        again.Other["DeployReportFileName"].ShouldBe("r.xml");

        // A profile without DUDE's data source, connection or variables, written elsewhere.
        File.WriteAllText(path, """
            <Project ToolsVersion="Current" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><TargetDatabaseName>x</TargetDatabaseName><DudeDataSource>nope</DudeDataSource><ProfileVersionNumber>1</ProfileVersionNumber></PropertyGroup>
              <ItemGroup><SqlCmdVariable Include="A" /><SqlCmdVariable /></ItemGroup>
            </Project>
            """);
        var plain = PublishProfile.Load(path);
        plain.DataSourceId.ShouldBeNull();
        plain.Options.Variables["A"].ShouldBe(string.Empty);
        plain.Other.ShouldBeEmpty();
        new PublishProfile().Save(path);
        PublishProfile.Load(path).TargetConnectionString.ShouldBeNull();
        File.WriteAllText(path, string.Empty);
        Should.Throw<System.Xml.XmlException>(() => PublishProfile.Load(path));
        File.WriteAllText(path, "<?xml version=\"1.0\"?>");
        Should.Throw<System.Xml.XmlException>(() => PublishProfile.Load(path));
    }

    [Fact]
    [Feature("CMPR-0004", "CMPR-0086")]
    public void Options_offer_every_dacfx_switch_and_object_type()
    {
        var all = SqlDeployOptions.Available();
        all.Count.ShouldBeGreaterThan(60);
        all.ShouldContain(new SqlOption("BlockOnPossibleDataLoss", true));
        all.Select(o => o.Name).ShouldBe(all.Select(o => o.Name).Order(StringComparer.Ordinal));
        SqlDeployOptions.ObjectTypes().ShouldContain("Tables");
        var options = new SqlDeployOptions();
        options.Set("IgnoreColumnOrder", true);
        options.Flags.ShouldContainKey("IgnoreColumnOrder");
        options.Set("ignorecolumnorder", false);
        options.Flags.ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => options.Set("NoSuchOption", true));

        var dac = new Microsoft.SqlServer.Dac.DacDeployOptions { ExcludeObjectTypes = null, DropObjectsNotInSource = true };
        dac.SqlCommandVariableValues["Env"] = "qa";
        var read = SqlDeployOptions.From(dac);
        read.Variables["Env"].ShouldBe("qa");
        read.Flags.ShouldBe(new Dictionary<string, bool> { ["DropObjectsNotInSource"] = true });
        read.ExcludedTypes.ShouldBeEmpty();
        read.ExcludedTypes.Add("Views");
        var back = read.ToDac();
        back.ExcludeObjectTypes.ShouldBe([Microsoft.SqlServer.Dac.ObjectType.Views]);
        back.SqlCommandVariableValues["Env"].ShouldBe("qa");
    }
}

public sealed class DacFxLibraryTests
{
    private static (VendorPackage Package, byte[] Bytes) Package(string id, string version, params (string Name, string Text)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        var bytes = memory.ToArray();
        return (new VendorPackage(id, version, Convert.ToBase64String(SHA512.HashData(bytes)), [.. files.Select(f => f.Name)]), bytes);
    }

    private static void Publish(string feed, VendorPackage package, byte[] bytes)
    {
        var id = package.Id.ToLowerInvariant();
        Directory.CreateDirectory(Path.Combine(feed, id, package.Version));
        File.WriteAllBytes(Path.Combine(feed, id, package.Version, $"{id}.{package.Version}.nupkg"), bytes);
    }

    [Fact]
    [Feature("COLB-0001")]
    public async Task Packages_are_downloaded_checked_against_their_hash_and_unpacked()
    {
        using var temp = new TempFolder();
        var feed = temp["feed"];
        var (good, bytes) = Package("Vendor.Good", "1.0.0", ("lib/net8.0/Vendor.Good.dll", "x"));
        Publish(feed, good, bytes);
        var library = new DacFxLibrary(temp["root"], feed, useBundled: false, packages: [good]);
        library.IsInstalled.ShouldBeFalse();
        var reported = new List<string>();
        await library.InstallAsync(new Progress<string>(reported.Add), TestContext.Current.CancellationToken);
        library.IsInstalled.ShouldBeTrue();
        File.ReadAllText(Path.Combine(library.Folder, "Vendor.Good.dll")).ShouldBe("x");
        await library.InstallAsync(cancellationToken: TestContext.Current.CancellationToken); // again, without progress

        // A package whose bytes are not the pinned ones is refused; one without the expected file too.
        var tampered = good with { Sha512 = Convert.ToBase64String(new byte[64]) };
        await Should.ThrowAsync<InvalidDataException>(() => new DacFxLibrary(temp["other"], feed, useBundled: false, packages: [tampered]).InstallAsync());
        var missing = good with { Assets = ["lib/net8.0/Other.dll"] };
        await Should.ThrowAsync<InvalidDataException>(() => new DacFxLibrary(temp["other"], feed + "/", useBundled: false, packages: [missing]).InstallAsync());

        // An https feed goes through the HTTP client; without one it cannot download.
        using var http = new HttpClient(new Handler(bytes));
        var remote = new DacFxLibrary(temp["remote"], "https://feed.example/v3/", http, useBundled: false, packages: [good]);
        await remote.InstallAsync(cancellationToken: TestContext.Current.CancellationToken);
        remote.IsInstalled.ShouldBeTrue();
        await Should.ThrowAsync<InvalidOperationException>(() => new DacFxLibrary(temp["none"], "https://feed.example/", useBundled: false, packages: [good]).InstallAsync());

        // The tests run with DacFx next to them: bundled counts as installed.
        DacFxLibrary.Bundled.ShouldBeTrue();
        new DacFxLibrary(temp["bundled"]).IsInstalled.ShouldBeTrue();
        new DacFxLibrary(temp["bundled"]).Packages.ShouldBe(DacFxLibrary.DacFxPackages);
        DacFxLibrary.DacFxPackages.ShouldContain(p => p.Id == "Microsoft.SqlServer.DacFx");
    }

    [Fact]
    [Feature("COLB-0065")]
    public async Task System_dacpacs_come_from_the_nuget_folder_or_are_downloaded_once()
    {
        using var temp = new TempFolder();
        var (master, bytes) = Package("Vendor.Master", "1.0.0", ("tools/master.dacpac", "m"));
        Publish(temp["feed"], master, bytes);
        var library = new DacFxLibrary(temp["root"], temp["feed"], useBundled: false, nugetFolder: temp["nuget"]);
        var path = await library.SystemDacpacAsync(master, TestContext.Current.CancellationToken);
        path.ShouldBe(Path.Combine(temp["root"], "dacpacs", "vendor.master", "1.0.0", "master.dacpac"));
        File.ReadAllText(path).ShouldBe("m");
        File.Delete(Path.Combine(temp["feed"], "vendor.master", "1.0.0", "vendor.master.1.0.0.nupkg"));
        (await library.SystemDacpacAsync(master, TestContext.Current.CancellationToken)).ShouldBe(path); // already there: no download

        Directory.CreateDirectory(Path.Combine(temp["nuget"], "vendor.master", "1.0.0", "tools"));
        File.WriteAllText(Path.Combine(temp["nuget"], "vendor.master", "1.0.0", "tools", "master.dacpac"), "cached");
        (await library.SystemDacpacAsync(master, TestContext.Current.CancellationToken)).ShouldBe(Path.Combine(temp["nuget"], "vendor.master", "1.0.0", "tools", "master.dacpac"));

        var previous = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        try
        {
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", temp["nuget"]);
            DacFxLibrary.NuGetPackagesFolder.ShouldBe(temp["nuget"]);
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", null);
            DacFxLibrary.NuGetPackagesFolder.ShouldEndWith(Path.Combine(".nuget", "packages"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", previous);
        }
    }

    [Fact]
    [Feature("COLB-0001")]
    public void Downloaded_assemblies_are_loaded_from_the_library_folder()
    {
        using var temp = new TempFolder();
        var library = new DacFxLibrary(temp.Path);
        library.Activate();
        library.Activate();

        // DacFx's telemetry is off, and its telemetry library is never downloaded.
        Environment.GetEnvironmentVariable(DacFxLibrary.TelemetryOptOut).ShouldBe("1");
        var session = Type.GetType("Microsoft.Data.Tools.Schema.Common.Telemetry.TelemetrySession, Microsoft.Data.Tools.Utilities", throwOnError: true)!;
        session.GetProperty("Enabled")!.GetValue(null).ShouldBe(false);
        DacFxLibrary.DacFxPackages.ShouldNotContain(p => p.Id.Contains("ApplicationInsights", StringComparison.Ordinal));
        Directory.CreateDirectory(library.Folder);
        var shouldly = typeof(Should).Assembly;
        File.Copy(shouldly.Location, Path.Combine(library.Folder, "Shouldly.dll"));
        var context = new AssemblyLoadContext("dacfx-test", isCollectible: true);
        try
        {
            library.Resolve(context, shouldly.GetName())!.GetName().Name.ShouldBe("Shouldly");
            library.Resolve(context, new System.Reflection.AssemblyName("Not.There")).ShouldBeNull();
        }
        finally
        {
            context.Unload();
        }
    }

    private sealed class Handler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri!.AbsolutePath.ShouldBe("/v3/vendor.good/1.0.0/vendor.good.1.0.0.nupkg");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
}
