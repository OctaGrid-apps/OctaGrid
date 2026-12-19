using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Writes or changes an action of a printer's own: its name, colour, G-code, parameters, danger and states. It saves through the
/// backend, which checks it with <see cref="UserPrinterActionRules"/>, and shows what the backend refused. The result is
/// the saved action, or null when the user cancels.
/// </summary>
public partial class UserActionEditorViewModel : ViewModelBase, IDialogParticipant<UserPrinterAction?>, IDismissibleDialog
{
    private readonly IPrinterCommandsClient _commands;
    private readonly Guid _id;
    private readonly ILogger _logger;
    private readonly Guid _printerId;
    private readonly bool _shared;
    private readonly IReadOnlyList<object?> _initial;

    public UserActionEditorViewModel(
        Guid printerId,
        IPrinterCommandsClient commands,
        UserPrinterAction? action = null,
        ILogger? logger = null,
        bool shared = false)
    {
        _printerId = printerId;
        _shared = shared;
        _commands = commands;
        _logger = logger ?? NullLogger.Instance;
        _id = action?.Id ?? Guid.Empty;
        Name = action?.Name ?? string.Empty;
        Description = action?.Description ?? string.Empty;
        Icon = action?.Icon ?? string.Empty;
        Gcode = action?.Gcode ?? string.Empty;
        SelectedDanger = ActionDangerChoice.Levels.First(c => c.Danger == (action?.Danger ?? PrinterActionDanger.High));
        Color = new ActionColorPickerViewModel(action?.Color, "No colour");
        States = new ActionStatesViewModel(action?.AvailableStates ?? ActionStateGroup.Ready.States);
        foreach (var parameter in action?.Parameters ?? [])
        {
            var values = action!.ChoiceValues.Where(c => c.ParameterKey == parameter.Key).ToList();
            Parameters.Add(UserActionParameterViewModel.From(parameter, values, Parameters.Remove));
        }

        _initial = Entered();
    }

    public bool IsNew => _id == Guid.Empty;

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Description { get; set; }

    /// <summary>A Fluent icon name, such as <c>fire</c>; empty for the generic icon.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IconPreview))]
    public partial string Icon { get; set; }

    /// <summary>The icon the action gets, as an Iconify key.</summary>
    public string IconPreview => PrinterActionIconKeys.For(string.IsNullOrWhiteSpace(Icon) ? null : Icon.Trim());

    [ObservableProperty]
    public partial string Gcode { get; set; }

    public ActionColorPickerViewModel Color { get; }

    public static IReadOnlyList<ActionDangerChoice> DangerChoices => ActionDangerChoice.Levels;

    /// <summary>How dangerous the action is, which decides who may run it and whether it asks first; any level may be chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DangerHelp))]
    public partial ActionDangerChoice SelectedDanger { get; set; }

    /// <summary>What the chosen level does, under the picker.</summary>
    public string DangerHelp => ActionDangerChoice.Explain(SelectedDanger?.Danger ?? PrinterActionDanger.High, _shared);

    public ActionStatesViewModel States { get; }

    public ObservableCollection<UserActionParameterViewModel> Parameters { get; } = [];

    /// <summary>What the backend refused, one line per problem; empty while there is nothing to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrors))]
    public partial IReadOnlyList<string> Errors { get; private set; } = [];

    public bool HasErrors => Errors.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    [RelayCommand]
    private void AddParameter()
    {
        if (Parameters.Count < UserPrinterActionRules.MaxParameters)
        {
            Parameters.Add(new UserActionParameterViewModel(Parameters.Remove) { Key = $"value{Parameters.Count + 1}" });
        }
    }

    /// <summary>The action as written now.</summary>
    internal UserPrinterAction ToAction() =>
        new(_id, Name, Gcode, SelectedDanger?.Danger ?? PrinterActionDanger.High, States.Selected)
        {
            Color = Color.Hex,
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
            Icon = string.IsNullOrWhiteSpace(Icon) ? null : Icon.Trim(),
            Parameters = Parameters.Select(p => p.ToField()).ToList(),
            ChoiceValues = Parameters.SelectMany(p => p.ToChoiceValues()).ToList(),
        };

