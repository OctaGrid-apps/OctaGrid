using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OctaGrid.Agent.Hosting;
using OctaGrid.Application.Agents;
using OctaGrid.Application;
using OctaGrid.Application.Library;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Telemetry;
using OctaGrid.Client.Contracts;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Data.Sqlite;
using OctaGrid.Protocol.Dashboards;

namespace OctaGrid.Client.Local;

public static class DependencyInjection
{
    /// <param name="services">The container to register Local mode in.</param>
    /// <param name="paths">Where the host keeps Local mode's data; read on first use, so registering touches no files.</param>
    public static IServiceCollection AddOctaGridClientLocal(this IServiceCollection services, Func<LocalModeDataPaths> paths)
    {
        services.AddOctaGridSqlite(() => paths().DatabasePath);

        // The Local adapters below are singletons and open one scope per call, as a server does per request.
        services.AddOctaGridApplication();
        services.AddSingleton<ILibraryFileStore>(_ => new FolderLibraryFileStore(LocalModeFolders.Library));
        services.AddSingleton<IPrintPictureStore>(_ => new FolderPrintPictureStore(LocalModeFolders.PrintPictures));

        services.AddSingleton<IMessagePublisher, LocalMessageHandler>();

        services.AddSingleton<OctaGridClientLocal>();
        services.AddSingleton<IUsersClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IWorkspacesClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IDashboardsClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IPrintersClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());
        services.AddSingleton<IAgentsClient>(sp => sp.GetRequiredService<OctaGridClientLocal>());

        // The in-process agent, and the link the rest of Local mode reaches it through. Nothing below
        // talks to the agent directly: requests and what the agent reports both go over IAgentLink.
        services.AddOctaGridAgent(() =>
        {
            var current = paths();
            return new AgentHostingOptions(current.ExtensionsFolder, current.ExtensionsStateFile, FileCacheFolder: LocalModeFolders.FileCache);
        });

        services.AddSingleton<LocalAgent>();
        services.AddSingleton<IAgentLink, InProcessAgentLink>();
        services.AddSingleton<LocalAgentNotifications>();
        services.AddSingleton<LocalCalls>();

        services.AddSingleton<IExtensionsClient, LocalExtensionsClient>();
        services.AddSingleton<ILibraryClient, LocalLibraryClient>();
        services.AddSingleton<IPrintHistoryClient, LocalPrintHistoryClient>();
        services.AddSingleton<IClientStartup, LocalClientStartup>();
        services.AddSingleton<IClientRuntime, LocalClientRuntime>();
        services.AddSingleton<IPrinterCommandsClient, LocalPrinterCommandsClient>();
        services.AddSingleton<IPrinterTelemetryClient, LocalPrinterTelemetryClient>();

        return services;
    }
}
