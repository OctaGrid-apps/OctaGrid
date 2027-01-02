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
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(AccessibleName))]
    [NotifyCanExecuteChangedFor(nameof(ActivateCommand))]
    public partial PrinterTileViewModel? Tile { get; set; }

    public bool IsEmpty => Tile is null;

    /// <summary>Its printer is the one being moved.</summary>
    [ObservableProperty]
    public partial bool IsPicked { get; set; }

    /// <summary>The card of its printer is open beside it.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>What a screen reader says before the printer's own description.</summary>
    public string AccessibleName => IsEmpty ? $"{_spokenAddress}, empty" : _spokenAddress;

    /// <summary>What a click does changed, or whether it does anything.</summary>
    internal void Refresh() => ActivateCommand.NotifyCanExecuteChanged();

    private bool CanActivate() => Owner.IsArranging || Tile is { IsDisabled: false };

    /// <summary>Opens the printer, or while arranging picks it, or puts the picked one here.</summary>
    // Not disabled while it runs, or the tile would lose the keyboard focus with every move; the owner ignores a click
    // during a move.
    [RelayCommand(CanExecute = nameof(CanActivate), AllowConcurrentExecutions = true)]
    private Task Activate() => Owner.ActivateAsync(this);
}
