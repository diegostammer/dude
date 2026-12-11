using Dude.Testing;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server on Windows named by DUDE_TEST_MSSQL_WINDOWS (a connection string with a SQL login), as a test server
/// for the user-level tests of what SQL Server on Linux cannot do (the Agent's properties written to the registry, full-text
/// search, multiserver administration). Nothing is started; when the variable is not set the tests skip with a message.
/// </summary>
public class WindowsTestServer : SqlServerTestServer
{
    private readonly SqlConnectionStringBuilder? _builder;

    public WindowsTestServer()
        : this(WindowsLiveTests.Variable)
    {
    }

    /// <summary>The server named by another variable (the second, named instance: <see cref="WindowsTargetServer"/>).</summary>
    protected WindowsTestServer(string variable)
    {
        Variable = variable;
        var text = Environment.GetEnvironmentVariable(variable);
        _builder = string.IsNullOrWhiteSpace(text) ? null : new SqlConnectionStringBuilder(text);
    }

    /// <summary>The environment variable holding the connection string.</summary>
    public string Variable { get; }

    public override bool Available => _builder is not null;

    protected override bool Starts => false;

    /// <summary>"tcp:host,port" or "host,port" as SqlClient takes it, split.</summary>
    private (string Host, int Port) Address
    {
        get
        {
            var source = Builder.DataSource;
            source = source.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? source[4..] : source;
            var comma = source.IndexOf(',', StringComparison.Ordinal);
            return comma < 0 ? (source, 1433) : (source[..comma], int.Parse(source[(comma + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private SqlConnectionStringBuilder Builder => _builder ?? throw new InvalidOperationException($"{Variable} is not set.");

    public override string Host => Address.Host;

    public override int Port => Address.Port;

    public override string Login => Builder.UserID;

    public override string LoginPassword => Builder.Password;

    /// <summary>Skips the test when the server is not named (or names Windows authentication, which DUDE's tests here do not use).</summary>
    public void Require()
    {
        Assert.SkipWhen(_builder is null, $"Set {Variable} to the connection string (SQL login) of a SQL Server on Windows to run this test.");
        Assert.SkipWhen(_builder!.IntegratedSecurity, $"{Variable} names Windows authentication; these tests log in with a SQL login.");
    }
}

/// <summary>The second, named instance on the Windows test computer (DUDE_TEST_MSSQL_WINDOWS_TARGET): a multiserver target.</summary>
public sealed class WindowsTargetServer() : WindowsTestServer(Variable2)
{
    /// <summary>The variable that names the second instance.</summary>
    public const string Variable2 = "DUDE_TEST_MSSQL_WINDOWS_TARGET";
}

[CollectionDefinition(Name)]
public sealed class WindowsServerCollection : ICollectionFixture<WindowsTestServer>, ICollectionFixture<WindowsTargetServer>
{
    public const string Name = "SQL Server on Windows";
}
