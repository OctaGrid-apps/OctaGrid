using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OctaGrid.Agent.Hosting;
using OctaGrid.Application.Agents;
using OctaGrid.Application;
using OctaGrid.Application.Telemetry;
using OctaGrid.Client.Contracts;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Data.Sqlite;
using OctaGrid.Protocol.Dashboards;

namespace OctaGrid.Client.Local;

public static class DependencyInjection
{
    public static IServiceCollection AddOctaGridClientLocal(this IServiceCollection services)
    {
        // The path is read when the first context is created, not here, so registering Local mode touches no files.
        services.AddOctaGridSqlite(GetDatabasePath);

        // The Local adapters below are singletons and open one scope per call, as a server does per request.
        services.AddOctaGridApplication();

        services.AddSingleton<IMessagePublisher, LocalMessageHandler>();

        services.AddSingleton<OctaGridClientLocal>();
        services.AddSingleton<IUsersClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IWorkspacesClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IDashboardsClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IPrintersClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IAgentsClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());

        // The in-process agent, and the link the rest of Local mode reaches it through. Nothing below
        // talks to the agent directly: requests and what the agent reports both go over IAgentLink.
        services.AddOctaGridAgent(() => new AgentHostingOptions(
            OctaGridDataPaths.ExtensionsFolder,
            Path.Combine(OctaGridDataPaths.DataFolder, "extensions.json"),
            // Separate from the default folder, which a standalone agent on this machine prunes.
            FileCacheFolder: Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OctaGrid.Data",
                "file-cache",
                "local")));

        services.AddSingleton<LocalAgent>();
        services.AddSingleton<IAgentLink, InProcessAgentLink>();
        services.AddSingleton<LocalAgentNotifications>();
        services.AddSingleton<LocalCalls>();

        services.AddSingleton<IExtensionsClient, LocalExtensionsClient>();
        services.AddSingleton<IClientStartup, LocalClientStartup>();
        services.AddSingleton<IClientRuntime, LocalClientRuntime>();
        services.AddSingleton<IPrinterCommandsClient, LocalPrinterCommandsClient>();
        services.AddSingleton<IPrinterTelemetryClient, LocalPrinterTelemetryClient>();

        return services;
    }

    private static string GetDatabasePath() => OctaGridDataPaths.DatabasePath;
}
