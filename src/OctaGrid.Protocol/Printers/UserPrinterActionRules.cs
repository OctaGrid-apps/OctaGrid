using System.Globalization;
using System.Text.RegularExpressions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What a <see cref="UserPrinterAction" /> may contain, and how its G-code is filled in. The backend checks an action
/// when it is saved; the agent checks it again and fills it in when it runs, so a value can never add a command: numbers
/// are formatted by the agent, text and choices may hold only letters, digits, <c>.</c>, <c>-</c> and <c>_</c>, and a
/// choice that stands for values (<see cref="UserPrinterAction.ChoiceValues" />) adds only those numbers.
/// </summary>
public static partial class UserPrinterActionRules
{
    /// <summary>The prefix of the action id under which the agent offers a user's action.</summary>
    public const string IdPrefix = "user:";

    /// <summary>The longest name.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The longest description.</summary>
    public const int MaxDescriptionLength = 256;

    /// <summary>The most characters of G-code.</summary>
    public const int MaxGcodeLength = 4096;

    /// <summary>The most commands, not counting empty lines.</summary>
    public const int MaxLines = 50;

    /// <summary>The most parameters.</summary>
    public const int MaxParameters = 8;

    /// <summary>The most choices of a choice parameter.</summary>
    public const int MaxChoices = 32;

    /// <summary>The longest text or choice value.</summary>
    public const int MaxTextLength = 64;

    /// <summary>The most values a choice stands for.</summary>
    public const int MaxChoiceValues = 8;

    /// <summary>The longest name of a choice that stands for values.</summary>
    public const int MaxChoiceNameLength = 32;

    /// <summary>The largest size of a value a choice stands for.</summary>
    public const double MaxChoiceValue = 1_000_000;

    /// <summary>The id under which the agent offers an action.</summary>
    /// <param name="id">The action's id.</param>
    /// <returns>The action id, such as <c>user:0f8f…</c>.</returns>
    public static string ActionIdOf(Guid id) => IdPrefix + id.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>The problems with an action, by field; empty when it may be saved and run.</summary>
    /// <param name="action">The action to check.</param>
    /// <returns>The error messages by field name.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Validate(UserPrinterAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var errors = new Dictionary<string, List<string>>();
        void Add(string field, string message)
        {
            if (!errors.TryGetValue(field, out var list))
            {
                errors[field] = list = [];
            }

            if (!list.Contains(message))
            {
                list.Add(message);
            }
        }

        if (string.IsNullOrWhiteSpace(action.Name) || action.Name.Trim().Length > MaxNameLength || HasControl(action.Name))
        {
            Add(nameof(action.Name), $"Give the action a name of at most {MaxNameLength} characters on one line.");
        }

        if (action.Description is { } description && (description.Length > MaxDescriptionLength || HasControl(description)))
        {
            Add(nameof(action.Description), $"The description can have at most {MaxDescriptionLength} characters on one line.");
        }

        if (action.Icon is { Length: > 0 } icon && !PrinterActionRules.IsIconName(icon))
        {
            Add(nameof(action.Icon), $"An icon name has at most {PrinterActionRules.MaxIconLength} characters: a-z, 0-9 and '-'.");
        }

        if (action.Color is { } color && !PrinterActionRules.IsColor(color))
        {
            Add(nameof(action.Color), "A colour is six hex digits, such as 3FB68B.");
        }

        if (!Enum.IsDefined(action.Danger))
        {
            Add(nameof(action.Danger), "Choose a danger level.");
        }

        if (action.AvailableStates is not { Count: > 0 } || action.AvailableStates.Any(s => !Enum.IsDefined(s)))
        {
            Add(nameof(action.AvailableStates), "Choose at least one printer state in which the action may run.");
        }

        // An imported file can hold lists of any length and nulls the types do not allow. The checks after this one look
        // parameters up by key and compare every choice with every other, so they run only on lists of an allowed size.
        var parameters = action.Parameters ?? [];
        if (!ValidateLists(parameters, action.ChoiceValues ?? [], Add))
        {
            return Result();
        }

        var choiceValues = ValuesByParameter(action);
        ValidateParameters(parameters, choiceValues, Add);
        ValidateChoiceValues(action.ChoiceValues ?? [], parameters, Add);
        ValidateGcode(action.Gcode, parameters, choiceValues, Add);

        return Result();

