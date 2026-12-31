using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Adds a place, or changes its name and rows. It saves while it is open, so a refusal is shown in the form and keeps
/// what the user entered. The result is true when it saved.
/// </summary>
public partial class EditPlaceViewModel : ViewModelBase, IDialogParticipant<bool>, IDismissibleDialog
{
    private readonly IPlacesClient _client;
    private readonly ILogger _logger;
    private readonly PlaceResponse? _place;
    private readonly Guid _workspaceId;
    private bool _isChanged;

    /// <param name="client">Where the place is saved.</param>
    /// <param name="workspaceId">The workspace of the place.</param>
    /// <param name="place">The place to change; null adds one.</param>
    /// <param name="logger">Logs a save that failed unexpectedly.</param>
    public EditPlaceViewModel(IPlacesClient client, Guid workspaceId, PlaceResponse? place = null, ILogger? logger = null)
    {
        _client = client;
        _workspaceId = workspaceId;
        _place = place;
        _logger = logger ?? NullLogger.Instance;
        SelectedKind = Kinds.First(k => place is null || k.Kind == place.Kind);
        Name = place?.Name ?? string.Empty;
        SetRows(place?.Rows.Select(r => new EditPlaceRowViewModel(this, r.Id, r.Positions)) ?? NewRows(SelectedKind));
        _isChanged = false;
    }

    public IReadOnlyList<PlaceKindOption> Kinds => PlaceKindOption.All;

    /// <summary>A place keeps the kind it was added with.</summary>
    public bool CanChooseKind => _place is null;

    public string ConfirmText => _place is null ? "Add" : "Save";

    public string AddRowText => $"Add {PlaceText.RowName(SelectedKind.Kind).ToLowerInvariant()}";

    public static int MaxNameLength => PlaceLimits.MaxNameLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddRowText))]
    public partial PlaceKindOption SelectedKind { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Name { get; set; }

    public ObservableCollection<EditPlaceRowViewModel> Rows { get; } = [];

    /// <summary>Why the last save was refused; null before one was.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsBusy { get; private set; }

    public bool CanEdit => !IsBusy;

    bool IDismissibleDialog.CanDismiss => !IsBusy;

    bool IDismissibleDialog.HasUnsavedChanges => _isChanged;

    void IDismissibleDialog.Dismiss() => Cancel();

    internal void Move(EditPlaceRowViewModel row, int by)
    {
        var from = Rows.IndexOf(row);
        Rows.Move(from, from + by);
        OnRowsChanged();
    }

    internal void Remove(EditPlaceRowViewModel row)
    {
        Rows.Remove(row);
        OnRowsChanged();
    }

    private bool CanAddRow() => Rows.Count < PlaceLimits.MaxRows;

    [RelayCommand(CanExecute = nameof(CanAddRow))]
    private void AddRow()
    {
        Rows.Add(NewRow((int)(Rows[^1].Positions ?? 1)));
        OnRowsChanged();
    }

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(false);

    private bool CanConfirm() => !IsBusy && !string.IsNullOrWhiteSpace(Name) && Rows.All(r => r.Positions is >= 1 and <= PlaceLimits.MaxPositions);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task Confirm()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var name = Name.Trim();
            if (_place is null)
            {
                var positions = Rows.Select(r => (int)r.Positions!.Value).ToList();
                await _client.CreatePlaceAsync(_workspaceId, new CreatePlaceRequest(name, SelectedKind.Kind, positions), CancellationToken.None);
            }
            else
            {
                var rows = Rows.Select(r => new PlaceRowRequest(r.Id, (int)r.Positions!.Value)).ToList();
                await _client.UpdatePlaceAsync(_place.Id, new UpdatePlaceRequest(name, rows, _place.Version), CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save place {PlaceId} in workspace {WorkspaceId}", _place?.Id, _workspaceId);
            ErrorMessage = ex switch
            {
                ConflictException => "Someone changed this place meanwhile. Close this window and open it again to see the change.",
                AppException => ex.Message,
                _ => "The place could not be saved.",
            };
            return;
        }
        finally
        {
            IsBusy = false;
        }

        this.ReturnResultFromOverlayDialog(true);
    }

    partial void OnNameChanged(string value) => _isChanged = true;

    partial void OnSelectedKindChanged(PlaceKindOption oldValue, PlaceKindOption newValue)
    {
        // The constructor sets the kind before it adds the rows.
        if (Rows.Count == 0)
        {
            return;
        }

        // The rows a kind starts with are replaced; rows the user changed are kept and only renamed.
        if (Rows.Select(r => r.Positions).SequenceEqual(oldValue.RowPositions.Select(p => (decimal?)p)))
        {
            SetRows(NewRows(newValue));
            return;
        }

        OnRowsChanged();
    }

    private EditPlaceRowViewModel NewRow(int positions) => new(this, null, positions);

    private IEnumerable<EditPlaceRowViewModel> NewRows(PlaceKindOption kind) => kind.RowPositions.Select(NewRow);

    private void SetRows(IEnumerable<EditPlaceRowViewModel> rows)
    {
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        OnRowsChanged();
    }

    private void OnRowsChanged()
    {
        _isChanged = true;
        for (var i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            row.Label = $"{PlaceText.RowName(SelectedKind.Kind)} {i + 1}";
            row.PropertyChanged -= OnRowChanged;
            row.PropertyChanged += OnRowChanged;
            row.Refresh();
        }

        AddRowCommand.NotifyCanExecuteChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditPlaceRowViewModel.Positions))
        {
            _isChanged = true;
            ConfirmCommand.NotifyCanExecuteChanged();
        }
    }
}
