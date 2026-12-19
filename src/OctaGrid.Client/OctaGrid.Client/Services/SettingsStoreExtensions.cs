using Microsoft.Extensions.Logging;
using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

public static class SettingsStoreExtensions
{
    /// <summary>
    /// Starts saving a change without waiting for it, for code that cannot wait, such as a property-change handler.
    /// A failure is logged; the settings then stay as they were.
    /// </summary>
    public static void StartUpdate(this IAppSettingsStore store, Func<ClientSettings, ClientSettings> update, ILogger logger)
    {
        _ = UpdateAndLogAsync(store, update, logger);
    }

    private static async Task UpdateAndLogAsync(IAppSettingsStore store, Func<ClientSettings, ClientSettings> update, ILogger logger)
    {
        try
        {
            await store.UpdateAsync(update);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not save the client settings");
        }
    }
}
