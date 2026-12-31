using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Validation;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Places;
using PlaceKind = OctaGrid.Data.Models.PlaceKind;
using WirePlaceKind = OctaGrid.Protocol.Places.PlaceKind;

namespace OctaGrid.Application.Services;

/// <summary>
/// A workspace's places and which printer is where. This only organizes what users see: nothing may use it to choose an
/// agent, a printer for a job or what a user may do.
/// </summary>
public sealed class PlacesService
{
    private static readonly CreatePlaceRequestValidator CreateValidator = new();
    private static readonly UpdatePlaceRequestValidator UpdateValidator = new();

    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly ILogger<PlacesService> _logger;

    public PlacesService(OctaGridContext context, WorkspaceAccess access, ILogger<PlacesService>? logger = null)
    {
        _context = context;
        _access = access;
        _logger = logger ?? NullLogger<PlacesService>.Instance;
    }

    public async Task<PlaceResponse> Create(Guid userId, Guid workspaceId, CreatePlaceRequest request, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);

        CreateValidator.ValidateOrThrow(request);

        var name = request.Name.Trim();
        if (await _context.Places.CountAsync(p => p.WorkspaceId == workspaceId, cancellationToken) >= PlaceLimits.MaxPlaces)
        {
            throw new ValidationException(nameof(request.Name), $"A workspace can have at most {PlaceLimits.MaxPlaces} places.");
        }

        await EnsureNameIsFree(workspaceId, name, except: null, cancellationToken);

        var place = Place.Create(workspaceId, name, ToKind(request.Kind), request.RowPositions);
        _context.Places.Add(place);
        await Save(cancellationToken);

        _logger.LogInformation("Created place {PlaceId} ('{PlaceName}', {PlaceKind}) in workspace {WorkspaceId} by user {UserId}",
            place.Id, place.Name, place.Kind, workspaceId, userId);

