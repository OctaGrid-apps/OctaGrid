using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Desktop.Services;
using OctaGrid.Client.Local;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop;

public static class Extensions
{
    private const string SettingsFileName = "appsettings.json";

    /// <summary>
    /// Registers the configuration from <c>appsettings.json</c> next to the executable and the options bound from it.
    /// </summary>
    public static IServiceCollection AddDesktopConfiguration(this IServiceCollection services)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile(SettingsFileName, optional: true, reloadOnChange: false)
            .Build();

        services.AddSingleton<IConfiguration>(configuration);
        return services.AddStoreOptions(configuration);
    }

    /// <summary>Binds <see cref="StoreOptions"/> to the <c>Store</c> section of <paramref name="configuration"/>.</summary>
    public static IServiceCollection AddStoreOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<StoreOptions>().Bind(configuration.GetSection(StoreOptions.SectionName));
        return services;
    }

    /// <summary>Registers the listener slicers upload to and the inbox their files wait in.</summary>
    public static IServiceCollection AddSlicerUploads(this IServiceCollection services)
    {
        services.AddSingleton(sp => new SlicerInbox(DesktopDataPaths.SlicerInbox, sp.GetService<ILogger<SlicerInbox>>()));
        services.AddSingleton<ISlicerInbox>(sp => sp.GetRequiredService<SlicerInbox>());
        services.AddSingleton<SlicerReceiver>();
        services.AddSingleton<ISlicerReceiver>(sp => sp.GetRequiredService<SlicerReceiver>());
        services.AddSingleton<IClientRuntime>(sp => sp.GetRequiredService<SlicerReceiver>());
        return services;
    }

    // Local/Remote composition lives here, in the Desktop head, not in the shared UI project —
    // only Client.Desktop is allowed to reference Client.Local (SQLite, the printer agent).
    public static IServiceCollection AddLocalMode(this IServiceCollection services)
    {
        services.AddOctaGridClientLocal(DesktopDataPaths.LocalMode);
        App.RegisterAppServices(services);
        return services;
    }
}
