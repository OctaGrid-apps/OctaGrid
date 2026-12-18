using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

public interface IAppSettingsStore
{
    event EventHandler<ClientSettings>? SettingsChanged;

    /// <summary>
    /// Raised when a change whose save failed or was cancelled is taken back and that changes
    /// <see cref="ClientSettings" />, with the settings as they are now. Code that copied a value from
    /// <see cref="ClientSettings" /> while the change was saving follows it back here.
    /// </summary>
    event EventHandler<ClientSettings>? ChangeTakenBack;

    /// <summary>
    /// The settings with every change asked for, including those still being saved, so what the user just chose is what
    /// the app goes by. A change whose save fails or is cancelled is taken back.
    /// </summary>
    ClientSettings ClientSettings { get; }

    ClientSettings StartupSettings { get; }

    /// <summary>
    /// Applies a change to <see cref="ClientSettings" /> at once and saves it. Changes are saved one at a time, in the
    /// order they were asked for, each on top of the settings the one before saved. Nothing is saved (and no event is
    /// raised) when the result equals the saved settings. When saving fails or is cancelled the exception propagates and
    /// the change is taken back. <see cref="SettingsChanged" /> is raised once a change is saved, on the caller's
    /// synchronization context.
    /// </summary>
    Task UpdateAsync(Func<ClientSettings, ClientSettings> update, CancellationToken cancellationToken = default);
}