    // The form as typed, so a value that cannot be read yet also counts as a change.
    private IReadOnlyList<object?> Entered() =>
    [
        Name, Description, Icon, Gcode, SelectedDanger?.Danger, Color.Hex, .. States.Selected.Cast<object?>(),
        .. Parameters.SelectMany(p => new object?[]
        {
            p.Key, p.Label, p.Type, p.Minimum, p.Maximum, p.Choices, p.ChoicesHaveValues, p.NamedChoices, p.DefaultValue,
        }),
    ];

    private bool CanSave => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save(CancellationToken cancellationToken)
    {
        var unreadable = Parameters.SelectMany(p => p.ChoiceValueErrors()).ToList();
        if (unreadable.Count > 0)
        {
            Errors = unreadable;
            return;
        }

        var action = ToAction();

        // Checked here first, so most mistakes show without a round trip; the backend checks again.
        var failures = UserPrinterActionRules.Validate(action);
        if (failures.Count > 0)
        {
            Errors = failures.SelectMany(f => f.Value).ToList();
            return;
        }

        IsSaving = true;
        try
        {
            var saved = await _commands.SaveUserPrinterActionAsync(_printerId, action, cancellationToken);
            Errors = [];
            this.ReturnResultFromOverlayDialog<UserPrinterAction?>(saved);
        }
        catch (ValidationException ex)
        {
            Errors = ex.Failures.SelectMany(f => f.Value).ToList();
        }
        catch (AppException ex)
        {
            Errors = [ex.Message];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to save an action of printer {PrinterId}", _printerId);
            Errors = ["The action could not be saved. Try again."];
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog<UserPrinterAction?>(null);

    bool IDismissibleDialog.CanDismiss => !IsSaving;

    bool IDismissibleDialog.HasUnsavedChanges => !Entered().SequenceEqual(_initial);

    void IDismissibleDialog.Dismiss() => Cancel();
}

/// <summary>One exact printer state the action may run in.</summary>
public sealed partial class UserActionStateChoice : ObservableObject
{
    public UserActionStateChoice(UniversalPrinterState state, bool isChecked)
    {
        State = state;
        IsChecked = isChecked;
    }

    public UniversalPrinterState State { get; }

    public string Label => State.ToString();

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>One parameter of an action being written: a number with limits, a choice, or short text.</summary>
public partial class UserActionParameterViewModel : ObservableObject
{
    private readonly Func<UserActionParameterViewModel, bool> _remove;

    public UserActionParameterViewModel(Func<UserActionParameterViewModel, bool> remove) => _remove = remove;

    public static IReadOnlyList<SettingFieldType> Types { get; } = [SettingFieldType.Number, SettingFieldType.Choice, SettingFieldType.Text];

    /// <summary>The name used in the G-code, as <c>{key}</c>.</summary>
    [ObservableProperty]
    public partial string Key { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Label { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNumber), nameof(IsChoice), nameof(HasPlainChoices), nameof(HasNamedChoices))]
    public partial SettingFieldType Type { get; set; } = SettingFieldType.Number;

    public bool IsNumber => Type == SettingFieldType.Number;

    public bool IsChoice => Type == SettingFieldType.Choice;

    [ObservableProperty]
    public partial string Minimum { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Maximum { get; set; } = string.Empty;

    /// <summary>The choices, separated by commas.</summary>
    [ObservableProperty]
    public partial string Choices { get; set; } = string.Empty;

    /// <summary>Whether each choice stands for numbers, such as a material for its temperatures, instead of being sent as written.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlainChoices), nameof(HasNamedChoices))]
    public partial bool ChoicesHaveValues { get; set; }

    public bool HasPlainChoices => IsChoice && !ChoicesHaveValues;

    public bool HasNamedChoices => IsChoice && ChoicesHaveValues;

    /// <summary>One choice per line with the numbers it stands for: <c>PLA: nozzle=200, bed=60</c>.</summary>
    [ObservableProperty]
    public partial string NamedChoices { get; set; } = string.Empty;

    /// <summary>How the G-code reads a value of the chosen choice, for the hint under the list.</summary>
    public string NamedChoicesHint =>
        $"One choice per line, such as \"PLA: nozzle=200, bed=60\". Use the values in the G-code as {{{Key.Trim()}.nozzle}}.";

    partial void OnKeyChanged(string value) => OnPropertyChanged(nameof(NamedChoicesHint));

    [ObservableProperty]
    public partial string DefaultValue { get; set; } = string.Empty;

    [RelayCommand]
    private void Remove() => _remove(this);

    internal static UserActionParameterViewModel From(
        SettingField field,
        IReadOnlyList<UserPrinterActionChoice> choiceValues,
        Func<UserActionParameterViewModel, bool> remove) =>
        new(remove)
        {
            Key = field.Key,
            Label = field.Label,
            Type = field.Type,
            Minimum = field.Minimum?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Maximum = field.Maximum?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Choices = choiceValues.Count > 0 ? string.Empty : string.Join(", ", field.Choices ?? []),
            ChoicesHaveValues = choiceValues.Count > 0,
            NamedChoices = string.Join(Environment.NewLine, (field.Choices ?? []).Select(name =>
                choiceValues.FirstOrDefault(c => c.Name == name) is { } c
                    ? $"{name}: {string.Join(", ", c.Values.Select(v => $"{v.Key}={v.Value.ToString(CultureInfo.InvariantCulture)}"))}"
                    : name)),
            DefaultValue = field.DefaultValue ?? string.Empty,
        };

    /// <summary>The numbers each choice stands for, as written in <see cref="NamedChoices" />; empty for other parameters.</summary>
    internal IReadOnlyList<UserPrinterActionChoice> ToChoiceValues() =>
        HasNamedChoices
            ? ParseNamedChoices().Select(c => new UserPrinterActionChoice(Key.Trim(), c.Name, c.Values)).ToList()
            : [];

    /// <summary>The lines of <see cref="NamedChoices" /> that cannot be read; the rules check the rest.</summary>
    internal IReadOnlyList<string> ChoiceValueErrors() =>
        HasNamedChoices
            ? ParseNamedChoices().Where(c => c.Error is not null).Select(c => c.Error!).ToList()
            : [];

    private IEnumerable<(string Name, Dictionary<string, double> Values, string? Error)> ParseNamedChoices()
    {
        foreach (var line in NamedChoices.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var name = (colon < 0 ? line : line[..colon]).Trim();
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            string? error = colon < 0 ? $"Give {name} its values after a colon, such as \"{name}: nozzle=200\"." : null;
            foreach (var pair in colon < 0 ? [] : line[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=', StringComparison.Ordinal);
                if (equals < 0 || !double.TryParse(pair[(equals + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    error ??= $"Write each value of {name} as a name and a number, such as \"bed=60\".";
                    continue;
                }

                values[pair[..equals].Trim()] = number;
            }

            yield return (name, values, error);
        }
    }

    // A parameter with a default may be left empty when the action runs; one without must be filled in.
    internal SettingField ToField() =>
        new(Key.Trim(), string.IsNullOrWhiteSpace(Label) ? Key.Trim() : Label.Trim(), Type,
            Required: string.IsNullOrWhiteSpace(DefaultValue),
            DefaultValue: string.IsNullOrWhiteSpace(DefaultValue) ? null : DefaultValue.Trim(),
            Choices: HasNamedChoices
                ? ParseNamedChoices().Select(c => c.Name).ToList()
                : IsChoice ? Choices.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : null)
        {
            Minimum = IsNumber ? Number(Minimum) : null,
            Maximum = IsNumber ? Number(Maximum) : null,
        };

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
