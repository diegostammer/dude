using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// A product a new connection can start from: PostgreSQL itself, a product that speaks its protocol, or a managed
/// cloud service. It presets the port, user, database and TLS of the new data source.
/// </summary>
public sealed record ConnectionPreset(string Name, string SectionKey, int Popularity)
{
    public string DriverId { get; init; } = "postgresql";

    public int? Port { get; init; }

    public string? User { get; init; }

    public string? Database { get; init; }

    public TlsMode Tls { get; init; } = TlsMode.Prefer;

    /// <summary>What to type as host (an endpoint of a managed service), shown in the host field.</summary>
    public string? Host { get; init; }

    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();

    public string Section => Loc.Instance[SectionKey];

    /// <summary>The user's template this entry stands for (null for a product).</summary>
    public DataSource? Template { get; init; }

    /// <summary>The data source to start the editor with.</summary>
    public DataSource Create(string name) => Template is not null ? DataSourceTemplates.Create(Template, name) : new()
    {
        Name = name,
        DriverId = DriverId,
        Host = Host ?? "localhost",
        Port = Port,
        User = User,
        Database = Database,
        Tls = new TlsSettings { Mode = Tls },
        Properties = new Dictionary<string, string>(Properties, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>One section of the catalog with its products.</summary>
public sealed record PresetGroup(string Title, IReadOnlyList<ConnectionPreset> Presets);

/// <summary>
/// "New connection from the catalog": every product DUDE connects to, grouped by section, searchable and sorted by
/// name or popularity. Choosing one opens the data source editor with its defaults.
/// </summary>
public sealed partial class ConnectionCatalogViewModel : DudeDocument
{
    public const string KindName = "connection-catalog";

    private const string Mine = "Catalog.MyTemplates";
    private const string Engines = "Catalog.Databases";
    private const string Compatible = "Catalog.Compatible";
    private const string Cloud = "Catalog.Cloud";

    /// <summary>The products, with the defaults each one needs.</summary>
    public static IReadOnlyList<ConnectionPreset> Presets { get; } =
    [
        new("PostgreSQL", Engines, 100) { Port = 5432, User = "postgres", Database = "postgres" },
        new("TimescaleDB", Compatible, 60) { Port = 5432, User = "postgres", Database = "postgres" },
        new("CockroachDB", Compatible, 55) { Port = 26257, User = "root", Database = "defaultdb", Tls = TlsMode.Require },
        new("YugabyteDB", Compatible, 45) { Port = 5433, User = "yugabyte", Database = "yugabyte" },
        new("Citus", Compatible, 30) { Port = 5432, User = "postgres", Database = "postgres" },
        new("Greenplum", Compatible, 25) { Port = 5432, User = "gpadmin", Database = "postgres" },
        new("EDB Postgres Advanced Server", Compatible, 25) { Port = 5444, User = "enterprisedb", Database = "edb" },
        new("ParadeDB", Compatible, 15) { Port = 5432, User = "postgres", Database = "postgres" },
        new("openGauss", Compatible, 15) { Port = 5432, User = "gaussdb", Database = "postgres" },
        new("PolarDB for PostgreSQL", Compatible, 15) { Port = 5432, User = "postgres", Database = "postgres" },
        new("Fujitsu Enterprise Postgres", Compatible, 10) { Port = 27500, User = "fsepuser", Database = "postgres" },
        new("PgBouncer", Compatible, 35) { Port = 6432, User = "postgres", Database = "postgres", Properties = new Dictionary<string, string> { ["pgbouncer"] = "true" } },
        new("Amazon RDS for PostgreSQL", Cloud, 80) { Port = 5432, User = "postgres", Database = "postgres", Tls = TlsMode.Require, Host = "instance.abcdefghijkl.eu-west-1.rds.amazonaws.com" },
        new("Amazon Aurora PostgreSQL", Cloud, 70) { Port = 5432, User = "postgres", Database = "postgres", Tls = TlsMode.Require, Host = "cluster.cluster-abcdefghijkl.eu-west-1.rds.amazonaws.com" },
        new("Amazon Redshift", Cloud, 65) { Port = 5439, User = "awsuser", Database = "dev", Tls = TlsMode.Require, Host = "cluster.abcdefghijkl.eu-west-1.redshift.amazonaws.com" },
        new("Azure Database for PostgreSQL", Cloud, 60) { Port = 5432, User = "postgres", Database = "postgres", Tls = TlsMode.Require, Host = "server.postgres.database.azure.com" },
        new("Google Cloud SQL for PostgreSQL", Cloud, 60) { Port = 5432, User = "postgres", Database = "postgres", Tls = TlsMode.Require },
        new("AlloyDB", Cloud, 40) { Port = 5432, User = "postgres", Database = "postgres", Tls = TlsMode.Require },
        new("Supabase", Cloud, 55) { Port = 5432, User = "postgres", Database = "postgres", Tls = TlsMode.Require, Host = "db.project.supabase.co" },
        new("Neon", Cloud, 50) { Port = 5432, User = "neondb_owner", Database = "neondb", Tls = TlsMode.Require, Host = "ep-name-123456.eu-central-1.aws.neon.tech" },
    ];

    private readonly AppServices _services;

    public ConnectionCatalogViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Catalog.Title"], "Catalog.Title")
    {
        _services = services;
        services.Templates.Reload(); // another machine may have added templates
        Sorts = [new(false, Loc.Instance["Catalog.ByName"]), new(true, Loc.Instance["Catalog.ByPopularity"])];
        Sort = Sorts[1];
        Refresh();
    }

    public override string? TabIcon => "Database";

    /// <summary>Raised with the data source to start the editor with.</summary>
    public event EventHandler<DataSource>? Chosen;

    public IReadOnlyList<Option<bool>> Sorts { get; }

    [ObservableProperty] public partial string Search { get; set; } = string.Empty;

    [ObservableProperty] public partial Option<bool> Sort { get; set; }

    public ObservableCollection<PresetGroup> Groups { get; } = [];

    public bool NothingFound => Groups.Count == 0;

    partial void OnSearchChanged(string value) => Refresh();

    partial void OnSortChanged(Option<bool> value) => Refresh();

    /// <summary>The sections with the products that match the search, in the chosen order.</summary>
    private void Refresh()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matching = _services.Templates.All.Select(t => new ConnectionPreset(t.Name, Mine, 0) { Template = t }).Concat(Presets).Where(p => words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || p.Section.Contains(w, StringComparison.OrdinalIgnoreCase)));
        var ordered = Sort.Value
            ? matching.OrderByDescending(p => p.Popularity).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            : matching.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
        Groups.Clear();
        foreach (var section in new[] { Mine, Engines, Compatible, Cloud })
        {
            var presets = ordered.Where(p => p.SectionKey == section).ToList();
            if (presets.Count > 0)
            {
                Groups.Add(new PresetGroup(Loc.Instance[section], presets));
            }
        }

        OnPropertyChanged(nameof(NothingFound));
    }

    /// <summary>Starts a new data source from <paramref name="preset"/>.</summary>
    [RelayCommand]
    public void Choose(ConnectionPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Chosen?.Invoke(this, preset.Create(_services.DataSources.UniqueName(preset.Name)));
    }
}
