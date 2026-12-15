namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What one choice of a user's action's choice parameter stands for: named values the G-code reads as
/// <c>{parameter.value}</c>. A Preheat action can offer <c>PLA</c> and <c>PETG</c> as its <c>material</c>, each with
/// its own <c>nozzle</c> and <c>bed</c> temperatures, used as <c>{material.nozzle}</c> and <c>{material.bed}</c>.
/// </summary>
/// <param name="ParameterKey">The key of the choice parameter.</param>
/// <param name="Name">The choice, as listed in the parameter's choices.</param>
/// <param name="Values">The numbers this choice stands for, by value key. Every choice of the parameter has the same keys.</param>
public sealed record UserPrinterActionChoice(string ParameterKey, string Name, IReadOnlyDictionary<string, double> Values);
