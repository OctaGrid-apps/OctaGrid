using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Places;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The Places view of the dashboard: every printer where it stands. While arranging, a click picks a printer and the next
/// one puts it somewhere; each move is saved at once.
/// </summary>
public partial class PlacesViewModel : ViewModelBase, IDialogParticipant
{
    // From this many printers on, comfortable tiles no longer fit a screen.
    private const int CompactFrom = 25;

    private readonly ChangeReload _changeReload;
    private readonly IPlacesClient _client;
    private readonly ILogger _logger;
    private readonly INotificationService? _notifications;
    private readonly IAppSettingsStore _settings;
    private readonly Dictionary<Guid, PrinterTileViewModel> _tiles = [];
    private bool _isMoving;
    private int _reads;
    private bool _isUpdatingTileSize;
    private PrinterTileViewModel? _pickedTile;
    private IReadOnlyList<PlaceResponse> _places = [];
    private Guid? _workspaceId;

    public PlacesViewModel(
        IPlacesClient client,
        IAppSettingsStore settings,
        ILogger logger,
        WorkspacePermissions? permissions = null,
        INotificationService? notifications = null,
        TimeProvider? time = null)
    {
        _client = client;
        _settings = settings;
        _logger = logger;
        _notifications = notifications;
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        TileSize = settings.ClientSettings.PlaceTileSize ?? PlaceTileSize.Comfortable;
        _changeReload = new ChangeReload(() => LoadAsync(CancellationToken.None), time ?? TimeProvider.System);
        WeakReferenceMessenger.Default.Register<PlaceEntityChanged>(this, HandlePlaceChanged);
    }

    /// <summary>
    /// Raised when printers may stand somewhere else than before. The dashboard then applies its filters again, because
    /// they can be about positions.
    /// </summary>
    internal event EventHandler? Arranged;

    /// <summary>What the user may do in the selected workspace. Buttons for anything else are not shown.</summary>
    public WorkspacePermissions Permissions { get; }

    public ObservableCollection<PlaceViewModel> Places { get; } = [];

    /// <summary>The printers that are in no place, by name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnplaced), nameof(UnplacedTitle))]
    public partial IReadOnlyList<PlacePositionViewModel> Unplaced { get; private set; } = [];

    public bool HasUnplaced => Unplaced.Count > 0 && HasPlaces;

    public string UnplacedTitle => $"Not placed ({Unplaced.Count})";

    public bool HasPlaces => Places.Count > 0;

    /// <summary>True when the last load found no places. False until a load succeeds.</summary>
    [ObservableProperty]
    public partial bool HasNoPlaces { get; private set; }

    /// <summary>Why the places could not be loaded, when that left none to show; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>The last read failed, so the places that are shown may be outdated.</summary>
    [ObservableProperty]
    public partial bool IsOutdated { get; private set; }

    /// <summary>True when printers exist but none matches the dashboard's filters.</summary>
    [ObservableProperty]
    public partial bool IsFilterDimmingAll { get; private set; }

    /// <summary>Clicks move printers instead of opening them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArrangeHint))]
    public partial bool IsArranging { get; set; }

    /// <summary>The position of the printer that is being moved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArrangeHint), nameof(CanTakeOut))]
    [NotifyCanExecuteChangedFor(nameof(CancelMoveCommand), nameof(TakeOutCommand))]
    public partial PlacePositionViewModel? Picked { get; private set; }

    public string ArrangeHint => Picked?.Tile is { } tile
        ? $"Moving {tile.Name}. Choose where it goes; a printer that is there takes its position."
        : "Choose the printer to move, or an empty position to fill.";

    /// <summary>The printer that is being moved is in a place.</summary>
    public bool CanTakeOut => Picked?.RowId is not null;

    /// <summary>The position whose printer's card is open beside it.</summary>
    [ObservableProperty]
    public partial PlacePositionViewModel? OpenPosition { get; private set; }

    /// <summary>The card that is open.</summary>
    [ObservableProperty]
    public partial PrinterDashboardCardViewModel? OpenCard { get; private set; }

