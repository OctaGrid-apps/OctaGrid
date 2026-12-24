namespace OctaGrid.Application.Events;

/// <summary>
/// Work the backend does for as long as it runs, such as delivering saved events. Registered as a singleton with
/// <c>AddBackendLoop</c>; <see cref="BackendRuntime"/> runs every registered one, so no host has to list them.
/// </summary>
public interface IBackendLoop
{
    /// <summary>
    /// Works until cancelled, and then returns instead of throwing. It handles its own failures: one that ends early
    /// is not started again.
    /// </summary>
    Task RunAsync(CancellationToken cancellationToken);
}
