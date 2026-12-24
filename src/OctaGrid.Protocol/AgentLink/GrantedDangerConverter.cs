using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink;

/// <summary>
/// Reads the most dangerous action a user may run. It refuses a value this version does not know: the enum's fallback is
/// the highest danger, which is careful for an action but would grant the user the most.
/// </summary>
internal sealed class GrantedDangerConverter : JsonStringEnumConverter<PrinterActionDanger>
{
    public GrantedDangerConverter()
        : base(namingPolicy: null, allowIntegerValues: false)
    {
    }
}
