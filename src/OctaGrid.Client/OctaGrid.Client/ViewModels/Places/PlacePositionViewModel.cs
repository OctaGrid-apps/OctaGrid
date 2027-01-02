using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OctaGrid.Client.ViewModels;

/// <summary>A position in a place, with a printer or empty; or, without a row, a printer that is in no place.</summary>
public partial class PlacePositionViewModel : ViewModelBase
{
    private readonly string _spokenAddress;

    /// <summary>A position in a row.</summary>
    public PlacePositionViewModel(PlacesViewModel owner, Guid placeId, Guid rowId, int position, string address, string spokenAddress)
    {
        Owner = owner;
        PlaceId = placeId;
        RowId = rowId;
        Position = position;
        Address = address;
        _spokenAddress = spokenAddress;
    }

    /// <summary>A printer that is in no place.</summary>
    public PlacePositionViewModel(PlacesViewModel owner, PrinterTileViewModel tile)
    {
        Owner = owner;
        _spokenAddress = "Not placed";
        Tile = tile;
    }

    public PlacesViewModel Owner { get; }

    public Guid PlaceId { get; }

    /// <summary>Null for a printer that is in no place.</summary>
    public Guid? RowId { get; }

    public int Position { get; }

    /// <summary>Where it is, as short as a label on a shelf: "Rack A 3-2". Null for a printer that is in no place.</summary>
    public string? Address { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(AccessibleName), nameof(EmptyText))]
    [NotifyCanExecuteChangedFor(nameof(ActivateCommand))]
    public partial PrinterTileViewModel? Tile { get; set; }

    public bool IsEmpty => Tile is null;

    /// <summary>Its printer is the one being moved.</summary>
    [ObservableProperty]
    public partial bool IsPicked { get; set; }

    /// <summary>It is empty, and the printer that is clicked next goes here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName), nameof(EmptyText))]
    public partial bool IsNext { get; set; }

    /// <summary>What an empty position shows.</summary>
    public string EmptyText => IsNext ? $"{Position} · next" : $"{Position} · empty";

    /// <summary>The card of its printer is open beside it.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>What a screen reader says before the printer's own description.</summary>
    public string AccessibleName => this switch
    {
        { IsEmpty: false } => _spokenAddress,
        { IsNext: true } => $"{_spokenAddress}, empty, filled next",
        _ => $"{_spokenAddress}, empty",
    };

    /// <summary>What a click does changed, or whether it does anything.</summary>
    internal void Refresh() => ActivateCommand.NotifyCanExecuteChanged();

    private bool CanActivate() => Owner.IsArranging || Tile is { IsDisabled: false };

    /// <summary>
    /// Opens the printer. While arranging picks it, or puts it in the next position; or puts the picked one here, or makes
    /// this the next position.
    /// </summary>
    // Not disabled while it runs, or the tile would lose the keyboard focus with every move; the owner ignores a click
    // during a move.
    [RelayCommand(CanExecute = nameof(CanActivate), AllowConcurrentExecutions = true)]
    private Task Activate() => Owner.ActivateAsync(this);
}
