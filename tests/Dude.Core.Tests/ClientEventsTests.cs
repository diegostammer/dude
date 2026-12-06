using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Dude.Core.Logging;
using Microsoft.Extensions.Logging;

namespace Dude.Core.Tests;

/// <summary>The database client libraries' events as a log channel: SqlClient's diagnostic listener, Npgsql's and MySqlConnector's activities.</summary>
public sealed class ClientEventsTests
{
    private sealed class Lines : ILogger
    {
        public List<(LogLevel Level, string Text)> Written { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>A command with only its text and connection.</summary>
    private sealed class Command(string text, DbConnection? connection) : DbCommand
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get; set; } = text;

        public override int CommandTimeout { get; set; }

        public override CommandType CommandType { get; set; }

        public override bool DesignTimeVisible { get; set; }

        public override UpdateRowSource UpdatedRowSource { get; set; }

        protected override DbConnection? DbConnection { get; set; } = connection;

        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();

        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel() => throw new NotSupportedException();

        public override int ExecuteNonQuery() => throw new NotSupportedException();

        public override object? ExecuteScalar() => throw new NotSupportedException();

        public override void Prepare() => throw new NotSupportedException();

        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    private sealed class Connection(string database) : DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;

        public override string Database => database;

        public override string DataSource => "server";

        public override string ServerVersion => "1";

        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

        public override void Close() => throw new NotSupportedException();

        public override void Open() => throw new NotSupportedException();

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

    [Fact]
    [Feature("UIUX-0121")]
    public void Sql_client_commands_are_logged_while_switched_on()
    {
        var lines = new Lines();
        using var channel = new ClientEventChannel(lines);
        using var listener = new DiagnosticListener(ClientEventChannel.SqlClientListener);
        using var other = new DiagnosticListener("Other");
        var command = new Command("SELECT 1\r\n  FROM t", new Connection("shop"));
        const string After = "Microsoft.Data.SqlClient.WriteCommandAfter";
        const string Error = "Microsoft.Data.SqlClient.WriteCommandError";

        listener.IsEnabled(After).ShouldBeFalse("nothing is recorded until switched on");
        channel.OnSqlClient(After, new { Command = command });
        lines.Written.ShouldBeEmpty();

        channel.Enabled = true;
        listener.IsEnabled(After).ShouldBeTrue();
        other.IsEnabled(After).ShouldBeFalse("only SqlClient's listener is followed");
        listener.Write(After, new { Command = command });
        listener.Write(Error, new { Command = command, Exception = new InvalidOperationException("boom") });
        listener.Write(Error, new { Command = new Command("x", null) });
        listener.Write(After, new { Command = new Command("y", null) });
        listener.Write("Microsoft.Data.SqlClient.WriteCommandBefore", new { Command = command });
        listener.Write(After, new { Other = 1 });
        listener.Write(After, null);
        lines.Written.ShouldBe([
            (LogLevel.Information, "SqlClient [shop] SELECT 1 FROM t"),
            (LogLevel.Warning, "SqlClient [shop] SELECT 1 FROM t: boom"),
            (LogLevel.Warning, "SqlClient [(null)] x: "),
            (LogLevel.Information, "SqlClient [(null)] y"),
        ]);

        // The observers' other calls do nothing.
        IObserver<DiagnosticListener> listeners = channel;
        listeners.OnCompleted();
        listeners.OnError(new InvalidOperationException());
        IObserver<KeyValuePair<string, object?>> events = channel;
        events.OnCompleted();
        events.OnError(new InvalidOperationException());
    }

    [Theory]
    [InlineData("Npgsql", "db.query.text", "db.namespace")]
    [InlineData("MySqlConnector", "db.statement", "db.name")]
    [Feature("UIUX-0121")]
    public void Npgsql_and_mysql_connector_activities_are_logged(string library, string textTag, string databaseTag)
    {
        var lines = new Lines();
        using var channel = new ClientEventChannel(lines);
        using var source = new ActivitySource(library);
        source.StartActivity("off").ShouldBeNull("nothing is recorded until switched on");

        channel.Enabled = true;
        using (var done = source.StartActivity("query")!)
        {
            done.SetTag(textTag, "SELECT 2");
            done.SetTag(databaseTag, "shop");
        }

        using (var failed = source.StartActivity("query")!)
        {
            failed.SetTag(textTag, "SELECT nope");
            failed.SetStatus(ActivityStatusCode.Error, "no such column");
        }

        using (var bare = source.StartActivity("query")!)
        {
            bare.SetTag(textTag, "SELECT 3");
            bare.SetStatus(ActivityStatusCode.Error);
        }

        using (source.StartActivity("connect"))
        {
            // No statement: not a command.
        }

        var late = source.StartActivity("query")!;
        late.SetTag(textTag, "SELECT 4");
        channel.Enabled = false;
        late.Dispose();

        lines.Written.ShouldBe([
            (LogLevel.Information, $"{library} [shop] SELECT 2"),
            (LogLevel.Warning, $"{library} [(null)] SELECT nope: no such column"),
            (LogLevel.Warning, $"{library} [(null)] SELECT 3: "),
        ]);
        using var unrelated = new ActivitySource("Other");
        unrelated.StartActivity("query").ShouldBeNull();
    }
}
