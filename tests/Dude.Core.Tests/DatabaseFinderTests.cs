using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

public class DatabaseFinderTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>Reads postgresql:// and jdbc:postgresql:// URLs (enough of them for the finder).</summary>
    private sealed class UrlDriver : IDriver
    {
        public DriverInfo Info { get; } = new() { Id = "postgresql", Name = "PostgreSQL", UrlSchemes = ["postgresql", "postgres", "jdbc:postgresql"] };

        public SqlDialect Dialect { get; } = new() { Name = "pg" };

        public ConnectionSettings ParseUrl(string url)
        {
            var uri = new Uri(url.StartsWith("jdbc:", StringComparison.Ordinal) ? url[5..] : url);
            if (uri.Host == "broken")
            {
                throw new FormatException("broken");
            }

            var user = uri.UserInfo.Split(':');
            return new ConnectionSettings
            {
                DriverId = "postgresql",
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : null,
                Database = uri.AbsolutePath.Trim('/'),
                User = user[0].Length == 0 ? null : user[0],
                Password = user.Length > 1 ? user[1] : null,
                Tls = new TlsSettings { Mode = uri.Query.Contains("sslmode=require", StringComparison.Ordinal) ? TlsMode.Require : TlsMode.Prefer },
            };
        }

        public string BuildUrl(ConnectionSettings settings) => "postgresql://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static readonly DriverRegistry Drivers = new DriverRegistry().Register(new UrlDriver());

    private string Write(string relative, string text)
    {
        var path = _dir.Combine(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    [Feature("CONN-0315")]
    public void A_project_folder_is_scanned_for_database_settings()
    {
        Write(".env", """
            # comment
            DATABASE_URL="postgresql://app:secret@db.example.com:6543/shop?sslmode=require"
            export REPLICA_DATABASE_URL=postgres://reader@replica/shop
            BROKEN_DATABASE_URL=postgresql://broken/x
            OTHER_DATABASE_URL=mysql://nobody/x
            PGHOST=pg.local
            PGPORT=5433
            PGDATABASE=orders
            PGUSER=ops
            PGPASSWORD='pg-secret'
            NOVALUE
            """);
        Write(".env.local", "PGDATABASE=onlydb\n");
        Write("api/appsettings.json", """
            {
              // comments and trailing commas are fine
              "ConnectionStrings": {
                "Main": "Host=db1;Port=5434;Database=main;Username=api;Password=api-pw",
                "Legacy": "Server=db2;Initial Catalog=legacy;User ID=old",
                "Plain": "Server=db3;User=plain",
                "Url": "postgresql://url@db4/urlbase",
                "Nothing": null,
                "Sqlite": "Data Source=app.db",
              },
            }
            """);
        Write("api/appsettings.Development.json", "{ }");
        Write("svc/src/main/resources/application.properties", """
            spring.datasource.url=jdbc:postgresql://spring-db:5435/spring
            spring.datasource.username=springer
            spring.datasource.password=spring-pw
            """);
        Write("svc/application-test.properties", "spring.datasource.url=jdbc:h2:mem:test\n");
        Write("svc/application-other.properties", "server.port=8080\n");
        Write("docker-compose.yml", """
            version: "3.9"

            # services follow
            services:
              db:
                image: "postgres:17-alpine"
                ports:
                  - "127.0.0.1:5440:5432"
                  - 8080:80
                environment:
                  POSTGRES_USER: shop
                  POSTGRES_PASSWORD: "compose-pw"
                  POSTGRES_DB: shopdb
                healthcheck:
                  test: ["CMD", "pg_isready"]
                  POSTGRES_DB: not-environment
              tsdb:
                image: timescale/timescaledb:latest-pg17
                environment:
                  - POSTGRES_PASSWORD=ts-pw
                ports:
                  - "5441:5432/tcp"
              web:
                image: nginx
                ports:
                  - "80:80"
              plain:
                image: postgres
                environment:
                  - JUSTANAME
            volumes:
              data:
            """);
        Write("compose.yaml", "services:\n  cache:\n    image: redis\n");
        Write("node_modules/pkg/.env", "DATABASE_URL=postgresql://skipped/x\n");
        Write("a/b/c/d/e/.env", "DATABASE_URL=postgresql://too-deep/x\n");
        Write("README.md", "DATABASE_URL=postgresql://not-a-settings-file/x\n");

        var found = DatabaseFinder.Scan(_dir.Path, Drivers);
        string Origins() => string.Join(", ", found.Select(f => f.Origin));
        found.Select(f => f.Source.Name).ShouldBe(
            ["DATABASE_URL", "REPLICA_DATABASE_URL", "PGHOST", "PGHOST", "db", "tsdb", "plain", "Main", "Legacy", "Plain", "Url", "spring.datasource"], Origins());

        var url = found[0];
        url.Origin.ShouldBe(".env");
        url.Source.ShouldSatisfyAllConditions(s => s.Host.ShouldBe("db.example.com"), s => s.Port.ShouldBe(6543), s => s.Database.ShouldBe("shop"), s => s.User.ShouldBe("app"), s => s.Tls.Mode.ShouldBe(TlsMode.Require));
        url.Password.ShouldBe("secret");
        found[1].Source.Host.ShouldBe("replica");
        found[2].ShouldSatisfyAllConditions(f => f.Source.Host.ShouldBe("pg.local"), f => f.Source.Port.ShouldBe(5433), f => f.Source.Database.ShouldBe("orders"), f => f.Source.User.ShouldBe("ops"), f => f.Password.ShouldBe("pg-secret"));
        found[3].ShouldSatisfyAllConditions(f => f.Origin.ShouldBe(".env.local"), f => f.Source.Host.ShouldBe("localhost"), f => f.Source.Database.ShouldBe("onlydb"));

        var compose = found[4];
        compose.Origin.ShouldBe("docker-compose.yml (db)");
        compose.Source.ShouldSatisfyAllConditions(s => s.Host.ShouldBe("localhost"), s => s.Port.ShouldBe(5440), s => s.Database.ShouldBe("shopdb"), s => s.User.ShouldBe("shop"));
        compose.Password.ShouldBe("compose-pw");
        found[5].ShouldSatisfyAllConditions(f => f.Source.Port.ShouldBe(5441), f => f.Source.User.ShouldBe("postgres"), f => f.Source.Database.ShouldBe("postgres"), f => f.Password.ShouldBe("ts-pw"));
        found[6].Source.Port.ShouldBe(5432);

        found[7].ShouldSatisfyAllConditions(f => f.Origin.ShouldBe(Path.Combine("api", "appsettings.json")), f => f.Source.Host.ShouldBe("db1"), f => f.Source.Port.ShouldBe(5434),
            f => f.Source.Database.ShouldBe("main"), f => f.Source.User.ShouldBe("api"), f => f.Password.ShouldBe("api-pw"));
        found[8].Source.ShouldSatisfyAllConditions(s => s.Host.ShouldBe("db2"), s => s.Database.ShouldBe("legacy"), s => s.User.ShouldBe("old"), s => s.Port.ShouldBeNull());
        found[9].Source.User.ShouldBe("plain");
        found[10].Source.Database.ShouldBe("urlbase");
        found[11].ShouldSatisfyAllConditions(f => f.Source.Host.ShouldBe("spring-db"), f => f.Source.User.ShouldBe("springer"), f => f.Password.ShouldBe("spring-pw"));

        Should.Throw<ArgumentNullException>(() => DatabaseFinder.Scan(null!, Drivers));
        Should.Throw<ArgumentNullException>(() => DatabaseFinder.Scan(_dir.Path, null!));
        Should.Throw<ArgumentNullException>(() => DatabaseFinder.Read(null!, Drivers));
        Should.Throw<ArgumentNullException>(() => DatabaseFinder.Read("x", null!));
    }

    [Fact]
    [Feature("CONN-0160")]
    public void Connections_of_pgadmin_and_dbeaver_are_read()
    {
        var pgadmin = Write("export/servers.json", """
            {"Servers": {
              "1": {"Name": "Billing", "Group": "Production", "Host": "billing.example.com", "Port": 5433, "MaintenanceDB": "billing", "Username": "ops", "SSLMode": "verify-full"},
              "2": {"Host": "nameless"},
              "3": null
            }}
            """);
        var found = DatabaseFinder.Read(pgadmin, Drivers);
        found[0].ShouldSatisfyAllConditions(
            f => f.Origin.ShouldBe("servers.json (Billing)"),
            f => f.Source.Folder.ShouldBe("Production"),
            f => f.Source.Port.ShouldBe(5433),
            f => f.Source.Database.ShouldBe("billing"),
            f => f.Source.User.ShouldBe("ops"),
            f => f.Source.Tls.Mode.ShouldBe(TlsMode.VerifyFull));
        found[1].Source.ShouldSatisfyAllConditions(s => s.Name.ShouldBe("pgAdmin"), s => s.Tls.Mode.ShouldBe(TlsMode.Prefer), s => s.Folder.ShouldBeEmpty());
        found.Count.ShouldBe(2);
        DatabaseFinder.Read(Write("x/servers.json", "{}"), Drivers).ShouldBeEmpty();

        var dbeaver = Write("workspace/data-sources.json", """
            {"folders": {"EU": {}},
             "connections": {
               "postgres-1": {"provider": "postgresql", "driver": "postgres-jdbc", "name": "Orders", "folder": "EU",
                              "configuration": {"host": "orders.example.com", "port": "5432", "database": "orders", "user": "app", "url": "jdbc:postgresql://orders.example.com:5432/orders"}},
               "generic-2": {"provider": "generic", "configuration": {"url": "jdbc:postgresql://generic/db", "host": "generic"}},
               "mysql-3": {"provider": "mysql", "name": "Shop", "configuration": {"host": "mysql"}},
               "bare-4": {"provider": "postgresql"},
               "null-5": null
             }}
            """);
        var connections = DatabaseFinder.Read(dbeaver, Drivers, "dbeaver");
        connections.Select(c => c.Source.Name).ShouldBe(["Orders", "DBeaver", "DBeaver"]);
        connections[0].ShouldSatisfyAllConditions(c => c.Origin.ShouldBe("dbeaver (Orders)"), c => c.Source.Folder.ShouldBe("EU"), c => c.Source.Port.ShouldBe(5432), c => c.Source.User.ShouldBe("app"));
        connections[1].Source.Host.ShouldBe("generic");
        connections[2].Source.Host.ShouldBe("localhost");
        DatabaseFinder.Read(Write("y/data-sources.json", "[]"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("n1/data-sources.json", "null"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("n2/servers.json", "null"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("n3/appsettings.json", "null"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("n4/data-sources.json", """{"connections": {"a": {"configuration": {"url": "jdbc:mysql://x/y"}}, "b": {"configuration": {"url": "postgresql://pg/db", "host": "pg"}}}}"""), Drivers)
            .Single().Source.Host.ShouldBe("pg");

        // Unreadable or unknown files give nothing.
        DatabaseFinder.Read(Write("z/servers.json", "not json"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("z/appsettings.json", """{"ConnectionStrings": {"Main": 5}}"""), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(_dir.Combine("missing", ".env"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("z/notes.txt", "DATABASE_URL=postgresql://x/y"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("z/compose.override.yml", "services:\n  db:\n    image: postgres\n    ports:\n      - 5432\n"), Drivers).Single().Source.Port.ShouldBe(5432);
        DatabaseFinder.Read(Write("z/docker-compose.yaml", "x-other:\n  db:\n    image: postgres\n"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("z/compose.json", "{}"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("z/appsettings.txt", "x"), Drivers).ShouldBeEmpty();
        DatabaseFinder.Read(Write("z/application.yml", "x"), Drivers).ShouldBeEmpty();
    }
}
