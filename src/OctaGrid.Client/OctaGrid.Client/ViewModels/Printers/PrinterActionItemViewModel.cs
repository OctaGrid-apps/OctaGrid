using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// One of a printer's actions as a button or a toggle. It runs through its <see cref="PrinterActionsViewModel" />, which
/// asks for confirmation and reports what went wrong; outside the action's printer states it stays in place, disabled,
/// and says when it can run.
/// </summary>
public partial class PrinterActionItemViewModel : ViewModelBase
{
    private readonly Func<PrinterActionItemViewModel, bool?, Task> _run;

    public PrinterActionItemViewModel(PrinterActionDescriptor action, Func<PrinterActionItemViewModel, bool?, Task> run)
    {
        Action = action;
        _run = run;
        IsOn = action.IsOn;
    }

    public PrinterActionDescriptor Action { get; }

    /// <summary>The card the action is listed on, whose commands its context menu calls.</summary>
    public PrinterActionsViewModel? Owner { get; init; }

    public string Name => Action.Name;

    public string? Description => Action.Description;

    /// <summary>The icon's Iconify key.</summary>
    public string Icon => PrinterActionIconKeys.For(Action.Icon);

    /// <summary>The action's colour as <c>#RRGGBB</c>, which its icon, name and border are drawn in; null for the theme's.</summary>
    public string? Color => PrinterActionRules.IsColor(Action.Color) ? $"#{Action.Color}" : null;

    public bool HasColor => Color is not null;

    public bool IsToggle => Action.Kind == PrinterActionKind.Toggle;

    public bool IsButton => !IsToggle;

    /// <summary>The connector could not tell when it may run and no user has said yet, so it does not run.</summary>
    public bool NeedsSetup => Action.AvailableStates.Count == 0;

    /// <summary>Users set its danger or states for code that has changed since, so that setup no longer applies.</summary>
    public bool IsSetupOutdated { get; init; }

    /// <summary>The printer's own action, which a user wrote.</summary>
    public bool IsUserDefined => Action.Source == PrinterActionSource.UserDefined;

    /// <summary>Whether this user may change or delete it here (Expert mode, and the permission to send commands).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenu), nameof(HasMenuSeparator))]
    public partial bool CanEdit { get; set; }

    /// <summary>
    /// Whether this user may change how the printer's connector offers it: its look, danger and states (Expert mode, and
    /// the permission to send commands). A user's own action is changed with <see cref="CanEdit"/> instead.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenu), nameof(HasMenuSeparator))]
    public partial bool CanCustomize { get; set; }

    /// <summary>Users changed how the printer's connector offers it.</summary>
    [ObservableProperty]
    public partial bool IsCustomized { get; set; }

    /// <summary>Whether this user may hide it from everyone, show it again, pin it, or move it (the permission to manage the printer).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenu), nameof(CanHide), nameof(CanUnhide), nameof(CanPin), nameof(CanUnpin), nameof(HasMenuSeparator))]
    public partial bool CanChangeVisibility { get; set; }

    /// <summary>
    /// The card is in edit mode, where its actions are arranged: listed with hidden ones, dragged by a handle, and not run.
    /// Set by the card.
    /// </summary>
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    /// <summary>Hidden on this printer for everyone; listed only in edit mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanHide), nameof(CanUnhide), nameof(CanPin))]
    public partial bool IsHidden { get; set; }

    /// <summary>Pinned on this printer for everyone: listed first on its page, and on its dashboard card.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPin), nameof(CanUnpin))]
    public partial bool IsPinned { get; set; }

    public bool CanHide => CanChangeVisibility && !IsHidden;

    public bool CanUnhide => CanChangeVisibility && IsHidden;

    public bool CanPin => CanChangeVisibility && !IsPinned && !IsHidden;

    public bool CanUnpin => CanChangeVisibility && IsPinned;

    /// <summary>Whether its context menu has anything for this user.</summary>
    public bool HasMenu => CanEdit || CanCustomize || CanChangeVisibility;

    /// <summary>The menu has both what changes the action and what changes where it is shown, which a line separates.</summary>
    public bool HasMenuSeparator => (CanEdit || CanCustomize) && CanChangeVisibility;

    /// <summary>For a toggle: whether it is on, as the printer last reported; null when not known.</summary>
    [ObservableProperty]
    public partial bool? IsOn { get; set; }

    /// <summary>Whether the printer is in one of the action's states, so it may run now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip), nameof(IconToolTip))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(ToggleCommand))]
    public partial bool IsAvailable { get; set; }

    /// <summary>Why the action cannot run now; null while it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip), nameof(IconToolTip))]
    public partial string? UnavailableReason { get; set; }

    /// <summary>While the action is being confirmed or sent; it cannot be started twice.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(ToggleCommand))]
    public partial bool IsRunning { get; set; }

    /// <summary>For a moment after the action was sent, so that a double press does not send it twice.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(ToggleCommand))]
    public partial bool IsPaused { get; set; }

    /// <summary>What the action does and, while it cannot run, why not.</summary>
    public string ToolTip =>
        string.Join(Environment.NewLine, new[] { Description, UnavailableReason }.Where(t => !string.IsNullOrWhiteSpace(t)).DefaultIfEmpty(Name));

    /// <summary>For a button that shows only the icon: the action's name and, while it cannot run, why not.</summary>
    public string IconToolTip => string.IsNullOrWhiteSpace(UnavailableReason) ? Name : $"{Name}{Environment.NewLine}{UnavailableReason}";

    private bool CanRun => IsAvailable && !IsRunning && !IsPaused;

    // In edit mode a click (or a key) arranges rather than runs; the button stays enabled so it does not look unavailable.
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task Run() => IsEditing ? Task.CompletedTask : _run(this, null);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task Toggle()
    {
        try
        {
            if (!IsEditing)
            {
                await _run(this, IsOn != true);
            }
        }
        finally
        {
            // The toggle flipped itself when clicked; show again what the printer reports, which the run updated if it went through.
            OnPropertyChanged(nameof(IsOn));
        }
    }
}
