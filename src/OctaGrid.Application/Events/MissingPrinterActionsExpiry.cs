using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Application.Events;

/// <summary>
/// Counts the days on which a printer is online while it leaves out actions users changed, and forgets those changes
/// once it has left one out on <see cref="Printer.DaysBeforeMissingActionIsForgotten"/> days
/// (<see cref="Printer.CountMissingActionsDay"/>). Reads and writes only the database: no agent is asked. Every host runs
/// it next to the outbox; the agent gets the printer's settings again from the outbox when something is forgotten.
/// </summary>
public sealed class MissingPrinterActionsExpiry
{
    /// <summary>How long the loop waits between two passes; a day counts once however many passes see it.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly ILogger<MissingPrinterActionsExpiry> _logger;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public MissingPrinterActionsExpiry(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<MissingPrinterActionsExpiry>? logger = null)
    {
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<MissingPrinterActionsExpiry>.Instance;
    }

    /// <summary>Runs a pass at once and then every <see cref="Interval"/>, until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await CountAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Could not count the days printers left out changed actions; trying again later");
                }

                await Task.Delay(Interval, _time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Counts today for every online printer that leaves out changed actions, once.</summary>
    public async Task CountAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        List<Guid> printerIds;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            printerIds = await scope.ServiceProvider.GetRequiredService<OctaGridContext>().Printers.AsNoTracking()
                .Where(p => p.Status != null && p.Status.HasMissingActions)
                .Select(p => p.Id)
                .ToListAsync(cancellationToken);
        }

        // Each printer on its own: one whose save fails (a user changed it at the same moment) is counted next pass.
        foreach (var printerId in printerIds)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();
                var printer = await context.Printers.FirstOrDefaultAsync(p => p.Id == printerId, cancellationToken);
                // A printer that is off, or whose state is not known, forgets nothing.
                if (printer?.Status?.State is not { } state || state is UniversalPrinterState.Offline or UniversalPrinterState.Connecting)
                {
                    continue;
                }

                if (printer.CountMissingActionsDay(today))
                {
                    await context.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not count the missing actions of printer {PrinterId}; trying again later", printerId);
            }
        }
    }
}
