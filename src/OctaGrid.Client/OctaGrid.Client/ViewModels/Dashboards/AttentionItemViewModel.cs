using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>A printer in the dashboard's "Needs attention" strip.</summary>
public partial class AttentionItemViewModel : ViewModelBase
{
    private (int Rank, string Name) _shownAs;

    public AttentionItemViewModel(PrinterDashboardCardViewModel card)
    {
        Card = card;
    }

    public PrinterDashboardCardViewModel Card { get; }

    public PrinterStatusWidget Item => Card.Item;

    /// <summary>Where to walk to and what is wrong there, as far as either is known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    public partial string Details { get; private set; } = string.Empty;

    /// <summary>What a screen reader says for the printer.</summary>
    public string Description =>
        string.Join(", ", new[] { Item.Name, Item.DisplayState.ToString(), Details }.Where(part => part.Length > 0));

    /// <summary>The most serious first: a faulted printer, a lost job, a new error, then a job that only waits.</summary>
    internal int Rank => RankOf(Item);

    internal static int RankOf(PrinterStatusWidget printer) => printer switch
    {
        { State: UniversalPrinterState.Error } => 0,
        { State: UniversalPrinterState.Failed } => 1,
        { HasUnseenError: true } => 2,
        _ => 3,
    };

    /// <returns>True when what the item is sorted by changed since the last call.</returns>
    internal bool Show(string? address)
    {
        Details = string.Join(" · ", new[] { address, Item.Problem }.Where(part => !string.IsNullOrEmpty(part)));
        // The name and the state it also says can change without the details.
        OnPropertyChanged(nameof(Description));

        var before = _shownAs;
        _shownAs = (Rank, Item.Name);
        return before != _shownAs;
    }
}
