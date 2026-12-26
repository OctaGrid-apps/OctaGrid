using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Contracts;

public interface IClientMessageHandler
{
    void Handle(EntityChanged entity);

    /// <summary>
    /// A watched printer reported its state. May be called from any thread.
    /// </summary>
    /// <param name="telemetryMessage">The printer's current state.</param>
    /// <param name="sample">The history sample the agent stored from it, or null when it stored none.</param>
    void Handle(PrinterTelemetry telemetryMessage, TelemetrySample? sample);

    /// <summary>A new event was recorded for a printer. May be called from any thread.</summary>
    void Handle(PrinterEventRecorded recorded);

    /// <summary>A printer whose console this client has open wrote a new line to it. May be called from any thread.</summary>
    void Handle(PrinterConsoleLineRecorded recorded);

    /// <summary>A printer's actions, or the state of its toggles, changed. May be called from any thread.</summary>
    void Handle(PrinterActionsChanged changed);

    /// <summary>The connectors an agent offers changed. May be called from any thread.</summary>
    void Handle(AgentConnectorsChanged changed);
}
