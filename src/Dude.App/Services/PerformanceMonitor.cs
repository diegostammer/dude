using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Threading;

namespace Dude.App.Services;

/// <summary>A time the user interface stopped answering: when it started and how long it lasted.</summary>
public sealed record Freeze(DateTimeOffset At, TimeSpan Duration);

/// <summary>
/// Diagnoses DUDE itself: how long it took to start, when the user interface froze (a heartbeat on the UI thread
/// that arrives late), memory, garbage collection and CPU use, written as a report the user can attach to a bug.
/// </summary>
public sealed class PerformanceMonitor
{
    private readonly TimeProvider _clock;
    private readonly List<Freeze> _freezes = [];
    private DispatcherTimer? _heartbeat;
    private DateTimeOffset _lastBeat;

    public PerformanceMonitor(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        StartedAt = Process.GetCurrentProcess().StartTime.ToUniversalTime();
    }

    /// <summary>A heartbeat later than this counts as a freeze.</summary>
    public static readonly TimeSpan FreezeThreshold = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    public DateTimeOffset StartedAt { get; }

    /// <summary>How long it took from the process start to the first window (null until it is shown).</summary>
    public TimeSpan? StartupTime { get; private set; }

    public IReadOnlyList<Freeze> Freezes => _freezes;

    /// <summary>Notes that the first window is up.</summary>
    public void WindowShown() => StartupTime ??= _clock.GetUtcNow() - StartedAt;

    /// <summary>Starts the heartbeat on the UI thread (once).</summary>
    public void Start()
    {
        if (_heartbeat is not null)
        {
            return;
        }

        _lastBeat = _clock.GetUtcNow();
        _heartbeat = new DispatcherTimer(Interval, DispatcherPriority.Normal, (_, _) => Beat(_clock.GetUtcNow()));
        _heartbeat.Start();
    }

    /// <summary>A heartbeat: a gap longer than the threshold means the UI thread was blocked.</summary>
    public void Beat(DateTimeOffset now)
    {
        var gap = now - _lastBeat - Interval;
        if (gap >= FreezeThreshold)
        {
            _freezes.Add(new Freeze(_lastBeat, gap));
        }

        _lastBeat = now;
    }

    /// <summary>One line for the Diagnostics page.</summary>
    public string Summary()
    {
        using var process = Process.GetCurrentProcess();
        return Localization.Loc.Instance.Format("Diagnostics.PerfSummary",
            process.WorkingSet64 / (1024 * 1024), GC.GetTotalMemory(false) / (1024 * 1024),
            process.TotalProcessorTime.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture), process.Threads.Count,
            (_clock.GetUtcNow() - StartedAt).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
            StartupTime is { } startup ? startup.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) : "?", _freezes.Count);
    }

    /// <summary>The full report: process, memory and garbage collection (a memory snapshot), CPU, startup and freezes.</summary>
    public string Report(string version)
    {
        using var process = Process.GetCurrentProcess();
        var gc = GC.GetGCMemoryInfo();
        var text = new StringBuilder();
        void Line(string name, object? value) => text.Append(name).Append(": ").Append(Convert.ToString(value, CultureInfo.InvariantCulture)).AppendLine();
        Line("DUDE", version);
        Line("Taken at (UTC)", _clock.GetUtcNow().ToString("u", CultureInfo.InvariantCulture));
        Line("Process id", process.Id);
        Line("Started at (UTC)", StartedAt.ToString("u", CultureInfo.InvariantCulture));
        Line("Startup to first window (s)", StartupTime?.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) ?? "not shown yet");
        Line("Working set (MiB)", process.WorkingSet64 / (1024 * 1024));
        Line("Private memory (MiB)", process.PrivateMemorySize64 / (1024 * 1024));
        Line("Managed heap (MiB)", GC.GetTotalMemory(false) / (1024 * 1024));
        Line("Allocated in total (MiB)", GC.GetTotalAllocatedBytes() / (1024 * 1024));
        Line("Heap after last GC (MiB)", gc.HeapSizeBytes / (1024 * 1024));
        Line("Fragmented (MiB)", gc.FragmentedBytes / (1024 * 1024));
        Line("GC collections (gen 0/1/2)", $"{GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
        Line("GC pause time (%)", GC.GetTotalPauseDuration().TotalMilliseconds / Math.Max(1, (_clock.GetUtcNow() - StartedAt).TotalMilliseconds) * 100);
        Line("Server GC", System.Runtime.GCSettings.IsServerGC);
        Line("CPU time, total (s)", process.TotalProcessorTime.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture));
        Line("CPU time, user (s)", process.UserProcessorTime.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture));
        Line("Threads", process.Threads.Count);
        Line("Thread pool threads", ThreadPool.ThreadCount);
        Line("Freezes (UI blocked over 1 s)", _freezes.Count);
        foreach (var freeze in _freezes)
        {
            text.Append("  ").Append(freeze.At.ToString("u", CultureInfo.InvariantCulture)).Append("  ")
                .Append(freeze.Duration.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)).AppendLine(" ms");
        }

        return text.ToString();
    }
}
