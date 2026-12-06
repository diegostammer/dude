using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Plans;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.Sdk.Tests;

public class ConnectionSettingsTests
{
    [Fact]
    public void Port_falls_back_to_the_driver_default()
    {
        var settings = new ConnectionSettings { DriverId = "postgresql" };
        settings.PortOr(5432).ShouldBe(5432);
        (settings with { Port = 0 }).PortOr(5432).ShouldBe(5432);
        (settings with { Port = 6543 }).PortOr(5432).ShouldBe(6543);
    }

    [Fact]
    public void Properties_are_case_insensitive_and_copied_on_write()
    {
        var settings = new ConnectionSettings { DriverId = "postgresql" };
        var tuned = settings.WithProperty("SslNegotiation", "direct");
        tuned.Property("sslnegotiation").ShouldBe("direct");
        settings.Property("sslnegotiation", "postgres").ShouldBe("postgres");
        tuned.WithProperty("SSLNEGOTIATION", null).Properties.ShouldBeEmpty();
    }

    [Fact]
    public void Text_form_never_contains_secrets()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "postgresql",
            Host = "db",
            Port = 5433,
            Database = "shop",
            User = "app",
            Password = "s3cret",
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull, ClientKeyPassword = "keypass", RootCertificate = "~/ca.pem", ClientCertificate = "c", ClientKey = "k", MinimumProtocol = "1.2", UseSystemTrustStore = false, TrustedCertificates = ["/etc/ca/corp.pem"] },
        };
        settings.ToString().ShouldBe("postgresql://app@db:5433/shop");
        settings.ToString().ShouldNotContain("s3cret");
        settings.ToString().ShouldNotContain("keypass");
        (settings with { User = null, Port = null }).ToString().ShouldBe("postgresql://db/shop");
        (settings with { Transport = Transport.Socket, SocketPath = "/run/postgresql" }).ToString().ShouldBe("postgresql://app@/run/postgresql/shop");
        settings.Tls.ClientKey.ShouldBe("k");
        settings.Tls.ClientCertificate.ShouldBe("c");
        settings.Tls.MinimumProtocol.ShouldBe("1.2");
        settings.Tls.UseSystemTrustStore.ShouldBeFalse();
        settings.Tls.RootCertificate.ShouldBe("~/ca.pem");
        settings.Tls.TrustedCertificates.ShouldBe(["/etc/ca/corp.pem"]);
        new TlsSettings().TrustedCertificates.ShouldBeEmpty();
        settings.ApplicationName.ShouldBe("DUDE");
        settings.ConnectTimeoutSeconds.ShouldBe(15);
        settings.CommandTimeoutSeconds.ShouldBe(0);
    }

    [Fact]
    public void Driver_info_accepts_its_url_schemes()
    {
        var info = new DriverInfo
        {
            Id = "postgresql",
            Name = "PostgreSQL",
            DefaultPort = 5432,
            UrlSchemes = ["postgresql", "postgres", "jdbc:postgresql"],
            Properties = [new DriverProperty("sslmode", DriverPropertyType.Choice, "prefer", "TLS") { Choices = ["disable", "require"], Category = "Security" }],
        };
        info.Accepts("postgres://u@h/db").ShouldBeTrue();
        info.Accepts("JDBC:postgresql://h/db").ShouldBeTrue();
        info.Accepts("mysql://h").ShouldBeFalse();
        info.Family.ShouldBe(EngineFamily.Relational);
        info.SupportsTls.ShouldBeTrue();
        info.Properties[0].Choices.Count.ShouldBe(2);
        info.Properties[0].Category.ShouldBe("Security");
        new DriverProperty("x", DriverPropertyType.Text, null, "d").Category.ShouldBe("General");
        Should.Throw<ArgumentNullException>(() => info.Accepts(null!));
    }
}

public class ServerProfileTests
{
    [Theory]
    [InlineData("PostgreSQL 9.6.24 on x86_64-pc-linux-gnu", 9, 6, 24, -1)]
    [InlineData("17beta2", 17, 0, -1, -1)]
    [InlineData("8.0", 8, 0, -1, -1)]
    [InlineData("1.2.3.4.5", 1, 2, 3, 4)]
    [InlineData("no digits", 0, 0, -1, -1)]
    [InlineData(null, 0, 0, -1, -1)]
    public void Parses_the_first_dotted_number(string? text, int major, int minor, int build, int revision)
    {
        var version = ServerProfile.ParseVersion(text);
        version.Major.ShouldBe(major);
        version.Minor.ShouldBe(minor);
        version.Build.ShouldBe(build);
        version.Revision.ShouldBe(revision);
    }

