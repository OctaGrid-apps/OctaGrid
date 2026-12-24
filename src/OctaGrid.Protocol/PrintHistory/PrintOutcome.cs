using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.PrintHistory;

/// <summary>How a print job ended.</summary>
[JsonConverter(typeof(WireEnumConverter<PrintOutcome>))]
public enum PrintOutcome
{
    /// <summary>The print finished.</summary>
    Completed,

    /// <summary>The print ended with an error, or the printer faulted during it.</summary>
    Failed,

    /// <summary>The print was cancelled.</summary>
    Cancelled,

    /// <summary>The job is over, but how it ended was not seen.</summary>
    [WireFallback]
    Unknown,
}
