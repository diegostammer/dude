using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// Diagnoses a data source's connection: tries it, shows what happened step by step, and when it fails says what to
/// check (password, pg_hba.conf, TLS, host, firewall, timeouts, client and server versions). The report can be copied
/// into a support request.
/// </summary>
public sealed partial class ConnectionDiagnosticsViewModel : SourceDocument
{
    public const string KindName = "diagnostics";

    private bool _started;

    public ConnectionDiagnosticsViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Diagnostics.Title", source.Name))
    {
    }

    /// <summary>One tab per data source.</summary>
    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Diagnostics.Title", source.Name);

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Failed { get; set; }

    [ObservableProperty]
    public partial string Report { get; set; } = string.Empty;

    /// <summary>What to check, in the user's language.</summary>
    public ObservableCollection<string> Advice { get; } = [];

    public bool HasAdvice => Advice.Count > 0;

    /// <summary>Raised to put the report on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>Tests the first time the tab is shown.</summary>
    public void EnsureStarted()
    {
        if (!_started)
        {
            _started = true;
            _ = RunAsync();
        }
    }

    /// <summary>Tries the connection again.</summary>
    [RelayCommand]
    public async Task RunAsync()
    {
        IsBusy = true;
        Summary = Loc.Instance["Backup.Running"];
        try
        {
            var result = await Services.Connections.TestAsync(Source, Services.DataSources).ConfigureAwait(true);
            Failed = !result.Succeeded;
            Summary = result.Succeeded ? Loc.Instance["Diagnostics.Ok"] : result.Summary;
            Report = result.Diagnostics;
            Advice.Clear();
            foreach (var id in result.Advice)
            {
                Advice.Add(Loc.Instance["Diagnostics.Advice." + id]);
            }

            OnPropertyChanged(nameof(HasAdvice));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Copies the summary, the advice and the details for a support request.</summary>
    [RelayCommand]
    public void CopyReport() =>
        CopyRequested?.Invoke(this, string.Join(Environment.NewLine, new[] { Summary }.Concat(Advice.Select(a => "- " + a)).Append(string.Empty).Append(Report)));
}