    [Fact]
    public void Answers_version_and_feature_questions()
    {
        var profile = new ServerProfile
        {
            Product = "PostgreSQL",
            Version = new Version(16, 4),
            VersionText = "16.4",
            Flavor = "TimescaleDB",
            Edition = "community",
            Features = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "procedures" },
            Settings = new Dictionary<string, string> { ["server_encoding"] = "UTF8" },
        };
        profile.AtLeast(16).ShouldBeTrue();
        profile.AtLeast(16, 5).ShouldBeFalse();
        profile.Supports("PROCEDURES").ShouldBeTrue();
        profile.Supports("merge").ShouldBeFalse();
        profile.DisplayName.ShouldBe("PostgreSQL 16.4 (TimescaleDB)");
        (profile with { Flavor = null }).DisplayName.ShouldBe("PostgreSQL 16.4");
        profile.Edition.ShouldBe("community");
        profile.Settings["server_encoding"].ShouldBe("UTF8");
        new ServerProfile { Product = "X", Version = new Version(1, 0) }.Features.ShouldBeEmpty();
    }
}

public class MetadataTests
{
    private static DbObject Shop()
    {
        var source = new DbObject(ObjectKind.DataSource, "local");
        var db = source.Add(new DbObject(ObjectKind.Database, "shop"));
        var schema = db.Add(new DbObject(ObjectKind.Schema, "public") { Owner = "app" });
        var orders = schema.Add(new DbObject(ObjectKind.Table, "orders") { Id = "16384", RowEstimate = 10, SizeBytes = 8192, Subtype = "partitioned" });
        orders.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("bigint", false, 1) { IsIdentity = true } });
        orders.Add(new DbObject(ObjectKind.Column, "Total") { Column = new ColumnDetails("numeric(10,2)", true, 2) { Default = "0", Collation = null } });
        orders.Add(new DbObject(ObjectKind.Column, "tax") { Column = new ColumnDetails("numeric", true, 3) { GeneratedExpression = "total * 0.2" } });
        orders.Add(new DbObject(ObjectKind.PrimaryKey, "orders_pkey") { Key = new KeyDetails(["id"]) });
        orders.Add(new DbObject(ObjectKind.ForeignKey, "orders_customer_fk")
        {
            Key = new KeyDetails(["customer_id"]) { ReferencedSchema = "public", ReferencedTable = "customers", ReferencedColumns = ["id"], OnDelete = "CASCADE", OnUpdate = "NO ACTION", Deferrable = true },
        });
        orders.Add(new DbObject(ObjectKind.Index, "orders_total_idx") { Index = new IndexDetails(["total"], false) { Method = "btree", Predicate = "total > 0" } });
        schema.Add(new DbObject(ObjectKind.Function, "total_of") { Routine = new RoutineDetails("p_id bigint", "numeric") { Language = "sql", Volatility = "stable", ReturnsSet = false } });
        return source;
    }

    [Fact]
    public void Builds_a_navigable_tree()
    {
        var source = Shop();
        var orders = source.Descendants().Single(o => o.Name == "orders");
        orders.Path.ShouldBe(["shop", "public", "orders"]);
        orders.ToString().ShouldBe("Table shop.public.orders");
        orders.Ancestor(ObjectKind.Database)!.Name.ShouldBe("shop");
        orders.Ancestor(ObjectKind.Table).ShouldBeSameAs(orders);
        orders.Ancestor(ObjectKind.Role).ShouldBeNull();
        orders.SchemaName.ShouldBe("public");
        source.Descendants().Single(o => o.Kind == ObjectKind.Database).SchemaName.ShouldBeNull();
        orders.ChildrenOf(ObjectKind.Column).Count().ShouldBe(3);
        orders.Find(ObjectKind.Column, "Total")!.Column!.Default.ShouldBe("0");
        orders.Find(ObjectKind.Column, "total")!.Name.ShouldBe("Total");
        orders.Find(ObjectKind.Column, "missing").ShouldBeNull();
        orders.Find(ObjectKind.Column, "tax")!.Column!.IsGenerated.ShouldBeTrue();
        orders.Find(ObjectKind.Column, "id")!.Column!.IsGenerated.ShouldBeFalse();
        orders.Find(ObjectKind.ForeignKey, "orders_customer_fk")!.Key!.ReferencedColumns.ShouldBe(["id"]);
        orders.Find(ObjectKind.Index, "orders_total_idx")!.Index!.IsPrimary.ShouldBeFalse();
        source.Descendants().Count().ShouldBe(11);
        orders.Subtype.ShouldBe("partitioned");
        orders.Level.ShouldBe(IntrospectionLevel.Full);

        // A detached subtree (no data source above it) still has a path.
        var loose = new DbObject(ObjectKind.Schema, "s");
        loose.Add(new DbObject(ObjectKind.Table, "t")).Path.ShouldBe(["s", "t"]);
    }

    [Fact]
    public void Children_move_between_parents_and_can_be_replaced_or_removed()
    {
        var source = Shop();
        var schema = source.Descendants().Single(o => o.Kind == ObjectKind.Schema);
        var other = new DbObject(ObjectKind.Schema, "archive");
        var orders = schema.Find(ObjectKind.Table, "orders")!;
        other.Add(orders);
        orders.Parent.ShouldBeSameAs(other);
        schema.Find(ObjectKind.Table, "orders").ShouldBeNull();

        var fresh = new DbObject(ObjectKind.Table, "orders") { Comment = "refreshed" };
        other.Replace(fresh).ShouldBeSameAs(fresh);
        other.Children.Single().Comment.ShouldBe("refreshed");
        orders.Parent.ShouldBeNull();

        var added = new DbObject(ObjectKind.View, "v");
        other.Replace(added);
        other.Children.Count.ShouldBe(2);

        var moved = schema.Add(new DbObject(ObjectKind.Table, "moved"));
        other.Replace(moved);
        moved.Parent.ShouldBeSameAs(other);
        schema.Find(ObjectKind.Table, "moved").ShouldBeNull();
        var movedAgain = new DbObject(ObjectKind.View, "v");
        schema.Add(movedAgain);
        other.Replace(movedAgain);
        schema.Find(ObjectKind.View, "v").ShouldBeNull();

        other.Remove(fresh).ShouldBeTrue();
        other.Remove(fresh).ShouldBeFalse();
        fresh.Parent.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => other.Add(null!));
        Should.Throw<ArgumentNullException>(() => other.Replace(null!));
        Should.Throw<ArgumentNullException>(() => other.Remove(null!));
    }

    [Fact]
    public void Inspection_scope_defaults_to_all_user_schemas()
    {
        InspectionScope.All.Schemas.ShouldBeEmpty();
        InspectionScope.All.IncludeSystem.ShouldBeFalse();
        InspectionScope.All.Level.ShouldBe(IntrospectionLevel.Full);
        InspectionScope.Of("public", "sales").Schemas.ShouldBe(["public", "sales"]);
    }
}