        IReadOnlyDictionary<string, IReadOnlyList<string>> Result() => errors.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)e.Value);
    }

    /// <summary>
    /// The commands to send, with the values filled in. The values must already have passed
    /// <see cref="PrinterActionRules.Validate" /> against <see cref="ToDescriptor" />.
    /// </summary>
    /// <param name="action">The action, which <see cref="Validate" /> accepted.</param>
    /// <param name="arguments">The values by parameter key; a missing one takes the parameter's default.</param>
    /// <returns>One command per line, without empty lines.</returns>
    /// <exception cref="ValidationException">A value is missing or holds something other than allowed, or a filled-in line is too long.</exception>
    public static IReadOnlyList<string> Render(UserPrinterAction action, IReadOnlyDictionary<string, string> arguments)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(arguments);
        var choiceValues = ValuesByParameter(action);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in action.Parameters)
        {
            var value = arguments.TryGetValue(parameter.Key, out var given) && !string.IsNullOrEmpty(given) ? given : parameter.DefaultValue;
            if (choiceValues.TryGetValue(parameter.Key, out var choices))
            {
                var chosen = choices.FirstOrDefault(c => string.Equals(c.Name, value, StringComparison.Ordinal))
                    ?? throw new ValidationException(parameter.Key, $"{parameter.Label} must be one of its choices.");
                foreach (var (key, number) in chosen.Values)
                {
                    values[$"{parameter.Key}.{key}"] = FormatNumber(number);
                }

                continue;
            }

            values[parameter.Key] = Format(parameter, value);
        }

        var commands = new List<string>();
        foreach (var line in Lines(action.Gcode))
        {
            var filled = Placeholder().Replace(line, m => values.TryGetValue(m.Groups[1].Value, out var v)
                ? v
                : throw new ValidationException("gcode", $"The G-code uses {{{m.Groups[1].Value}}}, which is not a parameter."));
            if (!ConsoleCommandRules.TryNormalize(filled, out var command, out var error))
            {
                throw new ValidationException("gcode", error ?? "A command is not valid.");
            }

            commands.Add(command);
        }

        return commands;
    }

    /// <summary>The action as the agent offers it: a button, listed as <see cref="PrinterActionSource.UserDefined" />.</summary>
    /// <param name="action">The action.</param>
    /// <returns>Its descriptor.</returns>
    public static PrinterActionDescriptor ToDescriptor(UserPrinterAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new PrinterActionDescriptor(ActionIdOf(action.Id), action.Name.Trim(), PrinterActionKind.Button, action.Danger, action.AvailableStates)
        {
            Description = string.IsNullOrWhiteSpace(action.Description) ? null : action.Description.Trim(),
            Icon = action.Icon,
            Color = action.Color,
            Parameters = action.Parameters,
            Source = PrinterActionSource.UserDefined,
        };
    }

    private static bool ValidateLists(IReadOnlyList<SettingField> parameters, IReadOnlyList<UserPrinterActionChoice> choiceValues, Action<string, string> add)
    {
        if (parameters.Count > MaxParameters)
        {
            add("Parameters", $"An action can have at most {MaxParameters} parameters.");
            return false;
        }

        if (choiceValues.Count > MaxParameters * MaxChoices)
        {
            add("ChoiceValues", $"The choices of an action can stand for values at most {MaxParameters * MaxChoices} times.");
            return false;
        }

        var valid = true;
        foreach (var parameter in parameters)
        {
            if (parameter?.Key is null)
            {
                add("Parameters", "A parameter has no key.");
                valid = false;
            }
            else if (parameter.Choices is { Count: > MaxChoices })
            {
                add($"Parameters.{parameter.Key}", $"{parameter.Key} can have at most {MaxChoices} choices.");
                valid = false;
            }
        }

        if (choiceValues.Any(c => c?.ParameterKey is null))
        {
            add("ChoiceValues", "The values of a choice name no parameter.");
            valid = false;
        }

        return valid;
    }

    private static void ValidateParameters(
        IReadOnlyList<SettingField> parameters,
        Dictionary<string, List<UserPrinterActionChoice>> choiceValues,
        Action<string, string> add)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in parameters)
        {
            var field = $"Parameters.{p.Key}";
            if (!Key().IsMatch(p.Key ?? string.Empty))
            {
                add("Parameters", $"\"{p.Key}\" is not a parameter key: use a lowercase letter, then lowercase letters, digits or '_' (at most 32).");
                continue;
            }

            if (!keys.Add(p.Key!))
            {
                add(field, $"There are two parameters named {p.Key}.");
            }

            if (string.IsNullOrWhiteSpace(p.Label) || p.Label.Length > MaxNameLength || HasControl(p.Label))
            {
                add(field, $"Give {p.Key} a label of at most {MaxNameLength} characters.");
            }

            if (p.Help is { } help && (help.Length > MaxDescriptionLength || HasControl(help)))
            {
                add(field, $"The hint of {p.Key} can have at most {MaxDescriptionLength} characters on one line.");
            }

            if (p.DefaultValue is { Length: > MaxTextLength })
            {
                add(field, $"The default of {p.Key} can have at most {MaxTextLength} characters.");
            }

            if (p.Type != SettingFieldType.Choice && p.Choices is { Count: > 0 })
            {
                add(field, $"{p.Key} has choices, but it is not a choice.");
            }

            if (p.Secret)
            {
                add(field, $"{p.Key} cannot be a secret.");
            }

            if (p.EncryptedSchemes is not null)
            {
                add(field, $"{p.Key} cannot list encrypted schemes: it is not a connection address.");
            }

            if (!p.Required && string.IsNullOrEmpty(p.DefaultValue))
            {
                add(field, $"{p.Key} is optional, so it needs a default value.");
            }

            switch (p.Type)
            {
                case SettingFieldType.Number:
                    if (p.Minimum is not { } min || p.Maximum is not { } max || !double.IsFinite(min) || !double.IsFinite(max) || min > max)
                    {
                        add(field, $"{p.Key} needs a smallest and a largest value.");
                    }

                    break;
                case SettingFieldType.Choice when choiceValues.ContainsKey(p.Key!):
                    // Its names never reach the printer, only the numbers they stand for.
                    if (p.Choices is not { Count: > 0 } named || named.Count > MaxChoices || named.Any(c => !ChoiceName().IsMatch(c ?? string.Empty))
                        || named.Distinct(StringComparer.Ordinal).Count() != named.Count)
                    {
                        add(field, $"{p.Key} needs 1 to {MaxChoices} different choices, each named in at most {MaxChoiceNameLength} characters without braces, ':' or ','.");
                    }

                    break;
                case SettingFieldType.Choice:
                    if (p.Choices is not { Count: > 0 } choices || choices.Count > MaxChoices || choices.Any(c => !SafeText().IsMatch(c ?? string.Empty)))
                    {
                        add(field, $"{p.Key} needs 1 to {MaxChoices} choices, each of letters, digits, '.', '-' or '_'.");
                    }

                    break;
                case SettingFieldType.Text:
                    break;
                default:
                    add(field, $"{p.Key} must be a number, a choice or text.");
                    break;
            }

            if (!string.IsNullOrEmpty(p.DefaultValue) && choiceValues.ContainsKey(p.Key!))
            {
                if (p.Choices?.Contains(p.DefaultValue, StringComparer.Ordinal) != true)
                {
                    add(field, $"The default of {p.Key} must be one of its choices.");
                }
            }
            else if (!string.IsNullOrEmpty(p.DefaultValue))
            {
                try
                {
                    Format(p, p.DefaultValue);
                }
                catch (ValidationException ex)
                {
                    add(field, ex.Errors.Values.FirstOrDefault() ?? $"The default of {p.Key} is not allowed.");
                }
            }
        }
    }

    private static void ValidateChoiceValues(IReadOnlyList<UserPrinterActionChoice> choiceValues, IReadOnlyList<SettingField> parameters, Action<string, string> add)
    {
        foreach (var group in choiceValues.GroupBy(c => c?.ParameterKey ?? string.Empty, StringComparer.Ordinal))
        {
            var parameter = parameters.FirstOrDefault(p => string.Equals(p.Key, group.Key, StringComparison.Ordinal));
            if (parameter is not { Type: SettingFieldType.Choice })
            {
                add("ChoiceValues", $"\"{group.Key}\" is not a choice parameter of this action.");
                continue;
            }

            var field = $"Parameters.{parameter.Key}";
            var choices = group.ToList();
            var names = parameter.Choices ?? [];
            if (choices.Count != names.Count || names.Any(n => choices.Count(c => string.Equals(c.Name, n, StringComparison.Ordinal)) != 1))
            {
                add(field, $"Give every choice of {parameter.Key} its values, once.");
                continue;
            }

            var keys = choices[0].Values?.Keys.ToHashSet(StringComparer.Ordinal) ?? [];
            if (keys.Count is 0 or > MaxChoiceValues || keys.Any(k => !Key().IsMatch(k)))
            {
                add(field, $"The choices of {parameter.Key} stand for 1 to {MaxChoiceValues} values, each named like a parameter key.");
                continue;
            }

            foreach (var choice in choices)
            {
                if (choice.Values is null || !keys.SetEquals(choice.Values.Keys))
                {
                    add(field, $"Every choice of {parameter.Key} needs the same values: {string.Join(", ", keys.Order(StringComparer.Ordinal))}.");
                    break;
                }

                if (choice.Values.Values.Any(v => !double.IsFinite(v) || Math.Abs(v) > MaxChoiceValue))
                {
                    add(field, $"The values of {choice.Name} must be numbers no larger than {MaxChoiceValue:0}.");
                    break;
                }
            }
        }
    }

    private static void ValidateGcode(
        string? gcode,
        IReadOnlyList<SettingField> parameters,
        Dictionary<string, List<UserPrinterActionChoice>> choiceValues,
        Action<string, string> add)
    {
        if (string.IsNullOrWhiteSpace(gcode))
        {
            add("Gcode", "Write the G-code to send.");
            return;
        }

        if (gcode.Length > MaxGcodeLength)
        {
            add("Gcode", $"The G-code can have at most {MaxGcodeLength} characters.");
            return;
        }

        var lines = Lines(gcode).ToList();
        if (lines.Count > MaxLines)
        {
            add("Gcode", $"The G-code can have at most {MaxLines} commands.");
        }

        // A parameter whose choices stand for values is read only through them, so its free-form names never reach the printer.
        var keys = parameters.Where(p => !choiceValues.ContainsKey(p.Key)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (parameterKey, choices) in choiceValues)
        {
            foreach (var valueKey in choices.FirstOrDefault()?.Values?.Keys ?? [])
            {
                keys.Add($"{parameterKey}.{valueKey}");
            }
        }

        foreach (var line in lines)
        {
            if (line.Length > ConsoleCommandRules.MaxLength || line.Any(ConsoleCommandRules.IsLineBreakOrControl))
            {
                add("Gcode", $"Each command is one line of plain text of at most {ConsoleCommandRules.MaxLength} characters.");
                return;
            }

            // A brace that is not a placeholder of a declared parameter would reach the printer as written.
            var rest = Placeholder().Replace(line, m =>
            {
                var used = m.Groups[1].Value;
                if (choiceValues.TryGetValue(used, out var choiceValue))
                {
                    var example = choiceValue.FirstOrDefault()?.Values?.Keys.FirstOrDefault() ?? "value";
                    add("Gcode", $"Use the values of {used}'s choices, such as {{{used}.{example}}}.");
                }
                else if (!keys.Contains(used))
                {
                    add("Gcode", $"{{{used}}} is not a parameter of this action.");
                }

                return string.Empty;
            });
            if (rest.Contains('{', StringComparison.Ordinal) || rest.Contains('}', StringComparison.Ordinal))
            {
                add("Gcode", "Use braces only around a parameter key, such as {temp}.");
                return;
            }
        }
    }

    private static string Format(SettingField parameter, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ValidationException(parameter.Key, $"{parameter.Label} needs a value.");
        }

        switch (parameter.Type)
        {
            case SettingFieldType.Number:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)
                    || number < parameter.Minimum || number > parameter.Maximum || parameter.Minimum is null || parameter.Maximum is null)
                {
                    throw new ValidationException(parameter.Key, $"{parameter.Label} must be a number from {parameter.Minimum} to {parameter.Maximum}.");
                }

                return FormatNumber(number);
            case SettingFieldType.Choice:
                if (parameter.Choices?.Contains(value, StringComparer.Ordinal) != true || !SafeText().IsMatch(value))
                {
                    throw new ValidationException(parameter.Key, $"{parameter.Label} must be one of its choices.");
                }

                return value;
            case SettingFieldType.Text:
                if (CheckTextValue(parameter, value) is { } error)
                {
                    throw new ValidationException(parameter.Key, error);
                }

                return value;
            default:
                throw new ValidationException(parameter.Key, $"{parameter.Label} has a type a user's action cannot use.");
        }
    }

    // At most five decimals; a value that rounds to zero is written 0, never -0.
    private static string FormatNumber(double number)
    {
        var rounded = Math.Round(number, 5);
        return (rounded == 0 ? 0 : rounded).ToString("0.#####", CultureInfo.InvariantCulture);
    }

    private static Dictionary<string, List<UserPrinterActionChoice>> ValuesByParameter(UserPrinterAction action) =>
        (action.ChoiceValues ?? [])
            .Where(c => c?.ParameterKey is not null)
            .GroupBy(c => c.ParameterKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

    private static IEnumerable<string> Lines(string gcode) =>
        gcode.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    internal static bool HasControl(string text) => text.Any(char.IsControl);

    [GeneratedRegex(@"\{([a-z][a-z0-9_]{0,31}(?:\.[a-z][a-z0-9_]{0,31})?)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,31}$")]
    private static partial Regex Key();

    /// <summary>
    /// The problem with a value for a text parameter of a user's action, which may hold only letters, digits, <c>.</c>,
    /// <c>-</c> and <c>_</c>; null when it may be sent. The agent checks it again when it fills in the G-code.
    /// </summary>
    /// <param name="parameter">The text parameter.</param>
    /// <param name="value">The value, as it would be sent.</param>
    /// <returns>The error message for the user, or null.</returns>
    public static string? CheckTextValue(SettingField parameter, string value)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(value);
        return SafeText().IsMatch(value)
            ? null
            : $"{parameter.Label} may hold only letters, digits, '.', '-' and '_' (at most {MaxTextLength}).";
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex SafeText();

    [GeneratedRegex(@"^[^{}:,\p{C}]{1,32}$")]
    private static partial Regex ChoiceName();
}