    public static IReadOnlyList<PlaceTileSize> TileSizes { get; } = Enum.GetValues<PlaceTileSize>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompact))]
    public partial PlaceTileSize TileSize { get; set; }

    public bool IsCompact => TileSize == PlaceTileSize.Compact;

    /// <summary>Shows nothing of the workspace before.</summary>
    internal void Reset(Guid? workspaceId)
    {
        _workspaceId = workspaceId;
        _reads++;
        _places = [];
        IsArranging = false;
        Picked = null;
        OpenPosition = null;
        ErrorMessage = null;
        IsOutdated = false;
        HasNoPlaces = false;
        ShowPrinters([], []);
    }

    /// <summary>Reads the places again. A failure is shown here, so the cards still load.</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_workspaceId is not { } workspaceId)
        {
            return;
        }

        // Reads can overlap, after a move and after the change it announced; only the last one counts.
        var read = ++_reads;
        try
        {
            var places = await _client.GetPlaceListAsync(workspaceId, cancellationToken);
            if (read != _reads)
            {
                return;
            }

            _places = places;
            ErrorMessage = null;
            IsOutdated = false;
            HasNoPlaces = places.Count == 0;
            if (HasNoPlaces)
            {
                IsArranging = false;
            }

            Rebuild();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to load the places of workspace {WorkspaceId}", workspaceId);
            if (read != _reads)
            {
                return;
            }

            if (HasPlaces)
            {
                IsOutdated = true;
            }
            else
            {
                HasNoPlaces = false;
                ErrorMessage = ex is AppException ? ex.Message : "The places could not be loaded.";
            }
        }
    }

    /// <param name="printers">Every printer of the workspace, disabled ones included.</param>
    /// <param name="cards">The cards of the enabled ones.</param>
    internal void ShowPrinters(IReadOnlyList<PrinterResponse> printers, IReadOnlyList<PrinterDashboardCardViewModel> cards)
    {
        var byId = cards.ToDictionary(c => c.Item.Id);
        foreach (var gone in _tiles.Keys.Except(printers.Select(p => p.Id)).ToList())
        {
            _tiles[gone].Detach();
            _tiles.Remove(gone);
        }

        foreach (var printer in printers)
        {
            if (!_tiles.TryGetValue(printer.Id, out var tile))
            {
                _tiles[printer.Id] = tile = new PrinterTileViewModel(printer.Id);
            }

            tile.Show(printer, byId.GetValueOrDefault(printer.Id));
        }

        if (_settings.ClientSettings.PlaceTileSize is null)
        {
            _isUpdatingTileSize = true;
            TileSize = printers.Count >= CompactFrom ? PlaceTileSize.Compact : PlaceTileSize.Comfortable;
            _isUpdatingTileSize = false;
        }

        ShowTileSize();
        Rebuild();
    }

    internal void ApplyFilter(PrinterFilter filter)
    {
        var matches = 0;
        foreach (var position in AllPositions())
        {
            if (position.Tile is { } tile)
            {
                tile.IsDimmed = !filter.Matches(tile.Name, tile.ConnectorId, tile.Item, position.Address);
                matches += tile.IsDimmed ? 0 : 1;
            }
        }

        IsFilterDimmingAll = _tiles.Count > 0 && matches == 0;
    }

    /// <summary>Where each printer that is in a place stands.</summary>
    internal IReadOnlyDictionary<Guid, string> Addresses() =>
        Places.SelectMany(p => p.Positions).Where(p => p.Tile is not null).ToDictionary(p => p.Tile!.PrinterId, p => p.Address!);

    internal async Task ActivateAsync(PlacePositionViewModel position)
    {
        if (!IsArranging)
        {
            OpenPosition = OpenPosition == position || position.Tile?.Card is null ? null : position;
            return;
        }

        if (_isMoving)
        {
            return;
        }

        if (Picked is not { Tile: { } tile } picked)
        {
            if (position.Tile is null)
            {
                await ChoosePrinterAsync(position);
                return;
            }

            Picked = position;
            return;
        }

        // Printers that are in no place have no order to move one to, so a click on another picks that one instead.
        Picked = position.RowId is null && position != picked ? position : null;
        if (position.RowId is not null && position != picked)
        {
            await PlaceAsync(tile.PrinterId, position, position.Tile?.PrinterId);
        }
    }

    internal async Task EditAsync(PlaceViewModel place)
    {
        if (_workspaceId is not { } workspaceId)
        {
            return;
        }

        await this.ShowOverlayDialogAsync($"Edit {place.Name}", new EditPlaceViewModel(_client, workspaceId, place.Place, _logger));

        // Also after a refusal: the user may have closed the dialog to see what someone else changed.
        await LoadAsync(CancellationToken.None);
    }

    internal async Task DeleteAsync(PlaceViewModel place)
    {
        var confirm = new ConfirmViewModel(
            $"Delete \"{place.Name}\"? Its printers stay in OctaGrid and keep printing; they are only not placed any more.", "Delete");
        if (await this.ShowOverlayDialogAsync("Delete place", confirm) == true)
        {
            await ChangeAsync("delete the place", () => _client.DeletePlaceAsync(place.Id, CancellationToken.None));
        }
    }

    [RelayCommand]
    private async Task AddPlace()
    {
        if (_workspaceId is { } workspaceId
            && await this.ShowOverlayDialogAsync("Add place", new EditPlaceViewModel(_client, workspaceId, logger: _logger)) == true)
        {
            await LoadAsync(CancellationToken.None);

            // The next thing to do with a new place is to put printers in it.
            IsArranging = true;
        }
    }

    [RelayCommand]
    private Task Retry(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    [RelayCommand]
    private void CloseCard() => OpenPosition = null;

    private bool HasPicked() => Picked is not null;

    /// <summary>What Esc does: ends the move, then the arranging, or closes the card.</summary>
    [RelayCommand]
    private void Back()
    {
        if (Picked is not null)
        {
            Picked = null;
        }
        else if (IsArranging)
        {
            IsArranging = false;
        }
        else
        {
            OpenPosition = null;
        }
    }

    [RelayCommand(CanExecute = nameof(HasPicked))]
    private void CancelMove() => Picked = null;

    [RelayCommand(CanExecute = nameof(CanTakeOut))]
    private async Task TakeOut()
    {
        if (Picked?.Tile is { } tile)
        {
            Picked = null;
            await ChangeAsync("move the printer", () => _client.UnplacePrinterAsync(tile.PrinterId, CancellationToken.None));
        }
    }

    private async Task ChoosePrinterAsync(PlacePositionViewModel position)
    {
        var printers = Unplaced.Concat(Places.SelectMany(p => p.Positions))
            .Where(p => p.Tile is not null)
            .Select(p => new PlacePrinterOption(p.Tile!.PrinterId, p.Tile.Name, Details(p)))
            .ToList();
        if (await this.ShowOverlayDialogAsync($"Put a printer in {position.Address}", new PlacePrinterChoiceViewModel(printers)) is { } chosen)
        {
            // The position was empty when the user chose it; someone else may have filled it since.
            await PlaceAsync(chosen.PrinterId, position, occupantId: null);
        }
    }

    private static string Details(PlacePositionViewModel position)
    {
        var item = position.Tile!.Item;
        var state = item is null ? "Disabled" : item.DisplayState.ToString();
        var file = item is { IsPrinting: true } or { IsPaused: true } ? item.PrintFileName : null;
        return string.Join(" · ", new[] { position.Address ?? "Not placed", state, file }.Where(part => !string.IsNullOrEmpty(part)));
    }

    private Task PlaceAsync(Guid printerId, PlacePositionViewModel position, Guid? occupantId) =>
        ChangeAsync("move the printer", () => _client.PlacePrinterAsync(
            printerId,
            new PlacePrinterRequest(position.PlaceId, position.RowId!.Value, position.Position, occupantId),
            CancellationToken.None));

    // Shows what is really stored, also after a refusal.
    private async Task ChangeAsync(string action, Func<Task> change)
    {
        _isMoving = true;
        try
        {
            await change();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not {Action} in workspace {WorkspaceId}", action, _workspaceId);
            _notifications?.ShowError("Places", $"Could not {action}. {(ex is AppException ? ex.Message : "Try again.")}");
        }
        finally
        {
            await LoadAsync(CancellationToken.None);
            _isMoving = false;
        }
    }

    private async void HandlePlaceChanged(object recipient, PlaceEntityChanged message)
    {
        if (message.Value.WorkspaceId != _workspaceId)
        {
            return;
        }

        try
        {
            await _changeReload.RequestAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the places again after {PlaceId} changed", message.Value.EntityId);
        }
    }

    // Keeps the view models of places that are still there, so the view, its scroll position and its focus stay.
    private void Rebuild()
    {
        var existing = Places.ToDictionary(p => p.Id);
        for (var i = 0; i < _places.Count; i++)
        {
            if (existing.Remove(_places[i].Id, out var place))
            {
                // Also a move to the same index would build the place's view again and lose the focus in it.
                var at = Places.IndexOf(place);
                if (at != i)
                {
                    Places.Move(at, i);
                }
            }
            else
            {
                Places.Insert(i, place = new PlaceViewModel(this, _places[i]));
            }

            place.Show(_places[i], _tiles);
        }

        foreach (var gone in existing.Values)
        {
            Places.Remove(gone);
        }

        var placed = _places.SelectMany(p => p.Printers).Select(p => p.PrinterId).ToHashSet();
        var kept = Unplaced.ToDictionary(p => p.Tile!);
        var unplaced = _tiles.Values
            .Where(t => !placed.Contains(t.PrinterId))
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => kept.GetValueOrDefault(t) ?? new PlacePositionViewModel(this, t))
            .ToList();
        if (!unplaced.SequenceEqual(Unplaced))
        {
            Unplaced = unplaced;
        }

        OnPropertyChanged(nameof(HasPlaces));
        OnPropertyChanged(nameof(HasUnplaced));

        // Someone else moved it meanwhile, or its place is gone.
        if (Picked is { } picked && (picked.Tile != _pickedTile || !AllPositions().Contains(picked)))
        {
            Picked = null;
        }

        // The card of a printer that changed was built again; one that moved or is gone closes.
        if (OpenPosition is { } open)
        {
            if (open.Tile?.Card is { } card && card.Item.Id == OpenCard?.Item.Id && AllPositions().Contains(open))
            {
                OpenCard = card;
            }
            else
            {
                OpenPosition = null;
            }
        }

        RefreshPositions();
        Arranged?.Invoke(this, EventArgs.Empty);
    }

    internal IEnumerable<PlacePositionViewModel> AllPositions() => Unplaced.Concat(Places.SelectMany(p => p.Positions));

    private void RefreshPositions()
    {
        foreach (var position in AllPositions())
        {
            position.Refresh();
        }
    }

    private void ShowTileSize()
    {
        foreach (var tile in _tiles.Values)
        {
            tile.IsCompact = IsCompact;
        }
    }

    partial void OnIsArrangingChanged(bool value)
    {
        Picked = null;
        OpenPosition = null;
        RefreshPositions();
    }

    partial void OnPickedChanged(PlacePositionViewModel? oldValue, PlacePositionViewModel? newValue)
    {
        _pickedTile = newValue?.Tile;
        oldValue?.IsPicked = false;
        newValue?.IsPicked = true;
    }

    partial void OnOpenPositionChanged(PlacePositionViewModel? oldValue, PlacePositionViewModel? newValue)
    {
        oldValue?.IsOpen = false;
        newValue?.IsOpen = true;
        OpenCard = newValue?.Tile?.Card;
    }

    partial void OnTileSizeChanged(PlaceTileSize value)
    {
        ShowTileSize();
        if (!_isUpdatingTileSize && _settings.ClientSettings.PlaceTileSize != value)
        {
            _settings.StartUpdate(s => s with { PlaceTileSize = value }, _logger);
        }
    }
}
