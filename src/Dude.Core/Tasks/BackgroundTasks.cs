namespace Dude.Core.Tasks;

public enum BackgroundTaskState
{
    Running,
    Completed,
    Cancelled,
    Failed,
}

/// <summary>A long-running operation shown in the Background Tasks window.</summary>
public sealed class BackgroundTask
{
    private readonly CancellationTokenSource _cts = new();

    internal BackgroundTask(string title) => Title = title;

    public Guid Id { get; } = Guid.NewGuid();

    public string Title { get; }

    public BackgroundTaskState State { get; internal set; } = BackgroundTaskState.Running;

    /// <summary>0–1, or null while the progress is unknown.</summary>
    public double? Progress { get; internal set; }

    public string? Error { get; internal set; }

    public Task Completion { get; internal set; } = Task.CompletedTask;

    internal CancellationToken Token => _cts.Token;

    public void Cancel() => _cts.Cancel();
}

/// <summary>Runs and tracks background work with progress and cancellation.</summary>
public sealed class BackgroundTaskManager
{
    private readonly List<BackgroundTask> _tasks = [];
    private readonly Lock _gate = new();

    /// <summary>Raised whenever a task starts, reports progress or finishes.</summary>
    public event EventHandler<BackgroundTask>? Changed;

    public IReadOnlyList<BackgroundTask> Tasks
    {
        get
        {
            lock (_gate)
            {
                return [.. _tasks];
            }
        }
    }

    public BackgroundTask Run(string title, Func<IProgress<double>, CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var task = new BackgroundTask(title);
        lock (_gate)
        {
            _tasks.Add(task);
        }

        Changed?.Invoke(this, task);
        var progress = new Progress(this, task);
        task.Completion = RunAsync(task, work, progress);
        return task;
    }

    /// <summary>Removes finished tasks from the list.</summary>
    public void ClearFinished()
    {
        lock (_gate)
        {
            _tasks.RemoveAll(t => t.State != BackgroundTaskState.Running);
        }
    }

    private async Task RunAsync(BackgroundTask task, Func<IProgress<double>, CancellationToken, Task> work, IProgress<double> progress)
    {
        try
        {
            await work(progress, task.Token).ConfigureAwait(false);
            task.State = BackgroundTaskState.Completed;
            task.Progress = 1;
        }
        catch (OperationCanceledException) when (task.Token.IsCancellationRequested)
        {
            task.State = BackgroundTaskState.Cancelled;
        }
#pragma warning disable CA1031 // A failing background task must never take the application down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            task.State = BackgroundTaskState.Failed;
            task.Error = ex.Message;
        }

        Changed?.Invoke(this, task);
    }

    private sealed class Progress(BackgroundTaskManager owner, BackgroundTask task) : IProgress<double>
    {
        public void Report(double value)
        {
            task.Progress = Math.Clamp(value, 0, 1);
            owner.Changed?.Invoke(owner, task);
        }
    }
}
