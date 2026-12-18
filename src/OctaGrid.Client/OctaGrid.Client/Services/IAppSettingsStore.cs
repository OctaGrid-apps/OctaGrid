using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

public interface IAppSettingsStore
{
    event EventHandler<ClientSettings>? SettingsChanged;

    ClientSettings ClientSettings { get; }

    ClientSettings StartupSettings { get; }

    /// <summary>
    /// Saves a change and then applies it. Changes are applied one at a time, in the order they were asked for, each to
    /// the settings the one before left. Nothing happens (and no event is raised) when the result equals the current
    /// settings. When saving fails or is cancelled the exception propagates and the settings stay as they were.
    /// <see cref="SettingsChanged" /> is raised on the caller's synchronization context.
    /// </summary>
    Task UpdateAsync(Func<ClientSettings, ClientSettings> update, CancellationToken cancellationToken = default);
}