public class PlanTests
{
    [Fact]
    public void Computes_exclusive_time_cost_and_estimate_ratio()
    {
        var scan = new PlanNode("Seq Scan") { Relation = "orders", TotalCost = 40, EstimatedRows = 100, ActualRows = 50, ActualTotalMs = 2, Loops = 3, ActualStartupMs = 0.1, StartupCost = 0 };
        var index = new PlanNode("Index Scan") { Index = "orders_pkey", TotalCost = 10, ActualTotalMs = 1 };
        var join = new PlanNode("Hash Join") { TotalCost = 100, ActualTotalMs = 10, EstimatedRows = 10, ActualRows = 10 };
        join.Children.Add(scan);
        join.Children.Add(index);
        join.Details["Hash Cond"] = "(a.id = b.id)";

        join.ExclusiveMs.ShouldBe(3); // 10 - (2*3) - 1
        join.ExclusiveCost.ShouldBe(50);
        scan.EstimateRatio.ShouldBe(1.5);
        join.EstimateRatio.ShouldBe(1);
        index.EstimateRatio.ShouldBeNull();
        new PlanNode("x") { ActualRows = 1, EstimatedRows = 0 }.EstimateRatio.ShouldBeNull();
        new PlanNode("x").ExclusiveMs.ShouldBeNull();
        new PlanNode("x").ExclusiveCost.ShouldBeNull();
        new PlanNode("x") { ActualTotalMs = 1 }.ExclusiveMs.ShouldBe(1);
        var negative = new PlanNode("Gather") { TotalCost = 1, ActualTotalMs = 1 };
        negative.Children.Add(new PlanNode("Parallel") { TotalCost = 5, ActualTotalMs = 4 });
        negative.ExclusiveMs.ShouldBe(0);
        negative.ExclusiveCost.ShouldBe(0);
        join.Descendants().Select(n => n.Operation).ShouldBe(["Hash Join", "Seq Scan", "Index Scan"]);
        scan.Relation.ShouldBe("orders");
        index.Index.ShouldBe("orders_pkey");
        scan.StartupCost.ShouldBe(0);
        scan.ActualStartupMs.ShouldBe(0.1);

        var plan = new QueryPlan(join, "[]", "json") { Analyzed = true, PlanningMs = 0.2, ExecutionMs = 10 };
        plan.Analyzed.ShouldBeTrue();
        plan.PlanningMs.ShouldBe(0.2);
        plan.ExecutionMs.ShouldBe(10);
        var options = new ExplainOptions { Analyze = true, Buffers = true, Verbose = true, Settings = true };
        (options.Analyze && options.Buffers && options.Verbose && options.Settings).ShouldBeTrue();
        options.Format.ShouldBeNull("null picks the richest format the server has");
        (options with { Format = "tree" }).Format.ShouldBe("tree");
    }
}