        return ToResponse(place);
    }

    public async Task Delete(Guid userId, Guid placeId, CancellationToken cancellationToken)
    {
        var place = await LoadToChange(userId, placeId, cancellationToken);

        place.MarkRemoved();
        _context.Places.Remove(place);
        await Save(cancellationToken);

        _logger.LogInformation("Deleted place {PlaceId} ('{PlaceName}') from workspace {WorkspaceId} by user {UserId}",
            place.Id, place.Name, place.WorkspaceId, userId);
    }

    public async Task<IReadOnlyList<PlaceResponse>> GetList(Guid userId, Guid workspaceId, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.View, cancellationToken);

        var places = await WithParts(_context.Places.AsNoTracking())
            .Where(p => p.WorkspaceId == workspaceId)
            .ToListAsync(cancellationToken);

        // Sorted in memory: databases do not put "Rack 2" before "Rack 10".
        var byName = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return places
            .OrderBy(p => p.Name, byName)
            .Select(ToResponse)
            .ToList();
    }

    /// <summary>Puts a printer in a position. A printer already there goes where the moved one was.</summary>
    public async Task PlacePrinter(Guid userId, Guid printerId, PlacePrinterRequest request, CancellationToken cancellationToken)
    {
        var workspaceId = await RequireForPrinter(userId, printerId, cancellationToken);
        var target = await WithParts(_context.Places)
            .FirstOrDefaultAsync(p => p.Id == request.PlaceId && p.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new NotFoundException(nameof(Place), request.PlaceId);

        var occupantId = target.PrinterAt(request.RowId, request.Position);
        if (occupantId == printerId)
        {
            return;
        }

        if (occupantId != request.OccupantId)
        {
            throw new ConflictException();
        }

        var source = await PlaceOf(printerId, cancellationToken);
        var left = source?.Take(printerId);
        if (occupantId is { } occupant)
        {
            target.Take(occupant);
            if (left is not null)
            {
                source!.Put(occupant, left.RowId, left.Position);
            }
        }

        target.Put(printerId, request.RowId, request.Position);
        await Save(cancellationToken);

        _logger.LogInformation("Put printer {PrinterId} in place {PlaceId}, row {RowId}, position {Position}, by user {UserId}",
            printerId, target.Id, request.RowId, request.Position, userId);
    }

    public async Task UnplacePrinter(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        await RequireForPrinter(userId, printerId, cancellationToken);
        if (await PlaceOf(printerId, cancellationToken) is not { } place)
        {
            return;
        }

        place.Take(printerId);
        await Save(cancellationToken);

        _logger.LogInformation("Took printer {PrinterId} out of place {PlaceId} by user {UserId}", printerId, place.Id, userId);
    }

    public async Task<PlaceResponse> Update(Guid userId, Guid placeId, UpdatePlaceRequest request, CancellationToken cancellationToken)
    {
        var place = await LoadToChange(userId, placeId, cancellationToken);
        if (place.Version != request.Version)
        {
            throw new ConflictException();
        }

        UpdateValidator.ValidateOrThrow(request);

        var name = request.Name.Trim();
        await EnsureNameIsFree(place.WorkspaceId, name, except: place.Id, cancellationToken);

        var rows = request.Rows.Select(r => new PlaceRowShape(r.Id, r.Positions)).ToList();
        await EnsureNoPrinterLosesItsPosition(place, rows, cancellationToken);

        place.Change(name, rows);
        await Save(cancellationToken);

        _logger.LogInformation("Changed place {PlaceId} ('{PlaceName}', {RowCount} rows) in workspace {WorkspaceId} by user {UserId}",
            place.Id, place.Name, place.Rows.Count, place.WorkspaceId, userId);

        return ToResponse(place);
    }

    private static IQueryable<Place> WithParts(IQueryable<Place> places) =>
        places.Include(p => p.Rows).Include(p => p.Printers).AsSplitQuery();

    private Task<Place?> PlaceOf(Guid printerId, CancellationToken cancellationToken) =>
        WithParts(_context.Places).FirstOrDefaultAsync(p => p.Printers.Any(x => x.PrinterId == printerId), cancellationToken);

    // Also the authorization: it fails unless the user may manage the printers of the place's workspace.
    private async Task<Place> LoadToChange(Guid userId, Guid placeId, CancellationToken cancellationToken)
    {
        var place = await WithParts(_context.Places).FirstOrDefaultAsync(p => p.Id == placeId, cancellationToken)
            ?? throw new NotFoundException(nameof(Place), placeId);
        await _access.Require(userId, place.WorkspaceId, Permission.ManagePrinters, cancellationToken);
        return place;
    }

    private async Task<Guid> RequireForPrinter(Guid userId, Guid printerId, CancellationToken cancellationToken)
    {
        var workspaceId = await _context.Printers
            .AsNoTracking()
            .Where(p => p.Id == printerId)
            .Select(p => (Guid?)p.WorkspaceId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(nameof(Printer), printerId);
        await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);
        return workspaceId;
    }

    private async Task EnsureNameIsFree(Guid workspaceId, string name, Guid? except, CancellationToken cancellationToken)
    {
        var normalized = Place.Normalize(name);
        if (await _context.Places.AnyAsync(p => p.WorkspaceId == workspaceId && p.Id != except && p.NormalizedName == normalized, cancellationToken))
        {
            throw new ValidationException(nameof(CreatePlaceRequest.Name), $"There is already a place named '{name}'.");
        }
    }

    private async Task EnsureNoPrinterLosesItsPosition(Place place, IReadOnlyList<PlaceRowShape> rows, CancellationToken cancellationToken)
    {
        var losing = place.PrintersWithoutPositionIn(rows);
        if (losing.Count == 0)
        {
            return;
        }

        var names = await _context.Printers
            .AsNoTracking()
            .Where(p => losing.Contains(p.Id))
            .Select(p => p.Name)
            .ToListAsync(cancellationToken);
        throw new ValidationException(
            nameof(UpdatePlaceRequest.Rows),
            $"Move these printers out of the positions you are removing first: {string.Join(", ", names.Order(StringComparer.CurrentCultureIgnoreCase))}.");
    }

    // The database refuses what changed meanwhile: a name, a printer or a position just taken.
    private async Task Save(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new ConflictException(ex);
        }
    }

    private static PlaceResponse ToResponse(Place place) =>
        new(
            place.Id,
            place.Name,
            ToWireKind(place.Kind),
            place.Rows.OrderBy(r => r.Order).Select(r => new PlaceRowResponse(r.Id, r.Positions)).ToList(),
            place.Printers.Select(p => new PlacedPrinterResponse(p.PrinterId, p.RowId, p.Position)).ToList(),
            place.Version);

    private static PlaceKind ToKind(WirePlaceKind kind) => kind switch
    {
        WirePlaceKind.Table => PlaceKind.Table,
        WirePlaceKind.Floor => PlaceKind.Floor,
        WirePlaceKind.Rack => PlaceKind.Rack,
        _ => throw new ValidationException(nameof(CreatePlaceRequest.Kind), $"Unknown kind of place '{kind}'."),
    };

    private static WirePlaceKind ToWireKind(PlaceKind kind) => kind switch
    {
        PlaceKind.Table => WirePlaceKind.Table,
        PlaceKind.Floor => WirePlaceKind.Floor,
        PlaceKind.Rack => WirePlaceKind.Rack,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A stored kind of place has no wire kind."),
    };
}
