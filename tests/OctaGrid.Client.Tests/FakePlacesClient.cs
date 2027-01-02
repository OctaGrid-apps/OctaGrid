using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.Tests;

/// <summary>Places kept in memory that move and swap printers as the backend does.</summary>
internal sealed class FakePlacesClient : IPlacesClient
{
    public List<PlaceResponse> Places { get; } = [];

    /// <summary>The moves that were asked for, in order.</summary>
    public List<(Guid PrinterId, PlacePrinterRequest Request)> Moves { get; } = [];

    public Exception? ListFails { get; set; }

    public Exception? ChangeFails { get; set; }

    /// <summary>Holds every change back until it completes.</summary>
    public Task HoldChanges { get; set; } = Task.CompletedTask;

    /// <summary>Each holds one read back until it completes, in order.</summary>
    public Queue<Task> HoldLists { get; } = new();

    public int Lists { get; private set; }

    public PlaceResponse Add(string name, params int[] rows)
    {
        var place = new PlaceResponse(Guid.NewGuid(), name, [.. rows.Select(p => new PlaceRowResponse(Guid.NewGuid(), p))], [], 1);
        Places.Add(place);
        return place;
    }

    /// <summary>Puts a printer straight in a position, counted from 1.</summary>
    public void Put(Guid printerId, string place, int row, int position)
    {
        var index = Places.FindIndex(p => p.Name == place);
        var at = Places[index];
        Places[index] = at with { Printers = [.. at.Printers, new PlacedPrinterResponse(printerId, at.Rows[row - 1].Id, position)] };
    }

    public async Task<IReadOnlyList<PlaceResponse>> GetPlaceListAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        Lists++;
        if (HoldLists.TryDequeue(out var held))
        {
            await held;
        }

        return ListFails is { } failure ? throw failure : [.. Places];
    }

    public async Task<PlaceResponse> CreatePlaceAsync(Guid workspaceId, CreatePlaceRequest request, CancellationToken cancellationToken)
    {
        await ChangeAsync();
        return Add(request.Name, [.. request.RowPositions]);
    }

    public async Task DeletePlaceAsync(Guid placeId, CancellationToken cancellationToken)
    {
        await ChangeAsync();
        Places.RemoveAll(p => p.Id == placeId);
    }

    public async Task PlacePrinterAsync(Guid printerId, PlacePrinterRequest request, CancellationToken cancellationToken)
    {
        Moves.Add((printerId, request));
        await ChangeAsync();
        var from = Places.SelectMany(p => p.Printers.Select(at => (Place: p, At: at))).FirstOrDefault(x => x.At.PrinterId == printerId);
        var there = Places.SelectMany(p => p.Printers).FirstOrDefault(at => at.RowId == request.RowId && at.Position == request.Position);
        if (there?.PrinterId != request.OccupantId)
        {
            throw new ConflictException();
        }

        Take(printerId);
        if (there is not null)
        {
            Take(there.PrinterId);
            if (from.At is { } old)
            {
                PutAt(from.Place.Id, there with { RowId = old.RowId, Position = old.Position });
            }
        }

        PutAt(request.PlaceId, new PlacedPrinterResponse(printerId, request.RowId, request.Position));
    }

    public async Task UnplacePrinterAsync(Guid printerId, CancellationToken cancellationToken)
    {
        await ChangeAsync();
        Take(printerId);
    }

    public async Task<PlaceResponse> UpdatePlaceAsync(Guid placeId, UpdatePlaceRequest request, CancellationToken cancellationToken)
    {
        await ChangeAsync();
        var index = Places.FindIndex(p => p.Id == placeId);
        if (Places[index].Version != request.Version)
        {
            throw new ConflictException();
        }

        return Places[index] = Places[index] with
        {
            Name = request.Name,
            Rows = [.. request.Rows.Select(r => new PlaceRowResponse(r.Id ?? Guid.NewGuid(), r.Positions))],
            Version = request.Version + 1,
        };
    }

    private async Task ChangeAsync()
    {
        await HoldChanges;
        if (ChangeFails is { } failure)
        {
            throw failure;
        }
    }

    private void PutAt(Guid placeId, PlacedPrinterResponse at)
    {
        var index = Places.FindIndex(p => p.Id == placeId);
        Places[index] = Places[index] with { Printers = [.. Places[index].Printers, at] };
    }

    private void Take(Guid printerId)
    {
        for (var i = 0; i < Places.Count; i++)
        {
            Places[i] = Places[i] with { Printers = [.. Places[i].Printers.Where(p => p.PrinterId != printerId)] };
        }
    }
}
