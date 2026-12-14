using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Services;

/// <summary>
/// Shows Windows notifications for printer events that need the user (a print finished, failed or paused, a printer
/// error or warning) while the window is hidden or minimized. While the window is visible none is shown: the user sees
/// the printers on screen.
/// </summary>
public sealed class PrinterAlerts
{
    private readonly ISystemNotifications _notifications;
    private readonly IPrintersClient? _printers;
    private readonly IWorkspacesClient? _workspaces;
    private readonly ApplicationState? _state;
    private readonly ILogger<PrinterAlerts> _logger;
    private readonly Dictionary<Guid, UniversalPrinterState> _states = [];
    private volatile bool _inBackground;

    public PrinterAlerts(
        ISystemNotifications? notifications = null,
        IPrintersClient? printers = null,
        IWorkspacesClient? workspaces = null,
        ApplicationState? state = null,
        ILogger<PrinterAlerts>? logger = null)
    {
        _notifications = notifications ?? new NullSystemNotifications();
        _printers = printers;
        _workspaces = workspaces;
        _state = state;
        _logger = logger ?? NullLogger<PrinterAlerts>.Instance;
    }

    /// <summary>
    /// True while the window is hidden or minimized. Set on the UI thread, read on the threads printer events arrive
    /// on.
    /// </summary>
    public bool IsAppInBackground
    {
        get => _inBackground;
        set => _inBackground = value;
    }

    /// <summary>
    /// Receives every recorded printer event, on any thread, and shows a notification for those that need the user.
    /// </summary>
    public void Handle(PrinterEventRecorded recorded)
    {
        UniversalPrinterState? previous;
        lock (_states)
        {
            previous = _states.GetValueOrDefault(recorded.PrinterId);
            // Offline and Connecting are not kept as the previous state: after a short disconnect, a print that then
            // finishes is still compared with Printing and gets its notification.
            if (recorded.Event.State is { } state and not (UniversalPrinterState.Offline or UniversalPrinterState.Connecting))
            {
                _states[recorded.PrinterId] = state;
            }
        }

        if (!_inBackground || Describe(recorded.Event, previous) is not { } text)
        {
            return;
        }

        _ = ShowAsync(recorded.PrinterId, text);
    }

    /// <summary>
    /// Returns the notification text for an event, or null when it needs none. Only an event that ends or interrupts a
    /// print this app saw running gets one. Otherwise the app would notify at every start about the state the printer
    /// was already in (such as a print that finished last night), and about warnings while the printer is idle.
    /// </summary>
    /// <param name="printerEvent">The event.</param>
    /// <param name="previous">
    /// The state named by the printer's previous state change, or null when none was seen.
    /// </param>
    public static string? Describe(PrinterEvent printerEvent, UniversalPrinterState? previous)
    {
        if (previous is not (UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused))
        {
            return null;
        }

        return printerEvent switch
        {
            { State: UniversalPrinterState.Completed } => "Print finished.",
            { State: UniversalPrinterState.Failed } => "Print failed.",
            { State: UniversalPrinterState.Paused } => "Print paused.",
            { State: UniversalPrinterState.Error } => "The printer reports an error.",
            // Other states (printing, idle, cancelled by the user, offline) are no reason to call the user, nor is the
            // agent's own note that it skipped events.
            { State: not null } or { Code: "events.suppressed" } => null,
            { Severity: >= PrinterSeverity.Warning } => printerEvent.Message,
            _ => null
        };
    }

    private async Task ShowAsync(Guid printerId, string text)
    {
        var name = await FindNameAsync(printerId) ?? "OctaGrid";
        _notifications.Show(name, text);
    }

    // The name is looked up for each notification, so a renamed printer shows its new name. The selected workspace is
    // tried first; after a start at sign-in none may be selected yet, so all workspaces are tried after it.
    private async Task<string?> FindNameAsync(Guid printerId)
    {
        if (_printers is null)
        {
            return null;
        }

        try
        {
            var workspaceIds = new List<Guid>();
            if (_state?.SelectedWorkspace?.Id is { } selected)
            {
                workspaceIds.Add(selected);
            }

            if (_workspaces is not null)
            {
                var all = await _workspaces.GetWorkspaceListAsync(CancellationToken.None);
                workspaceIds.AddRange(all.Select(w => w.Id).Where(id => !workspaceIds.Contains(id)));
            }

            foreach (var workspaceId in workspaceIds)
            {
                try
                {
                    return (await _printers.GetPrinterAsync(workspaceId, printerId, CancellationToken.None)).Name;
                }
                catch (NotFoundException)
                {
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not find the name of printer {PrinterId} for a notification", printerId);
        }

        return null;
    }
}
