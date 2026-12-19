using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Asks for the values of an action's parameters before it runs, and confirms the run in the same step. The values are
/// checked with <see cref="PrinterActionRules"/>, as the agent checks them; the result is null when the user cancels.
/// </summary>
public partial class PrinterActionRunViewModel : ViewModelBase, IDialogParticipant<IReadOnlyDictionary<string, string>?>, IDismissibleDialog
{
    public PrinterActionRunViewModel(PrinterActionDescriptor action, string? warning, bool isDangerous = false)
    {
        Action = action;
        Warning = warning;
        IsDangerous = isDangerous && warning is not null;
        Fields = action.Parameters.Select(p => new SettingFieldViewModel(p, p.DefaultValue ?? string.Empty)).ToList();
    }

    public PrinterActionDescriptor Action { get; }

    public string? Description => Action.Description;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Action.Description);

    /// <summary>What running it can do, for an action that has to be confirmed; null for one that does not.</summary>
    public string? Warning { get; }

    public bool HasWarning => Warning is not null;

    /// <summary>The action is marked dangerous: its warning is shown as one, and Run is marked dangerous.</summary>
    public bool IsDangerous { get; }

    public bool HasPlainWarning => HasWarning && !IsDangerous;

    public IReadOnlyList<SettingFieldViewModel> Fields { get; }

    /// <summary>The values to send, by parameter key; an empty one is left out so the parameter's default applies.</summary>
    internal IReadOnlyDictionary<string, string> Values() =>
        Fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToDictionary(f => f.Key, f => f.Value.Trim(), StringComparer.Ordinal);

    /// <summary>Checks every field and shows each problem next to its field.</summary>
    /// <returns>True when the action can run with these values.</returns>
    internal bool Validate()
    {
        var valid = Fields.All(f => f.Validate());
        if (!valid)
        {
            return false;
        }

        var values = Values();
        var errors = new Dictionary<string, string>(
            PrinterActionRules.Validate(Action, new PrinterActionRun(Action.Id, values)), StringComparer.Ordinal);

        // The agent sends a user's action as G-code, so its text values are narrower than other actions'.
        if (Action.Source == PrinterActionSource.UserDefined)
        {
            foreach (var parameter in Action.Parameters.Where(p => p.Type == SettingFieldType.Text && !errors.ContainsKey(p.Key)))
            {
                if (values.TryGetValue(parameter.Key, out var value) && UserPrinterActionRules.CheckTextValue(parameter, value) is { } textError)
                {
                    errors[parameter.Key] = textError;
                }
            }
        }

        foreach (var field in Fields)
        {
            field.Error = errors.TryGetValue(field.Key, out var error) ? error : null;
        }

        return errors.Count == 0;
    }

    [RelayCommand]
    private void Run()
    {
        if (Validate())
        {
            this.ReturnResultFromOverlayDialog<IReadOnlyDictionary<string, string>?>(Values());
        }
    }

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog<IReadOnlyDictionary<string, string>?>(null);

    void IDismissibleDialog.Dismiss() => Cancel();
}
