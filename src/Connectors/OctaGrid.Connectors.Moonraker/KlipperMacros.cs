using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>
/// The Klipper macros a printer offers as actions, found in its <c>configfile</c> object. Klipper says nothing about what a
/// macro does or when it is safe to run, so each is a <see cref="PrinterActionSource.Discovered"/> button with no states:
/// it runs only once a user has chosen them. The parameters its template reads become optional text fields, filled in with the default the template writes
/// out: one left empty is not sent, so the macro's own default applies, and Klipper checks the values it gets (a
/// temperature above a heater's limit, say).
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
    public static IReadOnlyList<PrinterActionDescriptor> Discover(JsonElement answer) => ReadCatalog(answer) ?? [];

    internal static IReadOnlyList<PrinterActionDescriptor>? ReadCatalog(JsonElement answer)
    {
        var status = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("status", out var inner) ? inner : answer;
        if (status.ValueKind != JsonValueKind.Object ||
            !status.TryGetProperty("configfile", out var configfile) || configfile.ValueKind != JsonValueKind.Object ||
            !configfile.TryGetProperty("config", out var config) || config.ValueKind != JsonValueKind.Object)
        {
            return null;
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
            var gcode = Option(section.Value, "gcode");
            var parameters = ParametersOf(gcode);
            actions.Add(new PrinterActionDescriptor(
                ActionPrefix + name,
                name,
                PrinterActionKind.Button,
                PrinterActionDanger.Medium,
                [])
            {
                Description = string.IsNullOrWhiteSpace(description) || description == NoDescription ? null : description,
                Icon = PrinterActionIcons.Macro,
                Parameters = parameters,
                Revision = string.IsNullOrWhiteSpace(gcode) ? null : RevisionOf(gcode),
                Source = PrinterActionSource.Discovered,
            });
        }

        return actions;
    }

    /// <summary>
    /// The command that runs a macro with the values given: <c>LOAD_FILAMENT TEMP=240</c>. Only the macro's parameters
    /// are sent, in the order it reads them, and only those with a value.
    /// </summary>
    /// <exception cref="ValidationException">A value could end the parameter or the command.</exception>
    public static string CommandOf(string macro, IReadOnlyList<SettingField> parameters, IReadOnlyDictionary<string, string> values)
    {
        var command = new StringBuilder(macro);
        foreach (var parameter in parameters)
        {
            if (!values.TryGetValue(parameter.Key, out var value) || value.Length == 0)
            {
                continue;
            }

            if (!ParameterValue().IsMatch(value))
            {
                throw new ValidationException(
                    parameter.Key, $"{parameter.Label} can have at most 64 characters, and no spaces, quotes, ';' or '#'.");
            }

            command.Append(' ').Append(parameter.Key).Append('=').Append(value);
        }

        return command.ToString();
    }

    /// <summary>
    /// A fingerprint of a macro's code, so that a user's setup of a macro is not applied to other code under the same
    /// name. Each line is trimmed and empty lines left out, so reformatting alone does not change it.
    /// </summary>
    internal static string RevisionOf(string? gcode)
    {
        var lines = (gcode ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }

    /// <summary>The macro an action of <see cref="Discover" /> runs, or null when the id names none.</summary>
    public static string? MacroOf(string actionId) =>
        actionId.StartsWith(ActionPrefix, StringComparison.Ordinal) && CommandName().IsMatch(actionId[ActionPrefix.Length..])
            ? actionId[ActionPrefix.Length..]
            : null;

    // The parameters a template reads, as Klipper hands them over: upper-case keys. Those starting with an underscore are
    // left out, as Mainsail does: by convention they are for other macros. A field is filled in only with a default that
    // is written out (a number or a quoted text) and can be sent as it is; one taken from a variable is not known until
    // the macro runs.
    private static IReadOnlyList<SettingField> ParametersOf(string? gcode)
    {
        if (string.IsNullOrEmpty(gcode))
        {
            return [];
        }

        var found = new List<string>();
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in ParameterUse().Matches(gcode))
        {
            var key = (match.Groups["dot"].Success ? match.Groups["dot"] : match.Groups["index"].Success ? match.Groups["index"] : match.Groups["in"])
                .Value.ToUpperInvariant();
            if (key.StartsWith('_'))
            {
                continue;
            }

            if (!found.Contains(key))
            {
                found.Add(key);
            }

            // A default that could not be sent as written is left out, so the field starts empty and the macro uses it.
            if (match.Groups["default"].Success && !defaults.ContainsKey(key)
                && match.Groups["default"].Value.Trim('"', '\'') is var written && ParameterValue().IsMatch(written))
            {
                defaults[key] = written;
            }
        }

        return found
            .Select(key => new SettingField(
                key, key, SettingFieldType.Text, Required: false, DefaultValue: defaults.GetValueOrDefault(key)))
            .ToList();
    }

    private static string? Option(JsonElement section, string key) =>
        section.ValueKind == JsonValueKind.Object && section.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // params.NAME (with a written-out default after it, if any), params['NAME'], or 'NAME' in params. Not rawparams, which
    // hands the whole line on and names no parameter.
    [GeneratedRegex("""
        (?<![A-Za-z0-9_])params\.(?<dot>[A-Za-z_][A-Za-z0-9_]*)(?:\s*\|\s*default\(\s*(?<default>-?\d+(?:\.\d+)?|"[^"\n]*"|'[^'\n]*')\s*[,)])?
        |(?<![A-Za-z0-9_])params\s*\[\s*['"](?<index>[A-Za-z_][A-Za-z0-9_]*)['"]\s*\]
        |['"](?<in>[A-Za-z_][A-Za-z0-9_]*)['"]\s+(?:not\s+)?in\s+params(?![A-Za-z0-9_])
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ParameterUse();

    // One word of Klipper's parameter syntax: a space would start another parameter, a quote a quoted value, and ';' or
    // '#' a comment that swallows the rest of the line.
    [GeneratedRegex("""^[^\s"';#]{1,64}$""")]
    private static partial Regex ParameterValue();

    // A letter, then letters, digits and underscores: nothing that could end the command or add another to it.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex CommandName();
}
