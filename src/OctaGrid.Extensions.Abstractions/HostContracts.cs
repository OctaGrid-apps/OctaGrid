using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Extensions.Abstractions;

/// <summary>Receives the state a session reports. Implemented by the host.</summary>
public interface ITelemetrySink
{
    /// <summary>Publishes the printer's current state. May be called from any thread.</summary>
    void Send(PrinterTelemetry telemetry);
}

/// <summary>Services the host gives to a connector session.</summary>
public interface IConnectorContext
{
    /// <summary>Logger scoped to the connector and printer.</summary>
    ILogger Logger { get; }

    /// <summary>
    /// A folder the connector may use for its own cache and files. Created on first use. Each printer has its own. A
    /// connection test gets the folder of the saved printer, which its running session may be using, or for a printer
    /// that is not saved yet one that all such tests share. A test must therefore only read what is there.
    /// </summary>
    string DataDirectory { get; }
}
