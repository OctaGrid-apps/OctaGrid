using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Contracts;

/// <summary>
/// Which printers this client shows. Live telemetry arrives only for those printers, and console lines only for those
/// whose console is open, through <see cref="IClientMessageHandler"/>.
/// </summary>
public interface IPrinterTelemetryClient
{
    /// <summary>
    /// Replaces the printers this client shows, and returns the state and recent history of those it did not show
    /// before, plus those in <paramref name="resume"/>.
    /// </summary>
    /// <param name="printerIds">Every printer the client shows; empty to show none.</param>
    /// <param name="consoleIds">
    /// Those of <paramref name="printerIds"/> whose console the client has open. Lines written before the call returned may
    /// not arrive, so read the console again after it.
    /// </param>
    /// <param name="resume">
    /// Printers the client wants the state of again although it may already show them (something new started showing
    /// them, or the connection was restored), each with the time of the last history sample the client has, to get only
    /// what came after it; <see cref="DateTimeOffset.MinValue"/> for all of it,
    /// <see cref="DateTimeOffset.MaxValue"/> for only the state.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>A printer the user may not view comes back offline instead of failing the call.</remarks>
    Task<IReadOnlyList<PrinterBackfill>> WatchAsync(
        IReadOnlyCollection<Guid> printerIds,
        IReadOnlyCollection<Guid> consoleIds,
        IReadOnlyDictionary<Guid, DateTimeOffset>? resume,
        CancellationToken cancellationToken);
}
