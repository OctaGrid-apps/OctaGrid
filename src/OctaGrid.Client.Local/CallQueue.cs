namespace OctaGrid.Client.Local;

/// <summary>
/// Runs one task at a time, in the order they came, and tells when none is left. A call that awaits something leaves the
/// queue and joins its end again to go on.
/// </summary>
internal sealed class CallQueue : TaskScheduler
{
    private readonly Lock _lock = new();
    private readonly TaskScheduler _oneAtATime = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private int _count;
    private TaskCompletionSource? _emptied;

    /// <summary>Completes once no task is running or waiting for its turn; already completed when that is so now.</summary>
    public Task WhenEmpty
    {
        get
        {
            lock (_lock)
            {
                return _emptied?.Task ?? Task.CompletedTask;
            }
        }
    }

    protected override void QueueTask(Task task)
    {
        lock (_lock)
        {
            _count++;
            _emptied ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = Task.Factory.StartNew(() => Execute(task), CancellationToken.None, TaskCreationOptions.DenyChildAttach, _oneAtATime);
    }

    // Only the task that has the turn may run another one of this queue at once. Also one that is queued already: when the
    // running task blocks on it, as a connector may, neither would ever end otherwise.
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) =>
        Current == this && TryExecuteTask(task);

    // For debuggers only.
    protected override IEnumerable<Task> GetScheduledTasks() => [];

    private void Execute(Task task)
    {
        TryExecuteTask(task);

        TaskCompletionSource? emptied = null;
        lock (_lock)
        {
            if (--_count == 0)
            {
                (emptied, _emptied) = (_emptied, null);
            }
        }

        emptied?.SetResult();
    }
}
