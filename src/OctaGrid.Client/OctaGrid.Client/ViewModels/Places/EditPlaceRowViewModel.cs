using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.ViewModels;

/// <summary>A row in the dialog that adds or changes a place.</summary>
public partial class EditPlaceRowViewModel : ViewModelBase
{
    private readonly EditPlaceViewModel _owner;

    public EditPlaceRowViewModel(EditPlaceViewModel owner, Guid? id, int positions)
    {
        _owner = owner;
        Id = id;
        Positions = positions;
    }

    /// <summary>The row it changes; null for a new row.</summary>
    public Guid? Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionsLabel), nameof(MoveUpLabel), nameof(MoveDownLabel), nameof(RemoveLabel))]
    public partial string Label { get; set; } = string.Empty;

    /// <summary>Null while the box is empty.</summary>
    [ObservableProperty]
    public partial decimal? Positions { get; set; }

    public static decimal MaxPositions => PlaceLimits.MaxPositions;

    public string PositionsLabel => $"Positions in {Label}";

    public string MoveUpLabel => $"Move {Label} up";

    public string MoveDownLabel => $"Move {Label} down";

    public string RemoveLabel => $"Remove {Label}";

    internal void Refresh()
    {
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    private bool CanMoveUp() => _owner.Rows.IndexOf(this) > 0;

    private bool CanMoveDown() => _owner.Rows.IndexOf(this) < _owner.Rows.Count - 1;

    private bool CanRemove() => _owner.Rows.Count > 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => _owner.Move(this, -1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => _owner.Move(this, 1);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove() => _owner.Remove(this);
}
