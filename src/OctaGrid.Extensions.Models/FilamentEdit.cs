namespace OctaGrid.Extensions.Models;

/// <summary>What the user set for the filament in one slot, with what they saw when they did.</summary>
/// <param name="SlotId">The <see cref="FilamentSlot.Id"/> of the slot.</param>
/// <param name="Type">
/// The new type, one of <see cref="ConnectorDescriptor.FilamentTypes"/>; null to keep the slot's type, which need not be in
/// that list, and change only the colour.
/// </param>
/// <param name="Color">The colour as six hex digits (RRGGBB).</param>
/// <param name="ExpectedType">The <see cref="FilamentSlot.Type"/> the user saw; null when none was set.</param>
/// <param name="ExpectedColor">The <see cref="FilamentSlot.Color"/> the user saw; null when none was set.</param>
public sealed record FilamentEdit(string SlotId, string? Type, string Color, string? ExpectedType, string? ExpectedColor)
{
    /// <summary>Whether the slot still holds what the user saw.</summary>
    /// <param name="type">The slot's type now; null when none is set.</param>
    /// <param name="color">The slot's colour now; null when none is set.</param>
    /// <returns>True when both are as expected. Colours are compared without regard to case.</returns>
    public bool IsFor(string? type, string? color) =>
        type == ExpectedType && string.Equals(color, ExpectedColor, StringComparison.OrdinalIgnoreCase);
}
