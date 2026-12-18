using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

/// <summary>
/// Keeps the client settings in memory. It is the store used by the designer, by tests and by clients
/// that have no file system; <c>JsonClientSettingsStore</c> builds on it by loading and saving a file.
/// </summary>
public class InMemorySettingsStore : IAppSettingsStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ClientSettings _clientSettings;
    private ClientSettings _startupSettings;

    public InMemorySettingsStore(ClientSettings? initial = null)
    {
        _clientSettings = initial ?? new ClientSettings();
        _startupSettings = _clientSettings;
    }

    public event EventHandler<ClientSettings>? SettingsChanged;

    /// <summary>The current settings.</summary>
    public virtual ClientSettings ClientSettings => _clientSettings;

    /// <summary>The settings as they were when the application started.</summary>
    public virtual ClientSettings StartupSettings => _startupSettings;

    public async Task UpdateAsync(Func<ClientSettings, ClientSettings> update, CancellationToken cancellationToken = default)
    {
        // An uncontended gate and a completed PersistAsync leave nothing to wait for, so this store applies a change
        // before UpdateAsync returns, and its callers and tests see it at once.
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = ClientSettings;
            var updated = update(current);
            if (updated == current)
            {
                return;
            }

            await PersistAsync(updated, cancellationToken);
            _clientSettings = updated;

            // Raised inside the gate, so handlers hear of changes in the order they were applied. A handler that
            // starts another update does not block: that update waits for this one to finish.
            SettingsChanged?.Invoke(this, updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Called before a change is applied; stores that keep settings elsewhere save them here.
    /// Throwing rejects the change.
    /// </summary>
    protected virtual Task PersistAsync(ClientSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Sets both the current and the startup settings, for stores that load them from somewhere.</summary>
    protected void Initialize(ClientSettings settings)
    {
        _clientSettings = settings;
        _startupSettings = settings;
    }
}
