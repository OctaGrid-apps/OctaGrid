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
/// one puts it somewhere, or a click on an empty position picks where the printers clicked after it go, one after
/// another. Each move is saved at once.
/// </summary>
public partial class PlacesViewModel : ViewModelBase, IDialogParticipant
{
    // From this many printers on, comfortable tiles no longer fit a screen.
    private const int CompactFrom = 25;

    // On a shared computer the next user would take a click for opening a printer, and move it.
    internal static readonly TimeSpan IdleBeforeWarning = TimeSpan.FromSeconds(90);
    internal static readonly TimeSpan WarningBeforeEnd = TimeSpan.FromSeconds(30);

    private readonly ChangeReload _changeReload;
    private readonly IPlacesClient _client;
    private readonly ILogger _logger;
    private readonly INotificationService? _notifications;
    private readonly IAppSettingsStore _settings;
    private readonly Dictionary<Guid, PrinterTileViewModel> _tiles = [];
    private readonly TimeProvider _time;
    private readonly Stack<ArrangedMove> _moves = [];

    // Also after the filling ended by itself, until the user stops it or does something else.
    private readonly HashSet<ArrangedMove> _movesOfFilling = new(ReferenceEqualityComparer.Instance);
    private ITimer? _idle;
    private Task _lastRead = Task.CompletedTask;
    private bool _isFilling;
    private bool _isMoving;
    private int _openDialogs;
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
        _time = time ?? TimeProvider.System;
        _changeReload = new ChangeReload(() => LoadAsync(CancellationToken.None), _time);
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
    public ObservableCollection<PlacePositionViewModel> Unplaced { get; } = [];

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

    /// <summary>The empty position that the printer clicked next goes to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArrangeHint))]
    [NotifyCanExecuteChangedFor(nameof(StopFillingCommand), nameof(ChooseNextCommand))]
    public partial PlacePositionViewModel? Next { get; private set; }

    /// <summary>Nobody has used the page for a while, so the arranging is about to end.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArrangeHint))]
    public partial bool IsEndingSoon { get; private set; }

    /// <summary>What the last click did, so that a move nobody meant is noticed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArrangeHint))]
    private partial string? LastChange { get; set; }

    public string ArrangeHint => this switch
    {
        { IsEndingSoon: true } => "Arranging ends in less than 30 seconds. Click here to go on.",
        { Picked.Tile: { } tile } => $"Moving {tile.Name}. Choose where it goes; a printer that is there takes its position.",
        { Next: { } next, LastChange: { } change } => $"{change} Next: {next.Address}.",
        { Next: { } next, Unplaced.Count: > 0 } =>
            $"Next: {next.Address}. Choose printers from Not placed, one by one.",
        { Next: { } next } => $"Choose the printer that goes to {next.Address}.",
        { LastChange: { } change } => $"{change} Choose the next printer, or Done.",
        _ => "A click moves a printer now and does not open it. Choose the one to move, or the empty position to start filling from.",
    };

    /// <summary>There is a move to take back, also from an earlier time of arranging.</summary>
    public bool CanUndo => _moves.Count > 0;

    public string UndoLabel => _moves.TryPeek(out var move) ? $"Undo the move of {move.Name}" : "Undo";

    /// <summary>The printer that is being moved is in a place.</summary>
    public bool CanTakeOut => Picked?.RowId is not null;

    /// <summary>The position whose printer's card is open beside it.</summary>
    [ObservableProperty]
    public partial PlacePositionViewModel? OpenPosition { get; private set; }