public class MonitorContractTests
{
    private sealed class Minimal : IServerMonitor
    {
        public Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Monitors_without_variables_list_none()
    {
        IServerMonitor monitor = new Minimal();
        (await monitor.ListVariablesAsync(VariableKind.Settings, TestContext.Current.CancellationToken)).ShouldBeEmpty();
        (await monitor.ListVariablesAsync(VariableKind.Status, TestContext.Current.CancellationToken)).ShouldBeEmpty();
        var variable = new ServerVariable("max_connections", "151") { Description = "Most clients at once", Category = "Connections" };
        variable.Scope.ShouldBe("global");
        (variable with { Scope = "session" }).Scope.ShouldBe("session");
        variable.Description.ShouldBe("Most clients at once");
        variable.Category.ShouldBe("Connections");
    }
}

public class SessionModelTests
{
    [Fact]
    public void Execution_model_has_sensible_defaults()
    {
        var options = new ExecutionOptions();
        options.ChunkSize.ShouldBe(500);
        options.MaxRows.ShouldBe(0);
        options.SavepointOnError.ShouldBeTrue();
        options.Parameters.ShouldBeEmpty();
        options.TimeoutSeconds.ShouldBe(0);
        options.MaxValueLength.ShouldBe(0);

        new RequestCompleted(TimeSpan.Zero, null, false).Succeeded.ShouldBeTrue();
        new RequestCompleted(TimeSpan.Zero, new ServerMessage(MessageSeverity.Error, "boom"), false).Succeeded.ShouldBeFalse();
        new RequestCompleted(TimeSpan.Zero, null, true).Succeeded.ShouldBeFalse();

        var column = new ColumnInfo { Ordinal = 0, Name = "id", TypeName = "int4", Source = new ColumnSource("public", "t", "id"), IsKey = true, IsGenerated = false, IsNullable = false, Length = 4, Precision = 32, Scale = 0 };
        column.ClrType.ShouldBe(typeof(object));
        column.Source!.Table.ShouldBe("t");
        var message = new ServerMessage(MessageSeverity.Notice, "hi") { Code = "00000", Position = 3, Detail = "d", Hint = "h", Channel = "jobs" };
        message.Channel.ShouldBe("jobs");
        new MessageEvent(message).Message.ShouldBe(message);
        new TransactionChanged(TransactionStatus.Failed).Status.ShouldBe(TransactionStatus.Failed);
        new ResultSetCompleted(0, 10, true).Truncated.ShouldBeTrue();
        new RowsAffected(3, "UPDATE 3").CommandTag.ShouldBe("UPDATE 3");
        new RowsChunk(0, [new object?[] { 1 }]).Rows.Count.ShouldBe(1);
        new ResultSetStarted(0, [column]).Columns.Single().ShouldBe(column);
        new QueryParameter("p", 1, "int4").TypeName.ShouldBe("int4");
        new TruncatedValue("abc", 10).ToString().ShouldBe("abc…");
        new TruncatedValue(new byte[] { 1, 2 }, 10).ToString().ShouldBe("[10 bytes] 0102…");
        new UnreadableValue("mytype", "(1,2)", "no converter").ToString().ShouldBe("(1,2)");
    }

    [Fact]
    public void Monitoring_records_carry_their_data()
    {
        var session = new ServerSession("42") { User = "app", Database = "shop", ClientAddress = "10.0.0.1", Application = "DUDE", State = "active", Query = "select 1", QueryStart = DateTimeOffset.UnixEpoch, TransactionStart = DateTimeOffset.UnixEpoch, BackendStart = DateTimeOffset.UnixEpoch, WaitEvent = "Lock", BlockedBy = ["7"], IsCurrent = true };
        session.BlockedBy.ShouldBe(["7"]);
        new ServerSession("1").BlockedBy.ShouldBeEmpty();
        var lockInfo = new ServerLock("42", "relation", "AccessShareLock", true) { Relation = "orders", Database = "shop", Query = "select" };
        lockInfo.Granted.ShouldBeTrue();
        new ServerMetric("connections", 3).Group.ShouldBe("General");
        new ServerMetric("hit", 99, "%") { Group = "Cache" }.Unit.ShouldBe("%");
    }
}

public class DialectTests
{
    private sealed class NullText
    {
        public override string? ToString() => null;
    }

