using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Identity;
using OctaGrid.Application.Services;
using OctaGrid.Client.Contracts;
using OctaGrid.Protocol;

namespace OctaGrid.Client.Local;

/// <summary>
/// Runs one call against an application service in its own scope, as the current user. The Local adapters are
/// singletons while the services and their DbContext are scoped, so every call opens a scope, the way a server
/// handles one request, and calls from the UI and the agent never share a DbContext. No call runs on the caller's (UI)
/// thread: Microsoft.Data.Sqlite runs its async methods synchronously, so the window would freeze meanwhile.
/// </summary>
internal sealed class LocalCalls
{
    private readonly ICurrentUserAccessor _currentUser;

    // One call at a time, in the order they were made, so a later change never overtakes an earlier one. A call that awaits
    // an agent lets the next one run meanwhile.
    private readonly TaskScheduler _inOrder = NewQueue();

    // Per printer, in order as well: console commands must reach the printer as they were typed. Apart from the other calls
    // and printers, so that stopping a print waits neither behind reads of the database nor behind another printer's
    // connector that blocks.
    private readonly ConcurrentDictionary<Guid, TaskScheduler> _printerCommands = new();
    private readonly ConcurrentDictionary<Task, bool> _saves = new();
    private readonly IServiceScopeFactory _scopes;

    public LocalCalls(IServiceScopeFactory scopes, ICurrentUserAccessor currentUser)
    {
        _scopes = scopes;
        _currentUser = currentUser;
    }

    /// <summary>The single local user, created on first use.</summary>
    public Task<UserResponse> GetOrCreateUserAsync(CancellationToken cancellationToken) =>
        RunInOrder(
            _inOrder,
            async () =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                return await GetOrCreateUserAsync(scope.ServiceProvider, cancellationToken);
            },
            cancellationToken);

    /// <summary>
    /// Runs a call after those made before it. On exit the app does not wait for an agent it awaits, so a call whose save
    /// after that must not be lost goes through <see cref="SaveOffCallerThread{TService,TResult}"/>.
    /// </summary>
    public Task<TResult> Run<TService, TResult>(Func<TService, Guid, Task<TResult>> call, CancellationToken cancellationToken)
        where TService : notnull =>
        RunInOrder(_inOrder, () => CallAsync(call, cancellationToken), cancellationToken);

    /// <inheritdoc cref="Run{TService,TResult}"/>
    public Task Run<TService>(Func<TService, Guid, Task> call, CancellationToken cancellationToken)
        where TService : notnull =>
        Run<TService, bool>(WithResult(call), cancellationToken);

    /// <summary>
    /// Runs a call that commands a printer, after its commands before it but without waiting for any other call. Once made
    /// it always reaches the service, so closing the page never drops an emergency stop: cancelling ends only the wait.
    /// </summary>
    public Task CommandPrinter(Guid printerId, Func<PrinterCommandsService, Guid, CancellationToken, Task> command, CancellationToken cancellationToken)
    {
        var sent = RunInOrder(
            _printerCommands.GetOrAdd(printerId, _ => NewQueue()),
            () => CallAsync(WithResult<PrinterCommandsService>((printers, userId) => command(printers, userId, CancellationToken.None)), CancellationToken.None),
            CancellationToken.None);

        // Nobody awaits a failure that comes after the wait was cancelled.
        _ = sent.ContinueWith(
            failed => failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return sent.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Runs a call that saves next to the others, so one that takes long does not hold them up. The app waits for all of
    /// it before it exits, for an agent's answer too (<see cref="WhenSavedAsync"/>).
    /// </summary>
    public Task<TResult> SaveOffCallerThread<TService, TResult>(Func<TService, Guid, Task<TResult>> call, CancellationToken cancellationToken)
        where TService : notnull
    {
        var save = Task.Run(() => CallAsync(call, cancellationToken), cancellationToken);
        WaitForOnExit(save);
        return save;
    }

    /// <inheritdoc cref="SaveOffCallerThread{TService,TResult}"/>
    public Task SaveOffCallerThread<TService>(Func<TService, Guid, Task> call, CancellationToken cancellationToken)
        where TService : notnull =>
        SaveOffCallerThread<TService, bool>(WithResult(call), cancellationToken);

    /// <summary>
    /// Completes when no save is running and no call is waiting for its turn, including those made during the wait and
    /// those back in their queue after an agent's answer. Their failures go to their callers.
    /// </summary>
    public async Task WhenSavedAsync()
    {
        do
        {
            await Task.WhenAll(_saves.Keys).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            // A call that goes on after an agent's answer is in its queue again, but no longer in _saves. Looked at last, so
            // that an answer that came during the saves counts too.
            var queued = _printerCommands.Values.Append(_inOrder).Select(queue =>
                Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, queue));
            await Task.WhenAll(queued);
        }
        while (_saves.Keys.Any(save => !save.IsCompleted));
    }

    /// <summary>Runs a call the backend makes by itself, not on behalf of the user.</summary>
    public async Task RunAsBackend<TService>(Func<TService, Task> call)
        where TService : notnull
    {
        await using var scope = _scopes.CreateAsyncScope();
        await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task<TResult> RunInOrder<TResult>(TaskScheduler order, Func<Task<TResult>> call, CancellationToken cancellationToken)
    {
        // Ends at the call's first real wait, which is for an agent or a file: what it saves before that is stored by then.
        var started = Task.Factory.StartNew(call, cancellationToken, TaskCreationOptions.DenyChildAttach, order);
        WaitForOnExit(started);
        return started.Unwrap();
    }

    private static TaskScheduler NewQueue() => new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;

    private void WaitForOnExit(Task save)
    {
        _saves.TryAdd(save, true);
        _ = save.ContinueWith(
            done => _saves.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task<TResult> CallAsync<TService, TResult>(Func<TService, Guid, Task<TResult>> call, CancellationToken cancellationToken)
        where TService : notnull
    {
        await using var scope = _scopes.CreateAsyncScope();
        var userId = await GetUserIdAsync(scope.ServiceProvider, cancellationToken);
        return await call(scope.ServiceProvider.GetRequiredService<TService>(), userId);
    }

    private static Func<TService, Guid, Task<bool>> WithResult<TService>(Func<TService, Guid, Task> call) =>
        async (service, userId) =>
        {
            await call(service, userId);
            return true;
        };

    private async Task<UserResponse> GetOrCreateUserAsync(IServiceProvider scoped, CancellationToken cancellationToken)
    {
        var user = await scoped.GetRequiredService<UserProvisioning>().EnsureUserAsync(LocalUser.Identity, cancellationToken);
        _currentUser.SetCurrentUserId(user.Id);
        return user;
    }

    private async ValueTask<Guid> GetUserIdAsync(IServiceProvider scoped, CancellationToken cancellationToken)
    {
        if (_currentUser.GetCurrentUserId() is { } id)
        {
            return id;
        }

        return (await GetOrCreateUserAsync(scoped, cancellationToken)).Id;
    }
}
