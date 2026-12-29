using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Client.Converters;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>A plate of a file in the start dialog.</summary>
public sealed class PrintPlateViewModel : ObservableObject
{
    public PrintPlateViewModel(PrintPlate plate)
    {
        Plate = plate;
        Filaments = (plate.Filaments ?? []).Select(f => new PlateFilamentViewModel(f, CanStart)).ToList();
        foreach (var filament in Filaments)
        {
            filament.SpoolChosen += (_, _) => Refresh();
        }

        Refresh();
    }

    /// <summary>Raised when what the plate prints from, or whether it can start, may have changed.</summary>
    public event EventHandler? SpoolsChanged;

    public PrintPlate Plate { get; }

    public int Number => Plate.Number;

    /// <summary>"Plate 2", or "Plate 2: Benchy" when the plate has a name.</summary>
    public string Title => string.IsNullOrWhiteSpace(Plate.Name) ? $"Plate {Plate.Number}" : $"Plate {Plate.Number}: {Plate.Name}";

    /// <summary>The estimated time and filament weight on one line, for example "41m • 15.3 g".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>(2);
            if (SecondsToReadableTimeConverter.Instance.Convert(Plate.EstimatedTimeSeconds, typeof(string), null, CultureInfo.CurrentCulture)
                is string { Length: > 0 } time)
            {
                parts.Add(time);
            }

            if (PrintFileText.Weight(Plate.FilamentWeightGrams) is { } weight)
            {
                parts.Add(weight);
            }

            return string.Join(" • ", parts);
        }
    }

    public byte[]? ThumbnailData => Plate.Thumbnail?.Data;

    public IReadOnlyList<PlateFilamentViewModel> Filaments { get; }

    /// <summary>
    /// Why the plate cannot start; null when it can. Once the loaded spools are listed, each filament without one says so
    /// itself, as they are now.
    /// </summary>
    public string? Problem => Plate.NeedsSpools && Filaments.Any(f => f.HasSpoolOptions) ? null : Plate.Problem;

    public bool HasProblem => Problem is not null;

    /// <summary>What to load when a filament has no spool of its type; null when each has one to choose.</summary>
    public string? LoadHelp
    {
        get
        {
            var unmatched = Filaments
                .Where(f => f is { NeedsSpool: true, HasMatchingSpool: false } && (f.HasSpoolOptions || f.IsSpoolMissing))
                .ToList();
            var missing = unmatched
                .Select(f => f.Filament.Type)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return missing.Count == 0 ? null
                : $"Load {string.Join(" and ", missing)}, or "
                    + (unmatched.All(f => f.HasUsableSpool) ? "choose another loaded spool." : "set the type of a loaded spool on the printer.")
                    + " This page updates by itself.";
        }
    }

    public bool HasLoadHelp => CanStart && LoadHelp is not null;

    /// <summary>What the printer has loaded, shown with <see cref="LoadHelp"/> so nobody has to open a list to see it.</summary>
    public IReadOnlyList<SpoolOption> LoadedSpools => Filaments.FirstOrDefault(f => f.HasSpoolOptions)?.SpoolOptions ?? [];

    public bool HasLoadedSpools => LoadedSpools.Count > 0;

    /// <summary>Whether the plate can start, once every filament has a spool (<see cref="HasSpools"/>).</summary>
    public bool CanStart => Plate.Problem is null || Plate.NeedsSpools;

    /// <summary>What keeps the plate from starting, in a few words for the list of plates; null when nothing does.</summary>
    public string? Status => !CanStart ? "Cannot start now" : !HasSpools ? "Needs a spool" : null;

    public bool HasStatus => Status is not null;

    /// <summary>Whether every filament has a spool, or the connector chooses them all.</summary>
    public bool HasSpools => Filaments.All(f => !f.NeedsSpool);

    /// <summary>Shows what the printer has loaded now.</summary>
    internal void ShowSpools(IReadOnlyList<PrinterSpool> spools)
    {
        var filaments = Plate.Filaments ?? [];
        foreach (var filament in Filaments)
        {
            filament.ShowSpools(SpoolOption.For(filament.Filament, filaments, spools), spools);
        }

        Refresh();
    }

    /// <summary>
    /// The spools to start with, by filament number; null when the user changed none, so the connector matches them as the
    /// plan showed.
    /// </summary>
    internal IReadOnlyDictionary<int, SpoolChoice>? ChosenSpools() =>
        Filaments.Any(f => f.IsChosen)
            ? Filaments
                .Where(f => f is { Filament.Number: not null, SelectedSpool: not null })
                .ToDictionary(
                    f => f.Filament.Number!.Value,
                    f => new SpoolChoice(f.SelectedSpool!.Id, f.SelectedSpool.Type, f.SelectedSpool.Color))
            : null;

    /// <summary>
    /// Chooses the spools again that the user chose before the file was read again, for the filaments it still asks for in
    /// the same way.
    /// </summary>
    internal void Restore(PrintPlateViewModel previous)
    {
        if (previous.ChosenSpools() is not { } spools)
        {
            return;
        }

        // Without a list, a plan that names a spool would take it again once it is listed.
        foreach (var filament in Filaments.Where(f => f.Filament.Number is not null && (f.HasSpoolOptions || f.Filament.SpoolId is not null)))
        {
            var now = filament.Filament;
            var isSame = previous.Plate.Filaments?.Any(f => (f.Number, f.Type, f.Color, f.ToolId) == (now.Number, now.Type, now.Color, now.ToolId)) == true;
            filament.Restore(isSame ? spools.GetValueOrDefault(now.Number!.Value) : null);
        }

        Refresh();
    }

    private void Refresh()
    {
        // A start names a spool for every filament or for none.
        var isChosen = Filaments.Any(f => f.IsChosen);
        foreach (var filament in Filaments)
        {
            var sharing = filament.SelectedSpool is { } spool
                ? Filaments.Where(f => f != filament && f.SelectedSpool?.Id == spool.Id).Select(f => f.Name).ToList()
                : [];
            filament.Refresh(isChosen || Plate.NeedsSpools, sharing);
        }

        // The status, the problem and whether every filament has a spool can all have changed.
        OnPropertyChanged(string.Empty);
        SpoolsChanged?.Invoke(this, EventArgs.Empty);
    }
}
