namespace Dude.Packaging.Tests;

/// <summary>How DUDE plugs into the operating system and what ships inside it.</summary>
public class IntegrationTests
{
    private static string Read(string relative) => PackagingDefinitionTests.Read(relative);

    [Fact]
    [Feature("PLAT-0023")]
    public void Every_platform_hands_dude_links_to_dude()
    {
        // Linux desktops start DUDE with the link (%U); macOS reads the scheme from Info.plist; Windows registers it on first start.
        var desktop = Read("packaging/linux/io.github.diegostammer.Dude.desktop");
        desktop.ShouldContain("x-scheme-handler/dude;");
        desktop.ShouldContain("Exec=@BIN@ %U");
        var plist = Read("packaging/macos/Info.plist.in");
        plist.ShouldContain("<key>CFBundleURLSchemes</key><array><string>dude</string></array>");
        var program = Read("src/Dude.Desktop/Program.cs");
        program.ShouldContain(@"Software\Classes\dude");
        program.ShouldContain("URL Protocol");

        // The running instance receives the link from the launch the system started.
        program.ShouldContain("SingleInstance.Acquire");
        program.ShouldContain("App.Instance = instance");
        Read("src/Dude.App/App.axaml.cs").ShouldContain("ProtocolActivatedEventArgs");
    }

    [Fact]
    [Feature("PLAT-0020")]
    public void The_database_drivers_ship_inside_the_application()
    {
        // The PostgreSQL driver and its client library are part of the build: nothing is downloaded to connect.
        var app = Read("src/Dude.App/Dude.App.csproj");
        app.ShouldContain("Dude.Drivers.PostgreSql.csproj");
        Read("src/Dude.Drivers.PostgreSql/Dude.Drivers.PostgreSql.csproj").ShouldContain("Npgsql");
        Read("Directory.Packages.props").ShouldContain("PackageVersion Include=\"Npgsql\"");
        Read("src/Dude.App/Services/AppServices.cs").ShouldContain("new DriverRegistry().Register(PostgresDriver.Instance)");
        Read("docs/dependencies.md").ShouldContain("Npgsql");
    }
}
