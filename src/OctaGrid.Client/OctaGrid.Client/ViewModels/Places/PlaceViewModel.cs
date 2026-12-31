using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.ViewModels;

/// <summary>A table, a stretch of floor or a rack, with its rows and positions.</summary>
public partial class PlaceViewModel : ViewModelBase
{
    private readonly PlacesViewModel _owner;

    public PlaceViewModel(PlacesViewModel owner, PlaceResponse place)
    {
        _owner = owner;
        Place = place;
        Rows = BuildRows();
    }

    /// <summary>The place as it was last read.</summary>
    public PlaceResponse Place { get; private set; }

    public Guid Id => Place.Id;

    public string Name => Place.Name;

    /// <summary>A new list only when the name or the rows changed, so a moved printer does not build the place again.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlaceRowViewModel> Rows { get; private set; }

    public IEnumerable<PlacePositionViewModel> Positions => Rows.SelectMany(r => r.Positions);

    /// <summary>How many of its positions have a printer.</summary>
    public string Occupancy => $"{Place.Printers.Count} of {Place.Rows.Sum(r => r.Positions)}";

    public string EditLabel => $"Edit {Name}";

    public string DeleteLabel => $"Delete {Name}";

    /// <param name="place">The place as it is now.</param>
    /// <param name="tiles">Every printer of the workspace.</param>
    public void Show(PlaceResponse place, IReadOnlyDictionary<Guid, PrinterTileViewModel> tiles)
    {
        var rebuild = place.Name != Place.Name || !place.Rows.SequenceEqual(Place.Rows);
        Place = place;
        if (rebuild)
        {
            Rows = BuildRows();
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(EditLabel));
            OnPropertyChanged(nameof(DeleteLabel));
        }

        OnPropertyChanged(nameof(Occupancy));

        // A place read before a new printer, or after one was deleted, can name one that is not known here.
        var printers = place.Printers.ToDictionary(p => (p.RowId, p.Position), p => tiles.GetValueOrDefault(p.PrinterId));
        foreach (var position in Positions)
        {
            position.Tile = printers.GetValueOrDefault((position.RowId!.Value, position.Position));
        }
    }

    [RelayCommand]
    private Task Edit() => _owner.EditAsync(this);

    [RelayCommand]
    private Task Delete() => _owner.DeleteAsync(this);

    private List<PlaceRowViewModel> BuildRows()
    {
        var single = Place.Rows.Count == 1;
        return Place.Rows.Select((row, index) =>
        {
            var label = single ? null : $"{PlaceText.RowName(Place.Kind)} {index + 1}";
            var positions = Enumerable.Range(1, row.Positions)
                .Select(position => new PlacePositionViewModel(
                    _owner,
                    Place.Id,
                    row.Id,
                    position,
                    single ? $"{Name} {position}" : $"{Name} {index + 1}-{position}",
                    single ? $"{Name}, position {position}" : $"{Name}, {label!.ToLowerInvariant()}, position {position}"))
                .ToList();
            return new PlaceRowViewModel(row.Id, label, positions);
        }).ToList();
    }
}