    private static readonly SqlDialect Pg = new()
    {
        Name = "PostgreSQL",
        IdentifierCase = IdentifierCase.Lower,
        ReservedWords = SqlDialect.Words("select from user order"),
        NestedBlockComments = true,
        DollarQuotedStrings = true,
        EscapeStringPrefixes = "Ee",
    };

    private static readonly SqlDialect Upper = new() { Name = "Standard" };

    private static readonly SqlDialect MySql = new() { Name = "MySQL", IdentifierOpenQuote = '`', IdentifierCloseQuote = '`', IdentifierCase = IdentifierCase.Preserve, BackslashEscapes = true, ExtraLineComments = ["#"] };

    [Theory]
    [InlineData("orders", false)]
    [InlineData("Orders", true)]
    [InlineData("order", true)]
    [InlineData("1st", true)]
    [InlineData("_tmp$1", false)]
    [InlineData("with space", true)]
    [InlineData("", true)]
    public void Postgres_quotes_only_when_needed(string name, bool needs) => Pg.NeedsQuotes(name).ShouldBe(needs);

    [Fact]
    public void Quoting_and_folding_follow_the_engine()
    {
        Pg.Quote("a\"b").ShouldBe("\"a\"\"b\"");
        Pg.QuoteIfNeeded("Orders").ShouldBe("\"Orders\"");
        Pg.Qualify("public", null, "", "Orders").ShouldBe("public.\"Orders\"");
        Pg.Unquote("\"Mixed\"\"Case\"").ShouldBe("Mixed\"Case");
        Pg.Unquote("Orders").ShouldBe("orders");
        Pg.Unquote("\"").ShouldBe("\"");
        Upper.Fold("orders").ShouldBe("ORDERS");
        Upper.NeedsQuotes("orders").ShouldBeTrue();
        Upper.NeedsQuotes("ORDERS").ShouldBeFalse();
        MySql.Fold("Orders").ShouldBe("Orders");
        MySql.NeedsQuotes("Orders").ShouldBeFalse();
        MySql.Quote("a`b").ShouldBe("`a``b`");
        Pg.ColumnList(["id", "Name"]).ShouldBe("id, \"Name\"");
        SqlDialect.Words(" a  b\nc ").Count.ShouldBe(3);
        Upper.StatementSeparator.ShouldBe(";");
        Upper.BatchSeparator.ShouldBeNull();
        Upper.ProceduralBlocks.ShouldBeFalse();
        Upper.Keywords.ShouldBeEmpty();
        Upper.DataTypes.ShouldBeEmpty();
        Upper.Functions.ShouldBeEmpty();
        Pg.NestedBlockComments.ShouldBeTrue();
        Pg.DollarQuotedStrings.ShouldBeTrue();
        Pg.EscapeStringPrefixes.ShouldBe("Ee");
        MySql.ExtraLineComments.ShouldBe(["#"]);
        Should.Throw<ArgumentNullException>(() => Pg.Fold(null!));
        Should.Throw<ArgumentNullException>(() => Pg.NeedsQuotes(null!));
        Should.Throw<ArgumentNullException>(() => Pg.Quote(null!));
        Should.Throw<ArgumentNullException>(() => Pg.Unquote(null!));
        Should.Throw<ArgumentNullException>(() => Pg.StringLiteral(null!));
        Should.Throw<ArgumentNullException>(() => Pg.BinaryLiteral(null!));
        Should.Throw<ArgumentNullException>(() => Pg.ColumnList(null!));
        Should.Throw<ArgumentNullException>(() => SqlDialect.Words(null!));
    }

