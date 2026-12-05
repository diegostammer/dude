using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Threading;
using Dude.App.Localization;
using Dude.Sql.Scripts;

namespace Dude.App.ViewModels;

/// <summary>The progress of a run: statement n of m, the time so far and the rows read, refreshed at the interval set in Settings.</summary>
public sealed partial class QueryConsoleViewModel
{
    private DispatcherTimer? _progressTimer;
    private readonly Stopwatch _progressClock = new();
    private int _progressStatement;
    private int _progressTotal;
    private long _progressRows;

    /// <summary>The run's progress while it runs (null when idle, or when Settings turn the updates off).</summary>
    [ObservableProperty] public partial string? Progress { get; private set; }

    private void StartProgress(string script)
    {
        _progressTotal = ScriptSplitter.Split(script, Dialect, Split).Count;
        _progressStatement = 0;
        _progressRows = 0;
        _progressClock.Restart();
        var interval = _services.Settings.Current.Execution.ProgressIntervalMs;
        if (interval > 0)
        {
            _progressTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(interval), DispatcherPriority.Background, (_, _) => UpdateProgress());
            _progressTimer.Start();
        }
    }

    private void ProgressStatement(int index)
    {
        _progressStatement = index + 1;
        _progressTotal = Math.Max(_progressTotal, _progressStatement); // statements of included files
    }

    /// <summary>Shows how far the run is now.</summary>
    public void UpdateProgress() =>
        Progress = Loc.Instance.Format("Console.Progress", _progressStatement, _progressTotal, _progressClock.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture), _progressRows);

    private void StopProgress()
    {
        _progressTimer?.Stop();
        _progressTimer = null;
        _progressClock.Stop();
        Progress = null;
    }
}