    /// <summary>The card that is open.</summary>
    [ObservableProperty]
    public partial PrinterDashboardCardViewModel? OpenCard { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompact), nameof(IsComfortable))]
    public partial PlaceTileSize TileSize { get; set; }

    // A menu's radio items set these. The one that is switched off says so too, which changes nothing.
    public bool IsCompact
    {
        get => TileSize == PlaceTileSize.Compact;
        set => TileSize = value ? PlaceTileSize.Compact : TileSize;
    }

    public bool IsComfortable
    {
        get => TileSize == PlaceTileSize.Comfortable;
        set => TileSize = value ? PlaceTileSize.Comfortable : TileSize;
    }

    /// <summary>Shows nothing of the workspace before.</summary>
    internal void Reset(Guid? workspaceId)
    {
        _workspaceId = workspaceId;
        _reads++;
        _places = [];
        IsArranging = false;
        _moves.Clear();
        ShowUndo();
        Picked = null;
        OpenPosition = null;
        ErrorMessage = null;
        IsOutdated = false;
        HasNoPlaces = false;
        ShowPrinters([], []);
    }

    /// <summary>Reads the places again. A failure is shown here, so the cards still load.</summary>
    internal Task LoadAsync(CancellationToken cancellationToken) => _lastRead = ReadAsync(cancellationToken);

    private async Task ReadAsync(CancellationToken cancellationToken)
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
                var isMatch = filter.Matches(tile.Name, tile.ConnectorId, tile.Item, position.Address);
                tile.IsDimmed = !isMatch && !IsArranging;
                matches += isMatch ? 1 : 0;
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
            if (position.Tile is not { } clicked)
            {
                LastChange = null;
                if (position == Next)
                {
                    StopFilling();
                }
                else
                {
                    _movesOfFilling.Clear();
                    Next = position;
                }
            }
            else if (Next is { } next)
            {
                await FillAsync(clicked, next);
            }
            else
            {
                Picked = position;
            }

            return;
        }

        // Printers that are in no place have no order to move one to, so a click on another picks that one instead.
        Picked = position.RowId is null && position != picked ? position : null;
        if (position.RowId is not null && position != picked)
        {
            await PlaceAsync(tile, position, position.Tile?.PrinterId);
        }
    }

    internal async Task EditAsync(PlaceViewModel place)
    {
        if (_workspaceId is not { } workspaceId)
        {
            return;
        }

        await InDialogAsync(() =>
            this.ShowOverlayDialogAsync($"Edit {place.Name}", new EditPlaceViewModel(_client, workspaceId, place.Place, _logger)));

        // Also after a refusal: the user may have closed the dialog to see what someone else changed.
        await LoadAsync(CancellationToken.None);
    }

    internal async Task DeleteAsync(PlaceViewModel place)
    {
        var confirm = new ConfirmViewModel(
            $"Delete \"{place.Name}\"? Its printers stay in OctaGrid and keep printing; they are only not placed any more.", "Delete");
        if (await InDialogAsync(() => this.ShowOverlayDialogAsync("Delete place", confirm)) == true)
        {
            await ChangeAsync("delete the place", () => _client.DeletePlaceAsync(place.Id, CancellationToken.None));
        }
    }

    /// <summary>Someone is using the page, so the arranging goes on.</summary>
    internal void KeepArranging()
    {
        if (IsArranging)
        {
            IsEndingSoon = false;
            WaitForUse(IdleBeforeWarning);
        }
    }

    [RelayCommand]
    private void Arrange() => IsArranging = true;

    [RelayCommand]
    private void EndArranging() => IsArranging = false;

    [RelayCommand(CanExecute = nameof(CanUndo), AllowConcurrentExecutions = true)]
    private async Task Undo()
    {
        if (_isMoving || _workspaceId is not { } workspaceId || !_moves.TryPeek(out var move))
        {
            return;
        }

        var wasMovedSince = false;
        var failure = await ChangeAsync("undo the move", async () =>
        {
            // Read again, because what is shown can be outdated.
            var places = await _client.GetPlaceListAsync(workspaceId, CancellationToken.None);
            wasMovedSince = SpotOf(move.PrinterId, places) != move.To
                || (move.OccupantId is { } other && SpotOf(other, places) != move.From);
            if (!wasMovedSince)
            {
                await TakeBackAsync(move);
            }
        });

        // After any other failure the user can try again; these would only repeat and block the moves before this one.
        if (failure is null or ConflictException or NotFoundException or ValidationException
            && _moves.TryPeek(out var last) && last == move)
        {
            _moves.Pop();
            ShowUndo();
            LastChange = (failure, wasMovedSince) switch
            {
                (not null, _) => null,
                // Nothing is known about what someone else meant, so their move stays.
                (_, true) => $"{move.Name} was moved again since, so it stays where it is.",
                _ => $"{move.Name} is back.",
            };

            // The next printer takes the position that the wrong one had.
            if (failure is null && !wasMovedSince && _movesOfFilling.Remove(move) && move.To is { } to
                && Places.SelectMany(p => p.Positions).FirstOrDefault(p => IsAt(p, to)) is { IsEmpty: true } freed)
            {
                Next = freed;
            }
        }
    }

    private Task TakeBackAsync(ArrangedMove move)
    {
        if (move.From is { } from)
        {
            return PutAsync(move.PrinterId, from, move.OccupantId);
        }

        // The printer came from no place. One that made room for it takes its position again, which puts it out.
        return move is { OccupantId: { } occupant, To: { } to }
            ? PutAsync(occupant, to, move.PrinterId)
            : _client.UnplacePrinterAsync(move.PrinterId, CancellationToken.None);
    }

    [RelayCommand]
    private async Task AddPlace()
    {
        if (_workspaceId is { } workspaceId
            && await InDialogAsync(() => this.ShowOverlayDialogAsync("Add place", new EditPlaceViewModel(_client, workspaceId, logger: _logger))) == true)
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

    private bool HasNext() => Next is not null;

    /// <summary>What Esc does: ends the move or the filling, then the arranging, or closes the card.</summary>
    [RelayCommand]
    private void Back()
    {
        if (Picked is not null)
        {
            Picked = null;
        }
        else if (Next is not null)
        {
            StopFilling();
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

    [RelayCommand(CanExecute = nameof(HasNext))]
    private void StopFilling()
    {
        Next = null;
        _movesOfFilling.Clear();
    }

    /// <summary>Lets the user search for the printer that goes to the next position.</summary>
    [RelayCommand(CanExecute = nameof(HasNext), AllowConcurrentExecutions = true)]
    private async Task ChooseNext()
    {
        if (!_isMoving && Next is { } next)
        {
            await ChoosePrinterAsync(next);
        }
    }

    [RelayCommand(CanExecute = nameof(CanTakeOut))]
    private async Task TakeOut()
    {
        if (Picked?.Tile is { } tile)
        {
            Picked = null;
            var from = SpotOf(tile.PrinterId, _places);
            var workspaceId = _workspaceId;
            var failure = await ChangeAsync("move the printer", () => _client.UnplacePrinterAsync(tile.PrinterId, CancellationToken.None));
            if (failure is null && workspaceId == _workspaceId)
            {
                Remember(new ArrangedMove(tile.Name, tile.PrinterId, from, To: null, OccupantId: null));
                LastChange = $"{tile.Name} is out of its place.";
            }
        }
    }

    private async Task ChoosePrinterAsync(PlacePositionViewModel position)
    {
        var printers = Unplaced.Concat(Places.SelectMany(p => p.Positions))
            .Where(p => p.Tile is not null)
            .Select(p => new PlacePrinterOption(p.Tile!.PrinterId, p.Tile.Name, Details(p)))
            .ToList();
        var choice = new PlacePrinterChoiceViewModel(printers);
        if (await InDialogAsync(() => this.ShowOverlayDialogAsync($"Put a printer in {position.Address}", choice)) is { } chosen)
        {
            // The position was empty when the user chose it; someone else may have filled it since.
            if (_tiles.TryGetValue(chosen.PrinterId, out var tile))
            {
                await FillAsync(tile, position);
            }
        }
    }

    // Goes on only after a printer that was in no place. One that was moved here from a place was meant alone, and the
    // next click on a printer in a place picks it again.
    private async Task FillAsync(PrinterTileViewModel tile, PlacePositionViewModel position)
    {
        var wasUnplaced = SpotOf(tile.PrinterId, _places) is null;
        bool isPlaced;
        _isFilling = true;
        try
        {
            isPlaced = await PlaceAsync(tile, position, occupantId: null);
        }
        finally
        {
            _isFilling = false;
        }

        // The user stopped or the workspace changed meanwhile.
        if (Next is not { } next || !IsAt(next, SpotOf(position)))
        {
            return;
        }

        if (!isPlaced)
        {
            CheckNext();
            return;
        }

        _movesOfFilling.Add(_moves.Peek());
        Next = wasUnplaced && Unplaced.Count > 0 ? FreeAfter(position) : null;
        if (Next is null && wasUnplaced && Unplaced.Count > 0)
        {
            LastChange += " No position after it is free.";
        }
    }

    private PlacePositionViewModel? FreeAfter(PlacePositionViewModel position)
    {
        var spot = SpotOf(position);
        return Places.SelectMany(p => p.Positions)
            .SkipWhile(p => !IsAt(p, spot))
            .Skip(1)
            .FirstOrDefault(p => p.PlaceId == position.PlaceId && p.IsEmpty);
    }

    // An edited place has new view models, so positions are found by their ids.
    private static Spot SpotOf(PlacePositionViewModel position) => new(position.PlaceId, position.RowId!.Value, position.Position);

    private static bool IsAt(PlacePositionViewModel position, Spot spot) =>
        position.PlaceId == spot.PlaceId && position.RowId == spot.RowId && position.Position == spot.Position;

    // Someone else filled it meanwhile, or its place is gone.
    private void CheckNext()
    {
        if (Next is { } next)
        {
            var spot = SpotOf(next);
            Next = Places.SelectMany(p => p.Positions).FirstOrDefault(p => IsAt(p, spot) && p.IsEmpty);
        }
    }

    private static string Details(PlacePositionViewModel position)
    {
        var item = position.Tile!.Item;
        var state = item is null ? "Disabled" : item.DisplayState.ToString();
        var file = item is { IsPrinting: true } or { IsPaused: true } ? item.PrintFileName : null;
        return string.Join(" · ", new[] { position.Address ?? "Not placed", state, file }.Where(part => !string.IsNullOrEmpty(part)));
    }

    private async Task<bool> PlaceAsync(PrinterTileViewModel tile, PlacePositionViewModel position, Guid? occupantId)
    {
        var from = SpotOf(tile.PrinterId, _places);
        var workspaceId = _workspaceId;
        var to = SpotOf(position);
        var occupant = position.Tile?.Name;
        var failure = await ChangeAsync("move the printer", () => PutAsync(tile.PrinterId, to, occupantId));
        if (failure is null && workspaceId == _workspaceId)
        {
            Remember(new ArrangedMove(tile.Name, tile.PrinterId, from, to, occupantId));
            LastChange = occupantId is null
                ? $"{tile.Name} is now in {position.Address}."
                : $"{tile.Name} is now in {position.Address}, where {occupant} was.";
        }

        return failure is null;
    }

    private Task PutAsync(Guid printerId, Spot spot, Guid? occupantId) => _client.PlacePrinterAsync(
        printerId, new PlacePrinterRequest(spot.PlaceId, spot.RowId, spot.Position, occupantId), CancellationToken.None);

    private static Spot? SpotOf(Guid printerId, IReadOnlyList<PlaceResponse> places) => places
        .SelectMany(p => p.Printers.Where(x => x.PrinterId == printerId).Select(x => new Spot(p.Id, x.RowId, x.Position)))
        .FirstOrDefault();

    private void Remember(ArrangedMove move)
    {
        _moves.Push(move);
        ShowUndo();
    }

    private void ShowUndo()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoLabel));
        UndoCommand.NotifyCanExecuteChanged();
    }

    // Shows what is really stored, also after a refusal. Returns why it failed, or null.
    private async Task<Exception?> ChangeAsync(string action, Func<Task> change)
    {
        _isMoving = true;
        LastChange = null;
        try
        {
            await change();
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not {Action} in workspace {WorkspaceId}", action, _workspaceId);
            _notifications?.ShowError("Places", $"Could not {action}. {(ex is AppException ? ex.Message : "Try again.")}");
            return ex;
        }
        finally
        {
            await LoadAsync(CancellationToken.None);
            await LastReadAsync();
            _isMoving = false;
        }
    }

    // The backend announces a change too. The read that follows makes the one before it outdated, so that one shows nothing.
    private async Task LastReadAsync()
    {
        Task read;
        do
        {
            read = _lastRead;
            await read.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        }
        while (read != _lastRead);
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
        ShowUnplaced([.. _tiles.Values.Where(t => !placed.Contains(t.PrinterId)).OrderBy(t => t.Name, DashboardSorting.ByName)]);

        OnPropertyChanged(nameof(HasPlaces));
        OnPropertyChanged(nameof(HasUnplaced));
        OnPropertyChanged(nameof(UnplacedTitle));
        OnPropertyChanged(nameof(ArrangeHint));

        // Someone else moved it meanwhile, or its place is gone.
        if (Picked is { } picked && (picked.Tile != _pickedTile || !AllPositions().Contains(picked)))
        {
            Picked = null;
        }

        if (!_isFilling)
        {
            CheckNext();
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

    // Changes only what differs: a farm fills its racks from this list, and building all its tiles again after every
    // click is slow.
    private void ShowUnplaced(List<PrinterTileViewModel> tiles)
    {
        var wanted = tiles.ToHashSet();
        for (var i = Unplaced.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Unplaced[i].Tile!))
            {
                Unplaced.RemoveAt(i);
            }
        }

        for (var i = 0; i < tiles.Count; i++)
        {
            if (i < Unplaced.Count && Unplaced[i].Tile == tiles[i])
            {
                continue;
            }

            if (Unplaced.FirstOrDefault(p => p.Tile == tiles[i]) is { } moved)
            {
                Unplaced.Move(Unplaced.IndexOf(moved), i);
            }
            else
            {
                Unplaced.Insert(i, new PlacePositionViewModel(this, tiles[i]));
            }
        }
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
        StopFilling();
        OpenPosition = null;
        LastChange = null;
        IsEndingSoon = false;
        _idle?.Dispose();
        _idle = null;
        KeepArranging();
        RefreshPositions();

        // The filters are out of reach while arranging.
        Arranged?.Invoke(this, EventArgs.Empty);
    }

    private void WaitForUse(TimeSpan time)
    {
        _idle?.Dispose();
        ITimer? timer = null;
        var context = SynchronizationContext.Current;
        timer = _time.CreateTimer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _idle = timer;
        timer.Change(time, Timeout.InfiniteTimeSpan);

        // The timer fires on a thread of its own.
        void Tick()
        {
            if (context is null)
            {
                OnIdle(timer);
            }
            else
            {
                context.Post(_ => OnIdle(timer), null);
            }
        }
    }

    // Typing in a dialog is no use of the page, and the button that gets the focus back must still be there.
    private async Task<T> InDialogAsync<T>(Func<Task<T>> show)
    {
        _openDialogs++;
        try
        {
            return await show();
        }
        finally
        {
            _openDialogs--;
            KeepArranging();
        }
    }

    private void OnIdle(ITimer? timer)
    {
        // The page was used after this one came due.
        if (timer != _idle)
        {
            return;
        }

        if (_openDialogs > 0)
        {
            WaitForUse(IdleBeforeWarning);
        }
        else if (IsEndingSoon)
        {
            IsArranging = false;
        }
        else
        {
            IsEndingSoon = true;
            WaitForUse(WarningBeforeEnd);
        }
    }

    partial void OnPickedChanged(PlacePositionViewModel? oldValue, PlacePositionViewModel? newValue)
    {
        _pickedTile = newValue?.Tile;
        if (newValue is not null)
        {
            _movesOfFilling.Clear();
        }

        oldValue?.IsPicked = false;
        newValue?.IsPicked = true;
    }

    partial void OnNextChanged(PlacePositionViewModel? oldValue, PlacePositionViewModel? newValue)
    {
        oldValue?.IsNext = false;
        newValue?.IsNext = true;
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

    private sealed record Spot(Guid PlaceId, Guid RowId, int Position);

    /// <param name="From">Null when the printer was in no place.</param>
    /// <param name="To">Null when it was taken out of its place.</param>
    /// <param name="OccupantId">The printer that was there and went to <paramref name="From"/>.</param>
    private sealed record ArrangedMove(string Name, Guid PrinterId, Spot? From, Spot? To, Guid? OccupantId);
}