    [Fact]
    public void Literals_cover_common_types()
    {
        Pg.Literal(null).ShouldBe("NULL");
        Pg.Literal(DBNull.Value).ShouldBe("NULL");
        Pg.Literal(true).ShouldBe("TRUE");
        Pg.Literal(false).ShouldBe("FALSE");
        Pg.Literal(42).ShouldBe("42");
        Pg.Literal(42L).ShouldBe("42");
        Pg.Literal((byte)7).ShouldBe("7");
        Pg.Literal(1.5).ShouldBe("1.5");
        Pg.Literal(0.25f).ShouldBe("0.25");
        Pg.Literal(double.NaN).ShouldBe("'NaN'");
        Pg.Literal(double.PositiveInfinity).ShouldBe("'Infinity'");
        Pg.Literal(double.NegativeInfinity).ShouldBe("'-Infinity'");
        Pg.Literal(12.50m).ShouldBe("12.50");
        Pg.Literal(new DateTime(2026, 12, 2)).ShouldBe("'2026-12-02'");
        Pg.Literal(new DateTime(2026, 12, 2, 10, 30, 0)).ShouldBe("'2026-12-02 10:30:00'");
        Pg.Literal(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)).ShouldBe("'2026-12-02 00:00:00'");
        Pg.Literal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(-3))).ShouldBe("'2026-12-02 10:00:00-03:00'");
        Pg.Literal(new DateOnly(2026, 1, 5)).ShouldBe("'2026-01-05'");
        Pg.Literal(new TimeOnly(8, 5, 1)).ShouldBe("'08:05:01'");
        Pg.Literal(TimeSpan.FromMinutes(90)).ShouldBe("'01:30:00'");
        Pg.Literal(Guid.Empty).ShouldBe("'00000000-0000-0000-0000-000000000000'");
        Pg.Literal(new byte[] { 0xCA, 0xFE }).ShouldBe("X'CAFE'");
        Pg.Literal("it's").ShouldBe("'it''s'");
        Pg.Literal(new Uri("https://dude.dev")).ShouldBe("'https://dude.dev/'");
        Pg.Literal(new NullText()).ShouldBe("''");
        MySql.Literal("a\\b'c").ShouldBe("'a\\\\b''c'");
        Upper.LimitClause(10).ShouldBe("FETCH FIRST 10 ROWS ONLY");
        Upper.LimitClause(10, 20).ShouldBe("OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY");
    }
}

public class DmlBuilderTests
{
    private static readonly SqlDialect Pg = new() { Name = "PostgreSQL", IdentifierCase = IdentifierCase.Lower };

    private sealed class Dollar(SqlDialect dialect) : DmlBuilder(dialect)
    {
        public override string ParameterMarker(int index) => "$" + index;

        protected override string SingleRowSuffix(RowChange change) => " /* one row */";

        protected override QueryParameter CreateParameter(object? value, int index) =>
            new(null, value, value is string ? "unknown" : null);
    }

    [Fact]
    public void Insert_binds_values_and_previews_them()
    {
        var table = new TableRef("public", "Orders");
        var change = new RowChange(ChangeKind.Insert, table)
        {
            Values = [new CellAssignment("id", 1), CellAssignment.Default("created"), CellAssignment.Sql("uid", "gen_random_uuid()"), new CellAssignment("note", "it's")],
        };
        var statement = new DmlBuilder(Pg).Build(change);
        statement.Sql.ShouldBe("INSERT INTO public.\"Orders\" (id, created, uid, note) VALUES (@p1, DEFAULT, gen_random_uuid(), @p2)");
        statement.Preview.ShouldBe("INSERT INTO public.\"Orders\" (id, created, uid, note) VALUES (1, DEFAULT, gen_random_uuid(), 'it''s')");
        statement.Parameters.Select(p => p.Value).ShouldBe([1, (object)"it's"]);
        new DmlBuilder(Pg).Build(new RowChange(ChangeKind.Insert, table)).Sql.ShouldBe("INSERT INTO public.\"Orders\" DEFAULT VALUES");
        table.ToSql(Pg).ShouldBe("public.\"Orders\"");
        Should.Throw<ArgumentNullException>(() => table.ToSql(null!));
    }

    [Fact]
    public void Update_and_delete_match_rows_by_key_including_nulls()
    {
        var table = new TableRef(null, "orders");
        var update = new RowChange(ChangeKind.Update, table)
        {
            Key = [new("id", 7), new("region", null)],
            Values = [new CellAssignment("total", 9.5m), new CellAssignment("note", null)],
        };
        var builder = new Dollar(Pg);
        var statement = builder.Build(update);
        statement.Sql.ShouldBe("UPDATE orders SET total = $1, note = $2 WHERE id = $3 AND region IS NULL");
        statement.Preview.ShouldBe("UPDATE orders SET total = 9.5, note = NULL WHERE id = 7 AND region IS NULL");
        builder.Build(update with { Values = [new CellAssignment("note", "x")] }).Parameters.Select(p => p.TypeName).ShouldBe(["unknown", null]);

        var delete = new RowChange(ChangeKind.Delete, table) { Key = [new("id", 7), new("seen", DBNull.Value)], KeyIsUnique = false };
        builder.Build(delete).Sql.ShouldBe("DELETE FROM orders WHERE id = $1 AND seen IS NULL /* one row */");
        new DmlBuilder(Pg).Build(delete).Sql.ShouldBe("DELETE FROM orders WHERE id = @p1 AND seen IS NULL");
    }

