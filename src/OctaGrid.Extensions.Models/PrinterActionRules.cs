using System.Buffers;
using System.Globalization;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// What a request to run a printer action may carry. The agent applies these rules before an action reaches the
/// connector, whatever the client checked, so a connector only ever gets values its action declared, within their limits.
/// </summary>
public static class PrinterActionRules
{
    private static readonly SearchValues<char> UppercaseHexDigits = SearchValues.Create("0123456789ABCDEF");

    /// <summary>Checks the supported version and exact encoding of a confirmation revision.</summary>
    /// <param name="revision">The fingerprint supplied with a descriptor or run.</param>
    /// <returns>True for a v1 prefix followed by 64 uppercase hexadecimal digits.</returns>
    public static bool IsConfirmationRevision(string? revision) =>
        revision is { Length: 67 } && revision.StartsWith("v1:", StringComparison.Ordinal)
        && !revision.AsSpan(3).ContainsAnyExcept(UppercaseHexDigits);

    /// <summary>The most characters an action id may have.</summary>
    public const int MaxIdLength = 128;

    /// <summary>The most characters a parameter value may have.</summary>
    public const int MaxValueLength = 256;

    /// <summary>The most characters an icon name (<see cref="PrinterActionDescriptor.Icon"/>) may have.</summary>
    public const int MaxIconLength = 64;

    /// <summary>
    /// Whether <paramref name="icon"/> has the form of an icon name: 1 to <see cref="MaxIconLength"/> characters, each
    /// <c>a</c>-<c>z</c>, <c>0</c>-<c>9</c> or <c>-</c>. It says nothing about whether the app has an icon by that name.
    /// </summary>
    /// <param name="icon">The name, as an action's <see cref="PrinterActionDescriptor.Icon"/> gives it.</param>
    public static bool IsIconName(string? icon) =>
        !string.IsNullOrEmpty(icon)
        && icon.Length <= MaxIconLength
        && icon.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>
    /// Whether <paramref name="color"/> has the form of an action's colour (<see cref="PrinterActionDescriptor.Color"/>):
    /// six hex digits, RRGGBB, without a leading <c>#</c>.
    /// </summary>
    /// <param name="color">The colour, as an action gives it.</param>
    public static bool IsColor(string? color) => color is { Length: 6 } && color.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Checks a run against the action it names. Returns the problems by field (<c>on</c>, or the parameter's key), in
    /// words for the user; empty when the run is acceptable.
    /// </summary>
    /// <param name="action">The action, as the printer's connector lists it.</param>
    /// <param name="run">What the user asked for.</param>
    public static IReadOnlyDictionary<string, string> Validate(PrinterActionDescriptor action, PrinterActionRun run)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(run);

        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        switch (action.Kind)
        {
            case PrinterActionKind.Toggle when run.On is null:
                errors["on"] = "Choose whether to switch it on or off.";
                break;
            case PrinterActionKind.Button when run.On is not null:
                errors["on"] = "This action cannot be switched on or off.";
                break;
        }

        // A connector that declares a key twice is refused rather than left to throw: which declaration counts is unclear.
        if (action.Parameters.GroupBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            errors[twice.Key] = "The action declares this parameter more than once.";
            return errors;
        }

        var parameters = action.Parameters.ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var key in run.Arguments.Keys)
        {
            if (!parameters.ContainsKey(key))
            {
                errors[key] = "This action has no such parameter.";
            }
        }

        foreach (var parameter in action.Parameters)
        {
            run.Arguments.TryGetValue(parameter.Key, out var value);
            if (CheckValue(parameter, value) is { } error)
            {
                errors[parameter.Key] = error;
            }
        }

        return errors;
    }

    private static string? CheckValue(SettingField parameter, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return parameter.Required ? $"Enter a value for {parameter.Label}." : null;
        }

        if (value.Length > MaxValueLength)
        {
            return $"{parameter.Label} can have at most {MaxValueLength} characters.";
        }

        if (value.Any(ConsoleCommandRules.IsLineBreakOrControl))
        {
            return $"{parameter.Label} must be a single line of plain text.";
        }

        return parameter.Type switch
        {
            SettingFieldType.Number => CheckNumber(parameter, value),
            SettingFieldType.Boolean when !bool.TryParse(value, out _) => $"{parameter.Label} must be true or false.",
            SettingFieldType.Choice when parameter.Choices is null || !parameter.Choices.Contains(value, StringComparer.Ordinal) =>
                $"Choose one of the values offered for {parameter.Label}.",
            _ => null,
        };
    }

    private static string? CheckNumber(SettingField parameter, string value)
    {
        // A number without limits could send anything to the printer, so the action is refused rather than run unbounded.
        if (parameter.Minimum is not { } minimum || parameter.Maximum is not { } maximum)
        {
            return $"{parameter.Label} has no limits declared, so the action cannot run.";
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
        {
            return $"{parameter.Label} must be a number.";
        }

        return number < minimum || number > maximum
            ? string.Create(CultureInfo.InvariantCulture, $"{parameter.Label} must be between {minimum} and {maximum}.")
            : null;
    }
}
