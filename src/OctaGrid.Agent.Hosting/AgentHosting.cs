using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OctaGrid.Agent.Core;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Agent.Core.Files;
using OctaGrid.Agent.Core.Link;

namespace OctaGrid.Agent.Hosting;

/// <summary>Registers an agent in a host's container.</summary>
public static class AgentHosting
{
    /// <summary>
    /// Registers the agent: the built-in connectors, the extension manager with its state, the
    /// <see cref="AgentWorker"/> and the agent's side of the link to a backend
    /// (<see cref="AgentRequestDispatcher"/>, for requests and for what the agent reports). The host connects it to its
    /// transport; the agent itself needs nothing else. Developer extensions load only if the host also registers an <see cref="IDeveloperModePolicy"/> that allows them.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="options">
    /// Returns the agent's file locations. It is called when the agent is first resolved, not during
    /// registration, so registering touches no files.
    /// </param>
    public static IServiceCollection AddOctaGridAgent(this IServiceCollection services, Func<AgentHostingOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        services.AddSingleton<IExtensionStateStore>(_ => new FileExtensionStateStore(options().ExtensionStatePath));

        // The manager owns the registry: it starts with the built-in connectors and adds the installed
        // extensions before anything can create a session.
        services.AddSingleton(sp =>
        {
            var loggerFactory = sp.GetService<ILoggerFactory>();
            var manager = new ExtensionManager(
                BuiltInConnectors.CreateRegistry(loggerFactory),
                sp.GetRequiredService<IExtensionStateStore>(),
                new ExtensionLoader(loggerFactory: loggerFactory),
                options().ExtensionsFolder,
                sp.GetService<IDeveloperModePolicy>());
            manager.LoadInstalledExtensions();
            return manager;
        });
        services.AddSingleton(sp => sp.GetRequiredService<ExtensionManager>().Registry);

        // What the worker reports reaches the hub through the dispatcher, which hands it to the transport (Connect).
        services.AddSingleton<AgentNotificationHub>();
        services.AddSingleton(sp => new AgentUploads(
            options().UploadsFolder ?? Path.Combine(AgentLocalData.Temporary, "uploads"),
            timeProvider: sp.GetService<TimeProvider>(),
            logger: sp.GetService<ILogger<AgentUploads>>()));
        services.AddSingleton(sp => new AgentDownloads(
            options().DownloadsFolder ?? Path.Combine(AgentLocalData.Temporary, "downloads"),
            timeProvider: sp.GetService<TimeProvider>(),
            logger: sp.GetService<ILogger<AgentDownloads>>()));
        services.AddSingleton(sp => new PrinterFileCache(
            options().FileCacheFolder ?? PrinterFileCache.DefaultRoot,
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<PrinterFileCache>>()));
        services.AddSingleton(sp => new AgentWorker(
            sp.GetRequiredService<ExtensionManager>(),
            sp.GetService<ILoggerFactory>(),
            sp.GetService<TimeProvider>(),
            sp.GetRequiredService<PrinterFileCache>(),
            options().ConnectorDataFolder));
        services.AddSingleton<AgentRequestDispatcher>();

        return services;
    }
}
