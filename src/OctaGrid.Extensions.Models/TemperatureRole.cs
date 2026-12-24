using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// What a <see cref="TemperatureSensor"/> measures. The values are sent over the wire, so they never change; new ones are
/// added at the end. The host reads a value it does not know as <see cref="Other"/>.
/// </summary>
[JsonConverter(typeof(WireEnumConverter<TemperatureRole>))]
public enum TemperatureRole
{
    /// <summary>Anything the other roles do not describe, such as an auxiliary heater.</summary>
    [WireFallback]
    Other,

    /// <summary>A nozzle (hotend) heater.</summary>
    Nozzle,

    /// <summary>The bed heater.</summary>
    Bed,

    /// <summary>The air in the enclosure, measured or heated.</summary>
    Chamber,

    /// <summary>A controller board or its processor (MCU).</summary>
    Board,

    /// <summary>The computer that runs the printer's firmware or host software, such as a Raspberry Pi.</summary>
    Host,

    /// <summary>A stepper motor driver.</summary>
    Driver
}
