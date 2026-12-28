using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// How much the choices of a print start may hold. The backend checks them before it sends them and the agent checks them
/// again. Only the shape is checked here; the connector checks the values against the file and the printer.
/// </summary>
public static class PrintStartChoicesRules
{
    /// <summary>The highest plate number.</summary>
    public const int MaxPlate = 1000;

    /// <summary>The most start options one start may carry.</summary>
    public const int MaxOptions = 32;

    /// <summary>The longest key of a start option.</summary>
    public const int MaxOptionKeyLength = 64;

    /// <summary>The longest value of a start option.</summary>
    public const int MaxOptionValueLength = 256;

    /// <summary>The most shown filaments one start may carry.</summary>
    public const int MaxShownFilaments = 256;

    /// <summary>The highest number of a filament a spool may be chosen for.</summary>
    public const int MaxFilamentNumber = 1000;

    /// <summary>The longest id of a chosen spool.</summary>
    public const int MaxSpoolIdLength = 64;

    /// <summary>The problems with the choices, by field; empty when they may be sent.</summary>
    /// <param name="choices">The choices to check.</param>
    /// <returns>The error messages by field name.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Validate(PrintStartChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        if (choices.Plate is < 1 or > MaxPlate)
        {
            errors[nameof(choices.Plate)] = ["Choose one of the file's plates."];
        }

        if (choices.Options is { } options)
        {
            if (options.Count > MaxOptions)
            {
                errors[nameof(choices.Options)] = [$"Send at most {MaxOptions} start options."];
            }
            else if (options.Any(o => o.Key.Length is 0 or > MaxOptionKeyLength || o.Value is null || o.Value.Length > MaxOptionValueLength))
            {
                errors[nameof(choices.Options)] = ["A start option is missing or too long."];
            }
        }

        if (choices.ShownFilaments is { } filaments)
        {
            if (filaments.Count > MaxShownFilaments)
            {
                errors[nameof(choices.ShownFilaments)] = [$"Send at most {MaxShownFilaments} filaments."];
            }
            else if (filaments.Any(f => f?.Type is null || new[] { f.Type, f.Color, f.Source, f.Warning, f.ToolId, f.SpoolId, f.SpoolColor }.Any(t => t?.Length > PlateFilament.MaxTextLength)))
            {
                errors[nameof(choices.ShownFilaments)] = ["A filament is missing or too long."];
            }
        }

        if (choices.Spools is { } spools)
        {
            if (spools.Count is 0 or > MaxShownFilaments)
            {
                errors[nameof(choices.Spools)] = [$"Choose between 1 and {MaxShownFilaments} spools."];
            }
            else if (spools.Any(s => s.Key is < 1 or > MaxFilamentNumber
                || s.Value is not { SpoolId.Length: > 0 and <= MaxSpoolIdLength, Type.Length: <= PlateFilament.MaxTextLength }
                || s.Value.Color?.Length > PlateFilament.MaxTextLength))
            {
                errors[nameof(choices.Spools)] = ["A chosen spool is missing or too long."];
            }
        }

        return errors;
    }
}
