using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// When an action may run, picked as groups of printer states (ready, printing, paused, after an error) or, for a set the
/// groups cannot express, as the exact states. Either way the result is the exact states, so a set that matches no whole
/// groups, such as one a connector declared, is shown as it is and never widened.
/// </summary>
public sealed partial class ActionStatesViewModel : ObservableObject
{
    // In the order a print goes through them. Offline and Connecting are left out: without a session nothing can run.
    private static readonly UniversalPrinterState[] PrintOrder =
    [
        UniversalPrinterState.Idle, UniversalPrinterState.Preparing, UniversalPrinterState.Printing, UniversalPrinterState.Paused,
        UniversalPrinterState.Completed, UniversalPrinterState.Cancelled, UniversalPrinterState.Failed, UniversalPrinterState.Error,
    ];

    // Until the starting view is set, switching views must not carry the choice over: both views were filled from it.
    private readonly bool _ready;

    public ActionStatesViewModel(IReadOnlyCollection<UniversalPrinterState> states)
    {
        // Offline or Connecting, which a connector may have declared, are dropped: no action can run in them.
        var chosen = states.Where(PrintOrder.Contains).ToHashSet();
        Groups = ActionStateGroup.All.Select(g => new ActionStateGroupChoice(g, g.States.All(chosen.Contains))).ToList();

        Exact = PrintOrder.Select(s => new UserActionStateChoice(s, chosen.Contains(s)))
            .ToList();
        ShowsExact = !chosen.SetEquals(StatesOf(Groups));
        _ready = true;

        foreach (var choice in Groups.Cast<INotifyPropertyChanged>().Concat(Exact))
        {
            choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Summary));
        }
    }

    public IReadOnlyList<ActionStateGroupChoice> Groups { get; }

    public IReadOnlyList<UserActionStateChoice> Exact { get; }

    /// <summary>Whether the exact states are shown instead of the groups.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGroups), nameof(SwitchText), nameof(Summary))]
    public partial bool ShowsExact { get; set; }

    public bool ShowsGroups => !ShowsExact;

    public string SwitchText => ShowsExact ? "Use groups" : "Choose exact states";

    /// <summary>The states the action may run in.</summary>
    public IReadOnlyList<UniversalPrinterState> Selected =>
        ShowsExact ? Exact.Where(c => c.IsChecked).Select(c => c.State).ToList() : StatesOf(Groups);

    /// <summary>The choice in words, under the picker.</summary>
    public string Summary
    {
        get
        {
            var words = ShowsExact
                ? Exact.Where(c => c.IsChecked).Select(c => c.Label).ToList()
                : Groups.Where(g => g.IsChecked).Select(g => g.Group.Phrase).ToList();
            return words.Count == 0
                ? "Choose at least one: the action never runs otherwise."
                : $"Runs when the printer is {JoinWithOr(words)}.";
        }
    }

    [RelayCommand]
    private void SwitchView() => ShowsExact = !ShowsExact;

    partial void OnShowsExactChanged(bool value)
    {
        if (!_ready)
        {
            return;
        }

        if (value)
        {
            var states = StatesOf(Groups);
            foreach (var choice in Exact)
            {
                choice.IsChecked = states.Contains(choice.State);
            }
        }
        else
        {
            // Back to groups, a group counts only when all its states were chosen: the summary shows what that leaves.
            var states = Exact.Where(c => c.IsChecked).Select(c => c.State).ToHashSet();
            foreach (var group in Groups)
            {
                group.IsChecked = group.Group.States.All(states.Contains);
            }
        }
    }

    private static List<UniversalPrinterState> StatesOf(IEnumerable<ActionStateGroupChoice> groups)
    {
        var chosen = groups.Where(g => g.IsChecked).SelectMany(g => g.Group.States).ToHashSet();
        return PrintOrder.Where(chosen.Contains).ToList();
    }

    private static string JoinWithOr(IReadOnlyList<string> words) =>
        words.Count == 1 ? words[0] : $"{string.Join(", ", words.Take(words.Count - 1))} or {words[^1]}";
}

/// <summary>Printer states that read as one situation to a user.</summary>
/// <param name="Label">The chip's text.</param>
/// <param name="Phrase">How the summary says it: "Runs when the printer is {Phrase}."</param>
/// <param name="States">The states it stands for.</param>
public sealed record ActionStateGroup(string Label, string Phrase, IReadOnlyList<UniversalPrinterState> States)
{
    /// <summary>Free for a new job: a finished, cancelled or failed print usually leaves the printer so.</summary>
    public static readonly ActionStateGroup Ready = new(
        "Ready", "ready", [UniversalPrinterState.Idle, UniversalPrinterState.Completed, UniversalPrinterState.Cancelled, UniversalPrinterState.Failed]);

    public static readonly ActionStateGroup Printing = new("Printing", "printing", [UniversalPrinterState.Preparing, UniversalPrinterState.Printing]);

    public static readonly ActionStateGroup Paused = new("Paused", "paused", [UniversalPrinterState.Paused]);

    // Apart from Ready: a printer in error may have a fault that makes moving it unsafe.
    public static readonly ActionStateGroup AfterError = new("After an error", "in an error", [UniversalPrinterState.Error]);

    public static IReadOnlyList<ActionStateGroup> All { get; } = [Ready, Printing, Paused, AfterError];
}

/// <summary>One group chip.</summary>
public sealed partial class ActionStateGroupChoice : ObservableObject
{
    public ActionStateGroupChoice(ActionStateGroup group, bool isChecked)
    {
        Group = group;
        IsChecked = isChecked;
    }

    public ActionStateGroup Group { get; }

    public string Label => Group.Label;

    public string Tooltip => string.Join(", ", Group.States);

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}
