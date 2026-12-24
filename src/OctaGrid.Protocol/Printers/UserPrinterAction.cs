using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// A printer action a user wrote: lines of G-code, with <c>{name}</c> placeholders for its parameters. It is saved with
/// the printer and pushed to the printer's agent, which offers it next to the connector's actions and sends the lines
/// to the printer as its connector allows. <see cref="UserPrinterActionRules" /> decides what it may contain.
/// </summary>
/// <param name="Id">The action's id; <see cref="Guid.Empty" /> for one that is not saved yet.</param>
/// <param name="Name">The name shown on its button.</param>
/// <param name="Gcode">
/// The G-code, one command per line. A placeholder such as <c>{temp}</c> is replaced by the value of the parameter with
/// that key, and one such as <c>{material.bed}</c> by a value of the chosen choice (<see cref="ChoiceValues" />).
/// </param>
/// <param name="Danger">Decides who may run it and how it is confirmed; any level may be chosen. JSON without it is refused, because it would read as harmless.</param>
/// <param name="AvailableStates">The printer states in which it may run.</param>
public sealed record UserPrinterAction(
    Guid Id,
    string Name,
    string Gcode,
    [property: JsonRequired] PrinterActionDanger Danger,
    [property: JsonConverter(typeof(WireEnumListConverter<UniversalPrinterState>))]
    IReadOnlyList<UniversalPrinterState> AvailableStates)
{
    /// <summary>What the action does, shown as its tooltip and when it is confirmed.</summary>
    public string? Description { get; init; }

    /// <summary>The icon's name; see <see cref="PrinterActionDescriptor.Icon" />.</summary>
    public string? Icon { get; init; }

    /// <summary>An accent colour as six hex digits (see <see cref="PrinterActionDescriptor.Color"/>), or null for the theme's.</summary>
    public string? Color { get; init; }

    /// <summary>The values the user enters before it runs: numbers, choices and short text.</summary>
    public IReadOnlyList<SettingField> Parameters { get; init; } = [];

    /// <summary>
    /// What the choices of its choice parameters stand for, when they stand for more than their name. A parameter
    /// with such values is used in the G-code only as <c>{parameter.value}</c>, never as <c>{parameter}</c>, so its
    /// choices may have any name.
    /// </summary>
    public IReadOnlyList<UserPrinterActionChoice> ChoiceValues { get; init; } = [];
}
