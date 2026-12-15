namespace OctaGrid.Data.Models;

/// <summary>The numbers one choice of a printer's own action stands for, by value key; stored with the action.</summary>
public sealed record PrinterUserActionChoice(string ParameterKey, string Name, Dictionary<string, double> Values);