    [Fact]
    public void Refuses_changes_it_cannot_target()
    {
        var table = new TableRef(null, "orders");
        Should.Throw<InvalidOperationException>(() => new DmlBuilder(Pg).Build(new RowChange(ChangeKind.Delete, table)))
            .Message.ShouldContain("delete a row of orders");
        Should.Throw<InvalidOperationException>(() => new DmlBuilder(Pg).Build(new RowChange(ChangeKind.Update, table) { Key = [new("id", 1)] }));
        Should.Throw<ArgumentNullException>(() => new DmlBuilder(null!));
        Should.Throw<ArgumentNullException>(() => new DmlBuilder(Pg).Build(null!));
    }
}

public class DriverContractTests
{
    private sealed class Minimal : IDriver
    {
        public DriverInfo Info => throw new NotSupportedException();

        public SqlDialect Dialect { get; } = new() { Name = "Minimal" };

        public ConnectionSettings ParseUrl(string url) => throw new NotSupportedException();

        public string BuildUrl(ConnectionSettings settings) => throw new NotSupportedException();

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    [Feature("CONN-0285")]
    public async Task Drivers_find_no_servers_unless_their_engine_can_be_discovered()
    {
        IDriver driver = new Minimal();
        (await driver.DiscoverAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken)).ShouldBeEmpty();
        new DiscoveredServer("h", 1, "n", "d").Properties.ShouldBeEmpty();
    }

    [Fact]
    public void Drivers_get_the_generic_dml_builder_unless_they_provide_their_own()
    {
        IDriver driver = new Minimal();
        var builder = driver.CreateDmlBuilder();
        builder.Dialect.ShouldBeSameAs(driver.Dialect);
        builder.ParameterMarker(1).ShouldBe("@p1");
        driver.Dialect.RowIdColumn.ShouldBeNull();
        driver.Dialect.RowIdSelect.ShouldBeNull();
        driver.BackupTools.ShouldBeNull("drivers without native dump tools have none");
        driver.Designer.ShouldBeNull("drivers without an object designer have none");
        driver.ModelSql.ShouldBeNull("drivers without model engineering have none");
        driver.Debugger.ShouldBeNull("drivers without a routine debugger have none");
        driver.RoutineCaller.ShouldBeNull("drivers without a routine caller have none");
        driver.CannotConnectHere(new ConnectionSettings { DriverId = "m", Transport = Transport.Socket }).ShouldBeNull("drivers can use every transport they offer unless they say otherwise");
        Should.NotThrow(driver.ClearPools, "drivers without a pool have nothing to clear");
    }

    [Fact]
    public void Schemas_are_databases_only_where_the_driver_says_so()
    {
        new DriverInfo { Id = "postgresql", Name = "PostgreSQL" }.SchemasAreDatabases.ShouldBeFalse();
        new DriverInfo { Id = "mysql", Name = "MySQL", SchemasAreDatabases = true }.SchemasAreDatabases.ShouldBeTrue();
    }

    [Fact]
    public void Expired_passwords_have_their_own_exception_and_a_replacement_setting()
    {
        new PasswordExpiredException().Message.ShouldBe("The password has expired and must be changed.");
        new PasswordExpiredException("expired").Message.ShouldBe("expired");
        var inner = new InvalidOperationException("1820");
        new PasswordExpiredException("expired", inner).InnerException.ShouldBeSameAs(inner);
        var settings = new ConnectionSettings { DriverId = "mysql", Password = "old", NewPassword = "new" };
        settings.NewPassword.ShouldBe("new");
        settings.ToString().ShouldNotContain("new");
    }
}

public class BackupContractTests
{
    [Fact]
    [Feature("BKUP-0010")]
    public void Dump_objects_name_a_schema_or_one_of_its_tables_and_commands_keep_secrets_apart()
    {
        new Backup.DumpObject("sales").ToString().ShouldBe("sales");
        new Backup.DumpObject("sales", "orders").ToString().ShouldBe("sales.orders");
        var options = new Backup.DumpOptions { File = "a.sql" };
        (options.Format, options.Content, options.Consistency, options.Jobs).ShouldBe((Backup.DumpFormat.Plain, Backup.DumpContent.SchemaAndData, Backup.DumpConsistency.SingleTransaction, 1));
        new Backup.RestoreOptions { File = "a" }.ExitOnError.ShouldBeTrue();
        new Backup.GlobalsOptions { File = "g" }.RolesOnly.ShouldBeFalse();
        var command = new Backup.NativeCommand("pg_dump", ["--file=/tmp/a b"]);
        (command.Environment.Count, command.Secrets.Count, command.PathArguments.Count).ShouldBe((0, 0, 0));
        Backup.NativeCommand.SplitPath("--file=/tmp/a b").ShouldBe(("--file=", "/tmp/a b"));
        Backup.NativeCommand.SplitPath("/tmp/a=b").ShouldBe((string.Empty, "/tmp/a=b"));
        Backup.NativeCommand.SplitPath("--verbose").ShouldBe((string.Empty, "--verbose"));
        Should.Throw<ArgumentNullException>(() => Backup.NativeCommand.SplitPath(null!));
    }

