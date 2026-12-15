using System.Text.Json;
using System.Text.RegularExpressions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>
/// The Klipper macros a printer offers as actions, found in its <c>configfile</c> object. Klipper says nothing about what a
/// macro does, so each is a <see cref="PrinterActionSource.Discovered"/> button that may run only while the printer is
/// idle, without parameters: it runs with the macro's own defaults.
/// </summary>
internal static partial class KlipperMacros
{
    private const string ActionPrefix = "macro:";
    private const string Section = "gcode_macro ";

    // What Klipper reports as the description of a macro that has none.
    private const string NoDescription = "G-Code macro";

    /// <summary>The objects to query to call <see cref="Discover" />.</summary>
    /// <remarks>
    /// <c>config</c> rather than <c>settings</c>: it keeps the section names as written, which is how the user knows the
    /// macros, while <c>settings</c> has them in lower case.
    /// </remarks>
    public static object Query { get; } = new
    {
        objects = new Dictionary<string, string[]?> { ["configfile"] = ["config"] }
    };

    /// <summary>
    /// Reads the answer to <see cref="Query" />. Leaves out macros whose name starts with an underscore (by convention
    /// helpers that are not meant to be run by hand), macros that replace a command of Klipper's own
    /// (<c>rename_existing</c>, such as PAUSE or M109, which the app already covers), and names that are not a plain
    /// command word, because the name is what is sent to the printer.
    /// </summary>
    public static IReadOnlyList<PrinterActionDescriptor> Discover(JsonElement answer)
    {
        var status = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("status", out var inner) ? inner : answer;
        if (status.ValueKind != JsonValueKind.Object ||
            !status.TryGetProperty("configfile", out var configfile) || configfile.ValueKind != JsonValueKind.Object ||
            !configfile.TryGetProperty("config", out var config) || config.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var actions = new List<PrinterActionDescriptor>();
        foreach (var section in config.EnumerateObject())
        {
            if (!section.Name.StartsWith(Section, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = section.Name[Section.Length..].Trim();
            if (name.StartsWith('_') || !CommandName().IsMatch(name) || Option(section.Value, "rename_existing") is not null)
            {
                continue;
            }

            var description = Option(section.Value, "description");
            actions.Add(new PrinterActionDescriptor(
                ActionPrefix + name,
                name,
                PrinterActionKind.Button,
                PrinterActionDanger.Medium,
                [UniversalPrinterState.Idle])
            {
                Description = string.IsNullOrWhiteSpace(description) || description == NoDescription ? null : description,
                Icon = PrinterActionIcons.Macro,
                Source = PrinterActionSource.Discovered,
            });
        }

        return actions;
    }

    /// <summary>The macro an action of <see cref="Discover" /> runs, or null when the id names none.</summary>
    public static string? MacroOf(string actionId) =>
        actionId.StartsWith(ActionPrefix, StringComparison.Ordinal) && CommandName().IsMatch(actionId[ActionPrefix.Length..])
            ? actionId[ActionPrefix.Length..]
            : null;

    private static string? Option(JsonElement section, string key) =>
        section.ValueKind == JsonValueKind.Object && section.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // A letter, then letters, digits and underscores: nothing that could end the command or add another to it.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex CommandName();
}
