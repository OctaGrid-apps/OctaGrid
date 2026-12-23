using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Events;
using OctaGrid.Application.Identity;
using OctaGrid.Application.Library;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Secrets;
using OctaGrid.Application.Services;
using OctaGrid.Application.Telemetry;
using OctaGrid.Data;

namespace OctaGrid.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: services, authorization, secrets and domain event delivery.
    /// Every host that runs the backend calls this.
    /// </summary>
    /// <remarks>
    /// The host also registers an <c>OctaGridContext</c> provider, an <see cref="IAgentLink"/>, an
    /// <see cref="IMessagePublisher"/>, an <see cref="ISecretKeySource"/>, an <see cref="ILibraryFileStore"/> and an
    /// <see cref="IPrintPictureStore"/>. It may register its own <see cref="ILibraryLimits"/> and
    /// <see cref="IPrintHistoryLimits"/> before this call.
    /// </remarks>
    public static IServiceCollection AddOctaGridApplication(this IServiceCollection services)
    {
        // Scoped, like the DbContext they use. Hosts open a scope per call or per request.
        services
            .AddScoped<WorkspaceAccess>()
            .AddScoped<PrinterRouting>()
            .AddScoped<PrinterSecretStore>()
            .AddScoped<DeclaredSecrets>()
            .AddScoped<PrinterProfiles>()
            .AddScoped<AgentsService>()
            .AddScoped<UserProvisioning>()
            .AddScoped<UsersService>()
            .AddScoped<PrintersService>()
            .AddScoped<PrinterProfileFilesService>()
            .AddScoped<PrinterCommandsService>()
            .AddScoped<PrinterActionSettingsService>()
            .AddScoped<PrinterWatchService>()
            .AddScoped<ExtensionsService>()
            .AddScoped<AgentProfilesService>()
            .AddScoped<DashboardsService>()
            .AddScoped<LibraryService>()
            .AddScoped<PrintHistoryService>()
            .AddScoped<PrintPictures>()
            .AddScoped<PrintJobFileDetails>()
            .AddScoped<PrintStartRecords>()
            .AddScoped<PrinterStateService>()
            .AddScoped<WorkspacesService>();

        services.AddSingleton<IPermissionPolicy, RolePermissionPolicy>();
        services.AddSingleton<PrinterWatchRegistry>();

        // Domain events are saved to the outbox with their change and delivered from there.
        services.AddSingleton<OutboxDispatcher>();
        services.AddSingleton<IOutboxSignal>(sp => sp.GetRequiredService<OutboxDispatcher>());
        services.AddScoped<IDomainEventHandler, EntityChangePublisher>();
        services.AddScoped<IDomainEventHandler, AgentProfilesPublisher>();
        services.AddScoped<IDomainEventHandler, LibraryContentRemover>();
        services.AddScoped<IDomainEventHandler, PrintPictureCapture>();
        services.AddSingleton<PrintPictureCaptures>();
        services.AddSingleton<PrintPictureRetries>();
        services.AddScoped<IDomainEventHandler, PrintJobFileDetailsRead>();
        services.AddSingleton<PrintJobFileDetailsReads>();
        services.AddSingleton<PrintJobFileDetailsRetries>();
        services.AddScoped<IDomainEventHandler, PrintPictureRemover>();
        services.AddSingleton<PrintPictureRemovalRetries>();
        services.AddSingleton<PrintPictureExpiry>();
        services.AddSingleton<LibraryContentRetries>();
        services.AddSingleton<AgentProfilePushes>();
        services.AddSingleton<AgentProfileRetries>();
        services.AddSingleton<AgentPushGate>();
        services.AddSingleton<PrinterStateRecorder>();
        services.AddSingleton<MissingPrinterActionsExpiry>();

        services.TryAddSingleton<ILibraryLimits, DefaultLibraryLimits>();
        services.TryAddSingleton<IPrintHistoryLimits, DefaultPrintHistoryLimits>();

        // The key comes from the host (ISecretKeySource).
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();

        return services;
    }
}