    [Fact]
    public void Tools_serve_every_product_with_the_four_dump_formats_unless_they_say_otherwise()
    {
        Backup.INativeBackupTools tools = new MinimalTools();
        tools.ForProduct("MariaDB").ShouldBeSameAs(tools);
        tools.DumpsGlobals.ShouldBeTrue();
        tools.Formats.ShouldBe([Backup.DumpFormat.Plain, Backup.DumpFormat.Custom, Backup.DumpFormat.Directory, Backup.DumpFormat.Tar]);
        var command = new Backup.NativeCommand("mysql", []) { Input = "secret", FailurePrefix = "ERROR " };
        (command.Input, command.FailurePrefix).ShouldBe(("secret", "ERROR "));
    }

    private sealed class MinimalTools : Backup.INativeBackupTools
    {
        public IReadOnlyList<string> ToolNames => [];

        public Backup.NativeCommand Dump(ConnectionSettings settings, Backup.DumpOptions options) => throw new NotSupportedException();

        public Backup.NativeCommand Restore(ConnectionSettings settings, Backup.RestoreOptions options) => throw new NotSupportedException();

        public Backup.NativeCommand DumpGlobals(ConnectionSettings settings, Backup.GlobalsOptions options) => throw new NotSupportedException();

        public string? FlagOf(string option) => null;

        public Backup.DumpFormat? DetectFormat(string path) => null;
    }
}

public class DesignContractTests
{
    [Fact]
    [Feature("DSGN-0020")]
    public void Fields_show_when_another_field_has_one_of_the_wanted_values()
    {
        var plain = new Design.DesignField("name", Design.DesignFieldType.Text);
        plain.IsVisible(new Dictionary<string, string>()).ShouldBeTrue();
        var bound = new Design.DesignField("from", Design.DesignFieldType.Text) { VisibleWhen = "default=false|maybe" };
        bound.IsVisible(new Dictionary<string, string> { ["default"] = "false" }).ShouldBeTrue();
        bound.IsVisible(new Dictionary<string, string> { ["default"] = "maybe" }).ShouldBeTrue();
        bound.IsVisible(new Dictionary<string, string> { ["default"] = "true" }).ShouldBeFalse();
        bound.IsVisible(new Dictionary<string, string>()).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => bound.IsVisible(null!));
        (plain.Choices.Count, plain.Required, plain.Value).ShouldBe((0, false, string.Empty));

        var form = new Design.DesignForm("schema", [plain with { Value = "sales" }]);
        form.IsEdit.ShouldBeFalse();
        form.Values().ShouldBe(new Dictionary<string, string> { ["name"] = "sales" });
        (form with { Target = new DbObject(ObjectKind.Schema, "sales") }).IsEdit.ShouldBeTrue();
        form.Context.ShouldBeNull();
        new Design.DesignAction("drop", "DROP SCHEMA x;").Destructive.ShouldBeFalse();
    }
}

public class DebuggingContractTests
{
    [Fact]
    [Feature("DBUG-0012")]
    public void A_state_shows_its_selected_frame_and_nothing_once_finished()
    {
        var frames = new[] { new Debugging.DebugFrame(0, "inner()", "2", 5, string.Empty), new Debugging.DebugFrame(1, "outer(int)", "1", 8, "n=3") };
        var paused = new Debugging.DebugState
        {
            Stack = frames,
            SelectedFrame = 1,
            Variables = [new Debugging.DebugVariable("n", true, "integer", "3", 0)],
            Source = "BEGIN",
        };
        paused.Frame.ShouldBe(frames[1]);
        (paused.Finished, paused.Result, paused.Error, paused.Variables[0].IsArgument).ShouldBe((false, (string?)null, (string?)null, true));
        new Routines.RoutineParameter("total", "int", Routines.ParameterMode.Out).IsInput.ShouldBeFalse();
        new Routines.RoutineParameter("n", "int").IsInput.ShouldBeTrue();
        new Routines.RoutineArgument(null).UseDefault.ShouldBeFalse();
        var finished = new Debugging.DebugState { Finished = true, Result = "6" };
        (finished.Frame, finished.Stack.Count, finished.Variables.Count, finished.Source).ShouldBe(((Debugging.DebugFrame?)null, 0, 0, string.Empty));
    }
}
