using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>A filament of a plate and the spool it would print from, which the user can change.</summary>
public sealed partial class PlateFilamentViewModel : ObservableObject
{
    private readonly PlateFilament _filament;
    private readonly bool _canPlateStart;
    private bool _isUpdating;

    /// <param name="filament">The filament.</param>
    /// <param name="canPlateStart">False when no spool can make the plate start, so the row does not ask for one.</param>
    public PlateFilamentViewModel(PlateFilament filament, bool canPlateStart)
    {
        _filament = filament;
        _canPlateStart = canPlateStart;
    }

    /// <summary>Raised when the user chose a spool.</summary>
    public event EventHandler? SpoolChosen;

    public PlateFilament Filament => _filament;

    /// <summary>The type, with the colour when known: "PLA #FFFFFF".</summary>
    public string Name => _filament.Color is { Length: > 0 } color ? $"{_filament.Type} #{color}" : _filament.Type;

    /// <summary>The colour as a brush value ("#RRGGBB"), or null when unknown.</summary>
    public string? ColorHex => _filament.Color is { Length: 6 } color ? $"#{color}" : null;

    public bool HasColor => ColorHex is not null;

    /// <summary>Every loaded spool, also the ones the filament cannot print from; empty while they are not known.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SpoolOption> SpoolOptions { get; private set; } = [];

    public bool HasSpoolOptions => SpoolOptions.Count > 0;

    public bool ShowsSpoolList => _canPlateStart && HasSpoolOptions;

    public bool ShowsSource => _canPlateStart && !HasSpoolOptions;

    /// <summary>The spool to print from; null while the printer's spools are not known, none matches or the spool is gone.</summary>
    [ObservableProperty]
    public partial SpoolOption? SelectedSpool { get; set; }

    /// <summary>The user chose the spool, so the start names it instead of leaving it to the connector.</summary>
    public bool IsChosen { get; private set; }

    /// <summary>The spool shown was changed or removed since, or the file was, so the user must choose again.</summary>
    public bool IsSpoolGone { get; private set; }

    /// <summary>
    /// The printer does not list the spool the plan found, or lists something else in its place. Unlike <see cref="IsSpoolGone"/> this ends when it is listed: the
    /// report can be older than the plan.
    /// </summary>
    private bool IsPlannedSpoolMissing { get; set; }

    /// <summary>The spool the row would name is not loaded.</summary>
    internal bool IsSpoolMissing => IsSpoolGone || IsPlannedSpoolMissing;

    /// <summary>A spool must be chosen before the plate can start.</summary>
    public bool NeedsSpool { get; private set; }

    /// <summary>Where the printer feeds it from while no spool is selected, or that one must be chosen.</summary>
    public string Source =>
        !NeedsSpool ? _filament.Source ?? $"No spool for {_filament.Type}"
        : HasMatchingSpool ? "Choose a spool"
        : SpoolOptions.Any(o => string.Equals(o.Type, _filament.Type, StringComparison.OrdinalIgnoreCase)) ? $"No {_filament.Type} spool fits"
        : HasSpoolOptions || IsSpoolMissing ? $"No {_filament.Type} loaded"
        : $"No spool for {_filament.Type}";

    public bool HasUsableSpool => SpoolOptions.Any(o => o.IsUsable);

    /// <summary>Whether a usable spool is of the type the file asks for.</summary>
    public bool HasMatchingSpool => SpoolOptions.Any(o => o is { IsUsable: true, IsOtherType: false });

    /// <summary>What stops the start; null when nothing does.</summary>
    public string? Warning { get; private set; }

    public bool HasWarning => Warning is not null;

    /// <summary>What the user should check but may start with, such as a spool of another type; null when nothing.</summary>
    public string? Caution { get; private set; }

    public bool HasCaution => Caution is not null;

    /// <summary>The other filaments that print from the same spool; null when none does.</summary>
    public string? SharedNote { get; private set; }

