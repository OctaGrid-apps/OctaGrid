namespace OctaGrid.Extensions.Models;

/// <summary>
/// Something that holds spools and feeds the printer: a multi-material unit such as an AMS, or an external spool
/// holder. See <see cref="PrinterTelemetry.FilamentUnits"/>. Two units are equal when their names, humidity and slots are.
/// </summary>
/// <param name="Name">The name to show, such as "AMS A" or "External spool"; at most 64 characters.</param>
/// <param name="Slots">The unit's slots in order, the empty ones included.</param>
public sealed record FilamentUnit(string Name, IReadOnlyList<FilamentSlot> Slots)
{
    /// <summary>The relative humidity inside the unit in percent, 1 to 100; null when the unit does not report it.</summary>
    public int? Humidity { get; init; }

    /// <summary>Whether <paramref name="other"/> has the same name, humidity and slots.</summary>
    /// <param name="other">The unit to compare with.</param>
    /// <returns>True when both show the same.</returns>
    public bool Equals(FilamentUnit? other) =>
        other is not null && Name == other.Name && Humidity == other.Humidity && Slots.SequenceEqual(other.Slots);

    /// <summary>A hash of the name and the number of slots.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => HashCode.Combine(Name, Slots.Count);
}

/// <summary>A place for one spool.</summary>
/// <param name="Number">The slot's number within its unit, from 1.</param>
/// <param name="HasSpool">Whether there is a spool in the slot.</param>
public sealed record FilamentSlot(int Number, bool HasSpool)
{
    /// <summary>
    /// Names the slot in a <see cref="FilamentEdit"/>; null when its type and colour cannot be set. Use the
    /// <see cref="PrinterSpool.Id"/> of the spool in it. Unique within the snapshot and at most 64 characters; the host clears
    /// any other, and also the id of a slot whose <see cref="Type"/> or <see cref="Color"/> it had to clean.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>The filament type, such as "PLA"; null when the slot is empty or the type is not set.</summary>
    public string? Type { get; init; }

    /// <summary>The colour as six hex digits (RRGGBB); null when the slot is empty or no colour is set.</summary>
    public string? Color { get; init; }

    /// <summary>Whether the slot's filament is in a nozzle now. A printer with several nozzles may have several.</summary>
    public bool IsLoaded { get; init; }
}
