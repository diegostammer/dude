using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A performance_schema instrument or consumer: on or off, and for instruments whether it is timed.</summary>
public sealed partial class InstrumentChoice(string name, bool enabled, bool? timed) : ObservableObject
{
    public string Name => name;

    public bool WasEnabled { get; } = enabled;

    public bool? WasTimed { get; } = timed;

    /// <summary>Consumers have no timing.</summary>
    public bool HasTimed => WasTimed is not null;

    [ObservableProperty]
    public partial bool Enabled { get; set; } = enabled;

    [ObservableProperty]
    public partial bool Timed { get; set; } = timed == true;

    public string EnabledName => Loc.Instance.Format("PerfSetup.EnabledOf", name);

    public string TimedName => Loc.Instance.Format("PerfSetup.TimedOf", name);

    public bool IsChanged => Enabled != WasEnabled || (HasTimed && Timed != WasTimed);
}

/// <summary>
/// Sets up performance_schema: everything on, everything off or back to the defaults in one click, or instrument by
/// instrument and consumer by consumer.
/// </summary>
public sealed partial class MySqlPerformanceSetupViewModel : AdminDocument
{
    public const string KindName = "performance-setup";

    /// <summary>Most instruments listed at once (a server has over a thousand; the filter narrows them).</summary>
    public const int MaxShown = 400;

    private List<InstrumentChoice> _instruments = [];

    public MySqlPerformanceSetupViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("PerfSetup.Title", source.Name))
    {
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("PerfSetup.Title", source.Name);

    /// <summary>performance_schema is compiled in and switched on (it is a start-up option).</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; private set; } = true;

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    public ObservableCollection<InstrumentChoice> Consumers { get; } = [];

    /// <summary>The instruments whose name contains the filter, at most <see cref="MaxShown"/>.</summary>
    public ObservableCollection<InstrumentChoice> Instruments { get; } = [];

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    partial void OnFilterChanged(string value) => Show();

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var on = (await MySqlQueries.TableAsync(session, "SHOW GLOBAL VARIABLES LIKE 'performance_schema'").ConfigureAwait(true)).Rows;
        IsAvailable = on.Any(r => r[1] == "ON"); // SHOW VARIABLES spells the switch ON or OFF; no row without performance_schema
        var consumers = await MySqlQueries.TableAsync(session, "SELECT NAME, ENABLED FROM performance_schema.setup_consumers ORDER BY NAME").ConfigureAwait(true);
        var instruments = await MySqlQueries.TableAsync(session, "SELECT NAME, ENABLED, TIMED FROM performance_schema.setup_instruments ORDER BY NAME").ConfigureAwait(true);
        Consumers.Clear();
        foreach (var row in consumers.Rows)
        {
            Consumers.Add(new InstrumentChoice(row[0], row[1] == "YES", null));
        }

        _instruments = [.. instruments.Rows.Select(r => new InstrumentChoice(r[0], r[1] == "YES", r[2] == "YES"))];
        Summary = Loc.Instance.Format("PerfSetup.Summary", _instruments.Count(i => i.Enabled), _instruments.Count, Consumers.Count(c => c.Enabled), Consumers.Count);
        Show();
    }

    private void Show()
    {
        var text = Filter.Trim();
        Instruments.Clear();
        foreach (var instrument in _instruments.Where(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(MaxShown))
        {
            Instruments.Add(instrument);
        }
    }

    /// <summary>The updates for the instruments and consumers changed by hand.</summary>
    internal IReadOnlyList<string> Statements()
    {
        static string Flag(bool on) => on ? "'YES'" : "'NO'";
        var dialect = Dialect;
        return
        [
            .. _instruments.Where(i => i.IsChanged).Select(i =>
                $"UPDATE performance_schema.setup_instruments SET ENABLED = {Flag(i.Enabled)}, TIMED = {Flag(i.Timed)} WHERE NAME = {dialect.StringLiteral(i.Name)}"),
            .. Consumers.Where(c => c.IsChanged).Select(c =>
                $"UPDATE performance_schema.setup_consumers SET ENABLED = {Flag(c.Enabled)} WHERE NAME = {dialect.StringLiteral(c.Name)}"),
        ];
    }

    [RelayCommand]
    public Task Apply() => RunAsync(Statements(), "PerfSetup.Apply");

    /// <summary>Every instrument on and timed, every consumer on.</summary>
    [RelayCommand]
    public Task AllOn() => RunAsync(
        [
            "UPDATE performance_schema.setup_instruments SET ENABLED = 'YES', TIMED = 'YES'",
            "UPDATE performance_schema.setup_consumers SET ENABLED = 'YES'",
        ], "PerfSetup.AllOn");

    /// <summary>Every instrument and consumer off: the least overhead.</summary>
    [RelayCommand]
    public Task AllOff() => RunAsync(
        [
            "UPDATE performance_schema.setup_instruments SET ENABLED = 'NO', TIMED = 'NO'",
            "UPDATE performance_schema.setup_consumers SET ENABLED = 'NO'",
        ], "PerfSetup.AllOff");

    /// <summary>The server's default instrumentation, through the sys schema's helper.</summary>
    [RelayCommand]
    public Task Defaults() => RunAsync(["CALL sys.ps_setup_reset_to_default(FALSE)"], "PerfSetup.Defaults");
}
