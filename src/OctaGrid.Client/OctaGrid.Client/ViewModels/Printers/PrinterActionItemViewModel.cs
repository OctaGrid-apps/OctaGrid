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

    public bool IsToggle => Action.Kind == PrinterActionKind.Toggle;

    public bool IsButton => !IsToggle;

    /// <summary>The printer's own action, which a user wrote.</summary>
    public bool IsUserDefined => Action.Source == PrinterActionSource.UserDefined;

    /// <summary>Whether this user may change or delete it here (Expert mode, and the permission to send commands).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenu))]
    public partial bool CanEdit { get; set; }

    /// <summary>Whether this user may hide it from everyone, or show it again (the permission to manage the printer).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenu), nameof(CanHide), nameof(CanUnhide))]
    public partial bool CanChangeVisibility { get; set; }

    /// <summary>Hidden on this printer for everyone; listed only while hidden actions are shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanHide), nameof(CanUnhide))]
    public partial bool IsHidden { get; set; }

    public bool CanHide => CanChangeVisibility && !IsHidden;

    public bool CanUnhide => CanChangeVisibility && IsHidden;

    /// <summary>Whether its context menu has anything for this user.</summary>
    public bool HasMenu => CanEdit || CanChangeVisibility;

    /// <summary>For a toggle: whether it is on, as the printer last reported; null when not known.</summary>
    [ObservableProperty]
    public partial bool? IsOn { get; set; }

    /// <summary>Whether the printer is in one of the action's states, so it may run now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(ToggleCommand))]
    public partial bool IsAvailable { get; set; }

    /// <summary>Why the action cannot run now; null while it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    public partial string? UnavailableReason { get; set; }

    /// <summary>While the action is being confirmed or sent; it cannot be started twice.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(ToggleCommand))]
    public partial bool IsRunning { get; set; }

    /// <summary>What the action does and, while it cannot run, why not.</summary>
    public string ToolTip =>
        string.Join(Environment.NewLine, new[] { Description, UnavailableReason }.Where(t => !string.IsNullOrWhiteSpace(t)).DefaultIfEmpty(Name));

    private bool CanRun => IsAvailable && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task Run() => _run(this, null);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task Toggle()
    {
        try
        {
            await _run(this, IsOn != true);
        }
        finally
        {
            // The toggle flipped itself when clicked; show again what the printer reports, which the run updated if it went through.
            OnPropertyChanged(nameof(IsOn));
        }
    }
}