    public bool IsShared => SharedNote is not null;

    /// <summary>
    /// Shows what is loaded now. A spool that no longer holds what the user saw is not replaced by another one: the user
    /// chooses again.
    /// </summary>
    /// <param name="options">The spools to list for the filament.</param>
    /// <param name="loaded">What the printer has loaded, also when none of it is offered for the filament.</param>
    internal void ShowSpools(IReadOnlyList<SpoolOption> options, IReadOnlyList<PrinterSpool> loaded)
    {
        // The slot can hold something else by now, which only the user may choose.
        var planned = loaded.FirstOrDefault(s => s.Id == _filament.SpoolId
            && string.Equals(s.Type, _filament.Type, StringComparison.OrdinalIgnoreCase)
            && (_filament.SpoolColor is null || s.Color == _filament.SpoolColor));
        IsPlannedSpoolMissing = _filament.SpoolId is not null && planned is null;
        if (options.SequenceEqual(SpoolOptions))
        {
            return;
        }

        var shown = SelectedSpool;
        var keep = shown is null && !IsChosen && !IsSpoolGone
            ? options.FirstOrDefault(o => o.Id == planned?.Id)
            : options.FirstOrDefault(o => o == shown);

        // The list control may clear or restore its selection when the list changes; that is not the user's choice.
        _isUpdating = true;
        SpoolOptions = options;
        SelectedSpool = keep;
        _isUpdating = false;
        IsSpoolGone |= shown is not null && keep is null;
    }

    /// <summary>
    /// Chooses the spool the user chose before the file was read again. When it is null or no longer loaded as it was, the
    /// user must choose again.
    /// </summary>
    internal void Restore(SpoolChoice? choice)
    {
        var spool = choice is null ? null
            : SpoolOptions.FirstOrDefault(o => o.IsUsable && new SpoolChoice(o.Id, o.Type, o.Color) == choice);
        _isUpdating = true;
        SelectedSpool = spool;
        _isUpdating = false;
        IsChosen = true;
        IsSpoolGone = spool is null;
    }

    /// <summary>Works out what the row says, from the plate it is on.</summary>
    /// <param name="plateNeedsSpools">Whether the plate starts only with a spool selected for every filament.</param>
    /// <param name="sharedWith">The names of the plate's other filaments that print from the same spool.</param>
    internal void Refresh(bool plateNeedsSpools, IReadOnlyList<string> sharedWith)
    {
        // The list disables a spool that cannot be used; one selected some other way still must not start.
        NeedsSpool = IsSpoolGone || SelectedSpool is { IsUsable: false } || ((plateNeedsSpools || IsPlannedSpoolMissing) && SelectedSpool is null);
        Warning =
            !_canPlateStart ? null
            : SelectedSpool is { Reason: { } reason } ? $"{reason}."
            : IsSpoolGone ? "The spool shown here was changed or removed." + (HasUsableSpool ? " Choose one again." : null)
            : null;
        Caution =
            !_canPlateStart || Warning is not null ? null
            : SelectedSpool is { IsOtherType: true, Type: "" } unset ? $"The type of {unset.Label} is not set. Check that it is {_filament.Type}."
            : SelectedSpool is { IsOtherType: true } other
                ? $"{other.Label} is {other.Type}, but the file needs {_filament.Type}. It will print with the file's {_filament.Type} settings."
            : IsChosen ? null
            : _filament.Warning;
        SharedNote = _canPlateStart && sharedWith.Count > 0 ? $"{SelectedSpool?.Label} also prints {string.Join(", ", sharedWith)}." : null;

        // Everything the row shows can depend on what changed above.
        OnPropertyChanged(string.Empty);
    }

    partial void OnSelectedSpoolChanged(SpoolOption? value)
    {
        if (_isUpdating || value is null)
        {
            return;
        }

        IsChosen = true;
        IsSpoolGone = false;
        SpoolChosen?.Invoke(this, EventArgs.Empty);
    }
}
