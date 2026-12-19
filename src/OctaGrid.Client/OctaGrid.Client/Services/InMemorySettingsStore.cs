using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

/// <summary>
/// Keeps the client settings in memory. It is the store used by the designer, by tests and by clients
/// that have no file system; <c>JsonClientSettingsStore</c> builds on it by loading and saving a file.
/// </summary>
public class InMemorySettingsStore : IAppSettingsStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly LinkedList<Func<ClientSettings, ClientSettings>> _unsaved = new();
    private ClientSettings _saved;
    private ClientSettings _clientSettings;
    private ClientSettings _startupSettings;

    public InMemorySettingsStore(ClientSettings? initial = null)
    {
        _saved = initial ?? new ClientSettings();
        _clientSettings = _saved;
        _startupSettings = _saved;
    }

    public event EventHandler<ClientSettings>? SettingsChanged;

    public event EventHandler<ClientSettings>? ChangeTakenBack;

    /// <summary>The settings with every change asked for, including those still being saved.</summary>
    public virtual ClientSettings ClientSettings
    {
        get
        {
            lock (_lock)
            {
                return _clientSettings;
            }
        }
    }

    /// <summary>The settings as they were when the application started.</summary>
    public virtual ClientSettings StartupSettings => _startupSettings;

    public async Task UpdateAsync(Func<ClientSettings, ClientSettings> update, CancellationToken cancellationToken = default)
    {
        // Read through the property first: a store that loads its settings on first use loads them here.
        _ = ClientSettings;
        LinkedListNode<Func<ClientSettings, ClientSettings>> unsaved;
        lock (_lock)
        {
            unsaved = _unsaved.AddLast(update);
            _clientSettings = update(_clientSettings);
        }

        // An uncontended gate and a completed PersistAsync leave nothing to wait for, so this store applies a change
        // before UpdateAsync returns, and its callers and tests see it at once.
        try
        {
            await _gate.WaitAsync(cancellationToken);
        }
        catch
        {
            TakeBack(unsaved);
            throw;
        }

        try
        {
            var updated = update(_saved);
            var changed = updated != _saved;
            if (changed)
            {
                await PersistAsync(updated, cancellationToken);
                _saved = updated;
            }

            Forget(unsaved);

            // Raised inside the gate, so handlers hear of saved changes in the order they were saved. A handler that
            // starts another update does not block: that update waits for this one to finish.
            if (changed)
            {
                SettingsChanged?.Invoke(this, updated);
            }
        }
        catch
        {
            TakeBack(unsaved);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task WhenSavedAsync(CancellationToken cancellationToken = default)
    {
        while (HasUnsaved())
        {
            await _gate.WaitAsync(cancellationToken);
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
        lock (_lock)
        {
            _saved = settings;
            _clientSettings = settings;
            _startupSettings = settings;
        }
    }

    // Raised even when the settings come out the same: a later change may already have set them back, and code that
    // copied the taken-back value before that change still has to follow.
    private void TakeBack(LinkedListNode<Func<ClientSettings, ClientSettings>> unsaved)
    {
        var current = Forget(unsaved);
        ChangeTakenBack?.Invoke(this, current);
    }

    private bool HasUnsaved()
    {
        lock (_lock)
        {
            return _unsaved.Count > 0;
        }
    }

    // Drops a change that was saved, failed or was cancelled, and works the current settings out again from the saved
    // ones and the changes still waiting: a change that was not saved is taken back, later ones stay.
    private ClientSettings Forget(LinkedListNode<Func<ClientSettings, ClientSettings>> unsaved)
    {
        lock (_lock)
        {
            if (unsaved.List is not null)
            {
                _unsaved.Remove(unsaved);
            }

            _clientSettings = _unsaved.Aggregate(_saved, (settings, update) => update(settings));
            return _clientSettings;
        }
    }
}
