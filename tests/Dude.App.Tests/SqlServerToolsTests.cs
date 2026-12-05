using Dude.App.ViewModels;
using Dude.Sdk.Connections;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>How the SQL Server tools reach a server: the connection string of a data source's settings.</summary>
public sealed class SqlServerToolsTests
{
    [Fact]
    public void Servers_are_written_with_their_port_after_a_comma()
    {
        SqlServerTools.ServerOf("db", 1433).ShouldBe("db,1433");
        SqlServerTools.ServerOf("db", null).ShouldBe("db");
        SqlServerTools.ServerOf("db", 0).ShouldBe("db");
    }

    [Fact]
    public void Connection_strings_follow_the_settings()
    {
        var login = new SqlConnectionStringBuilder(SqlServerTools.Build(new ConnectionSettings
        {
            DriverId = "sqlserver",
            Host = "db",
            Port = 1500,
            Database = "shop",
            User = "sa",
            Password = "pw",
            ApplicationName = "Tool",
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull },
        }));
        login.DataSource.ShouldBe("db,1500");
        login.InitialCatalog.ShouldBe("shop");
        login.UserID.ShouldBe("sa");
        login.Password.ShouldBe("pw");
        login.ApplicationName.ShouldBe("Tool");
        login.Encrypt.ShouldBe(SqlConnectionEncryptOption.Mandatory);
        login.TrustServerCertificate.ShouldBeFalse();

        var windows = new SqlConnectionStringBuilder(SqlServerTools.Build(new ConnectionSettings { DriverId = "sqlserver", Host = "db", ApplicationName = null, Tls = new TlsSettings { Mode = TlsMode.Disable } }));
        windows.IntegratedSecurity.ShouldBeTrue();
        windows.InitialCatalog.ShouldBeEmpty();
        windows.ApplicationName.ShouldBe("DUDE");
        windows.Encrypt.ShouldBe(SqlConnectionEncryptOption.Optional);
        windows.TrustServerCertificate.ShouldBeTrue();

        new SqlConnectionStringBuilder(SqlServerTools.Build(new ConnectionSettings { DriverId = "sqlserver", Host = "db", User = "sa" })).Password.ShouldBeEmpty();
    }

    [Fact]
    public void Only_the_runtime_s_own_failures_escape_the_status_line()
    {
        SqlServerTools.Recoverable(new InvalidOperationException()).ShouldBeTrue();
        SqlServerTools.Recoverable(new OutOfMemoryException()).ShouldBeFalse();
        SqlServerTools.Recoverable(new StackOverflowException()).ShouldBeFalse();
        SqlServerTools.Recoverable(new AccessViolationException()).ShouldBeFalse();
        SqlServerTools.Recoverable(new InvalidProgramException()).ShouldBeFalse();
    }
}
