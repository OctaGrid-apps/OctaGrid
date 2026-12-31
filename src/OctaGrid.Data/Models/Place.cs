using OctaGrid.Data.Events;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Data.Models;

/// <summary>
/// The root of a place where printers stand (a table, a stretch of floor, a rack): its rows and which printer is in
/// which position. It says only where a printer is, never what it may do or which agent it uses. A change made through
/// these methods rotates the place's <see cref="Entity.Version"/> (see <see cref="OctaGridContext"/>), so a row cannot
/// be removed while a printer is put in it. Every method needs the rows and printers loaded.
/// </summary>
public sealed class Place : Entity
{
    private readonly List<PlaceRow> _rows = [];
    private readonly List<PlacedPrinter> _printers = [];

    // For EF.
    private Place()
    {
    }

    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string NormalizedName { get; private set; } = string.Empty;

    public PlaceKind Kind { get; private set; }

    /// <summary>The rows, in no particular order (see <see cref="PlaceRow.Order"/>).</summary>
    public IReadOnlyCollection<PlaceRow> Rows => _rows;

    /// <summary>The printers in this place. Every other position is empty.</summary>
    public IReadOnlyCollection<PlacedPrinter> Printers => _printers;

    public static string Normalize(string name) => name.ToUpperInvariant();

    /// <summary>Creates a place without printers.</summary>
    /// <exception cref="ValidationException">There is no row, or a row has no position.</exception>
    public static Place Create(Guid workspaceId, string name, PlaceKind kind, IReadOnlyList<int> rowPositions)
    {
        EnsureRows(rowPositions);
        var place = new Place { Id = Guid.CreateVersion7(), WorkspaceId = workspaceId, Kind = kind };
        place.SetName(name);
        for (var i = 0; i < rowPositions.Count; i++)
        {
            place._rows.Add(PlaceRow.Create(place.Id, i, rowPositions[i]));
        }

        place.RaiseChanged();
        return place;
    }

    /// <summary>Renames the place and gives it these rows, in this order. Rows that are not listed are removed.</summary>
    /// <exception cref="NotFoundException">A row is not one of this place's.</exception>
    /// <exception cref="ValidationException">
    /// There is no row, a row has no position or is listed twice, or a printer would lose its position.
    /// </exception>
    public void Change(string name, IReadOnlyList<PlaceRowShape> rows)
    {
        EnsureRows(rows.Select(r => r.Positions).ToList());
        var kept = rows.Where(r => r.Id is not null).Select(r => Row(r.Id!.Value)).ToList();
        if (kept.Distinct().Count() != kept.Count)
        {
            throw new ValidationException(nameof(rows), "A row can be listed only once.");
        }

        if (PrintersWithoutPositionIn(rows).Count > 0)
        {
            throw new ValidationException(nameof(rows), "Move the printers out of a position before removing it.");
        }

        SetName(name);
        _rows.RemoveAll(r => !kept.Contains(r));
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Id is { } id)
            {
                var row = Row(id);
                row.Order = i;
                row.Positions = rows[i].Positions;
            }
            else
            {
                _rows.Add(PlaceRow.Create(Id, i, rows[i].Positions));
            }
        }

        RaiseChanged();
    }

    /// <summary>The printers whose position would not exist if the place had these rows.</summary>
    public IReadOnlyList<Guid> PrintersWithoutPositionIn(IReadOnlyList<PlaceRowShape> rows) =>
        _printers
            .Where(p => !rows.Any(r => r.Id == p.RowId && p.Position <= r.Positions))
            .Select(p => p.PrinterId)
            .ToList();

    /// <summary>The printer in a position, or null when it is empty.</summary>
    public Guid? PrinterAt(Guid rowId, int position) =>
        _printers.FirstOrDefault(p => p.RowId == rowId && p.Position == position)?.PrinterId;

    /// <summary>Puts a printer that is in no place in an empty position.</summary>
    /// <exception cref="NotFoundException">The row is not one of this place's.</exception>
    /// <exception cref="ValidationException">The row has no such position, or it is taken.</exception>
    public void Put(Guid printerId, Guid rowId, int position)
    {
        if (position < 1 || position > Row(rowId).Positions)
        {
            throw new ValidationException(nameof(position), "The row has no such position.");
        }

        if (PrinterAt(rowId, position) is not null)
        {
            throw new ValidationException(nameof(position), "There is already a printer in this position.");
        }

        _printers.Add(PlacedPrinter.Create(Id, rowId, position, printerId));
        RaiseChanged();
    }

    /// <summary>Takes a printer out of this place.</summary>
    /// <returns>Where it was.</returns>
    /// <exception cref="NotFoundException">The printer is not in this place.</exception>
    public PlacedPrinter Take(Guid printerId)
    {
        var placed = _printers.FirstOrDefault(p => p.PrinterId == printerId) ?? throw new NotFoundException(nameof(PlacedPrinter), printerId);
        _printers.Remove(placed);
        RaiseChanged();
        return placed;
    }

    /// <summary>Records that the place is being removed. Its printers stay, in no place.</summary>
    public void MarkRemoved() => Raise(new PlaceRemoved(Id, WorkspaceId));

    private static void EnsureRows(IReadOnlyList<int> positions)
    {
        if (positions.Count == 0 || positions.Any(p => p < 1))
        {
            throw new ValidationException("rows", "A place needs at least one row, and a row at least one position.");
        }
    }

    private PlaceRow Row(Guid rowId) =>
        _rows.FirstOrDefault(r => r.Id == rowId) ?? throw new NotFoundException(nameof(PlaceRow), rowId);

    private void SetName(string name)
    {
        Name = name;
        NormalizedName = Normalize(name);
    }

    // A swap changes the place several times before it is saved once.
    private void RaiseChanged()
    {
        if (!DomainEvents.OfType<PlaceChanged>().Any())
        {
            Raise(new PlaceChanged(Id, WorkspaceId));
        }
    }
}
