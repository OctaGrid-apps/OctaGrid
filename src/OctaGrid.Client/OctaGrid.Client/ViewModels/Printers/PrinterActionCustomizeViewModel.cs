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
/// Changes one of a printer's actions that its connector offers: its name, description, icon, colour, danger and states.
/// An empty field keeps what the printer says. It saves through the backend, which checks the change with
/// <see cref="PrinterActionOverrideRules"/>, and shows what the backend refused. The result is the saved change (an empty
/// one after a reset), or null when the user cancels.
/// </summary>
public partial class PrinterActionCustomizeViewModel : ViewModelBase, IDialogParticipant<PrinterActionOverride?>, IDismissibleDialog
{
    private readonly PrinterActionDescriptor _action;
    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger _logger;
    private readonly Guid _printerId;
    private readonly bool _shared;
    private readonly IReadOnlyList<object?> _initial;

    public PrinterActionCustomizeViewModel(
        Guid printerId,
        IPrinterCommandsClient commands,
        PrinterActionDescriptor action,
        PrinterActionOverride? saved = null,
        ILogger? logger = null,
        bool shared = false)
    {
        _printerId = printerId;
        _shared = shared;
        _commands = commands;
        _action = action;
        _logger = logger ?? NullLogger.Instance;
        CanReset = saved is not null;
        // A setup made for code that has changed since is not offered again: its danger and states no longer apply.
        var safety = saved is not null && !PrinterActionOverrideRules.IsOutdated(action, saved) ? saved : null;
        Name = saved?.Name ?? string.Empty;
        Description = saved?.Description ?? string.Empty;
        Icon = saved?.Icon ?? string.Empty;

        // While a value is not changed, the field shows the printer's own as its placeholder.
        NamePlaceholder = saved?.Name is null ? action.Name : "The printer's name";
        DescriptionPlaceholder = saved?.Description is null ? action.Description ?? "No description" : "The printer's description";
        IconPlaceholder = saved?.Icon is null && action.Icon is { } icon ? icon : "For example, fire";
        Color = new ActionColorPickerViewModel(saved?.Color, "The printer's colour");
        DangerChoices = [new ActionDangerChoice(null, safety?.Danger is null ? $"As the printer says ({ActionDangerChoice.NameOf(action.Danger)})" : "As the printer says"), .. ActionDangerChoice.Levels];
        SelectedDanger = DangerChoices.First(c => c.Danger == safety?.Danger);
        // The printer could not tell when it may run, so there is nothing to keep: the user has to choose.
        CanKeepStates = action.AvailableStates.Count > 0;
        KeepStates = CanKeepStates && safety?.AvailableStates is null;
        States = new ActionStatesViewModel(safety?.AvailableStates ?? action.AvailableStates);
        _initial = Entered();
    }

    public string ActionId => _action.Id;

    /// <summary>The action has a saved change, which a reset forgets.</summary>
    public bool CanReset { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    public string NamePlaceholder { get; }

    [ObservableProperty]
    public partial string Description { get; set; }

    public string DescriptionPlaceholder { get; }

    /// <summary>A Fluent icon name, such as <c>fire</c>; empty keeps the printer's icon.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IconPreview))]
    public partial string Icon { get; set; }

    public string IconPlaceholder { get; }

    /// <summary>The icon the action gets, as an Iconify key.</summary>
    public string IconPreview => PrinterActionIconKeys.For(string.IsNullOrWhiteSpace(Icon) ? _action.Icon : Icon.Trim());

    public ActionColorPickerViewModel Color { get; }

    public IReadOnlyList<ActionDangerChoice> DangerChoices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DangerHelp))]
    public partial ActionDangerChoice SelectedDanger { get; set; }

    /// <summary>What the chosen level does, under the picker.</summary>
    public string DangerHelp => ActionDangerChoice.Explain(SelectedDanger?.Danger ?? _action.Danger, _shared);

    /// <summary>Whether the action keeps the printer's states; otherwise it may run in those <see cref="States"/> picks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoosesStates))]
    public partial bool KeepStates { get; set; }

    public bool ChoosesStates => !KeepStates;

    /// <summary>Whether the printer says when the action may run, so the dialog can leave that to it.</summary>
    public bool CanKeepStates { get; }

    public ActionStatesViewModel States { get; }

    /// <summary>What the backend refused, one line per problem; empty while there is nothing to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrors))]
    public partial IReadOnlyList<string> Errors { get; private set; } = [];

    public bool HasErrors => Errors.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(ResetCommand))]
    public partial bool IsSaving { get; private set; }

    /// <summary>The change as written now.</summary>
    internal PrinterActionOverride ToOverride() =>
        new(_action.Id)
        {
            Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            Icon = string.IsNullOrWhiteSpace(Icon) ? null : Icon.Trim(),
            Color = Color.Hex,
            Danger = SelectedDanger?.Danger,
            AvailableStates = KeepStates ? null : States.Selected,
            Revision = _action.Revision,
        };

    private IReadOnlyList<object?> Entered() =>
        [Name, Description, Icon, Color.Hex, SelectedDanger?.Danger, KeepStates, .. States.Selected.Cast<object?>()];

    private bool CanSave => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save(CancellationToken cancellationToken)
    {
        var change = ToOverride();

        // Checked here first, so most mistakes show without a round trip; the backend checks again.
        var failures = PrinterActionOverrideRules.Validate(change);
        if (failures.Count > 0)
        {
            Errors = failures.SelectMany(f => f.Value).ToList();
            return;
        }

        await CallAsync(() => _commands.SavePrinterActionOverrideAsync(_printerId, change, cancellationToken), change, "saved");
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task Reset(CancellationToken cancellationToken) =>
        CallAsync(() => _commands.ResetPrinterActionOverrideAsync(_printerId, _action.Id, cancellationToken), new PrinterActionOverride(_action.Id), "reset");

    private async Task CallAsync(Func<Task> call, PrinterActionOverride result, string what)
    {
        IsSaving = true;
        try
        {
            await call();
            Errors = [];
            this.ReturnResultFromOverlayDialog<PrinterActionOverride?>(result);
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
            _logger.LogError(ex, "Failed to change action {ActionId} of printer {PrinterId}", _action.Id, _printerId);
            Errors = [$"The action could not be {what}. Try again."];
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog<PrinterActionOverride?>(null);

    bool IDismissibleDialog.CanDismiss => !IsSaving;

    bool IDismissibleDialog.HasUnsavedChanges => !Entered().SequenceEqual(_initial);

    void IDismissibleDialog.Dismiss() => Cancel();
}
