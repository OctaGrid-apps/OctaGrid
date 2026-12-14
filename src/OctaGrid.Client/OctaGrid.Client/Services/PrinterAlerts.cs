using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Services;

/// <summary>
/// Tells the user, through the operating system, about printer events that need them (a print finished, failed or
/// paused, an error, a warning) while the app's window is hidden or minimized. With the window open the user sees the
/// printers themselves.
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

    /// <summary>Whether the window is hidden or minimized. Set by the UI; read on the threads events arrive on.</summary>
    public bool IsAppInBackground
    {
        get => _inBackground;
        set => _inBackground = value;
    }

    /// <summary>Takes every recorded event, on any thread, and shows those that need the user.</summary>
    public void Handle(PrinterEventRecorded recorded)
    {
        UniversalPrinterState? previous;
        lock (_states)
        {
            previous = _states.GetValueOrDefault(recorded.PrinterId);
            // Not the connection's own states: a print that ends right after a dropped connection came back still
            // ended a print this app saw running.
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
    /// What to tell the user about the event, or null when it does not need them. Only what ends or interrupts a print
    /// this app saw running counts: the state a printer is in when the app connects to it (such as a print that
    /// finished last night) and warnings while it is idle would otherwise come again at every start.
    /// </summary>
    /// <param name="printerEvent">The event.</param>
    /// <param name="previous">The state the printer's last state change named before this event; null when none was seen.</param>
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

    // Looked up each time, so a renamed printer shows its new name. The selected workspace is tried first; with the
    // window hidden since sign-in none may be selected yet.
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
