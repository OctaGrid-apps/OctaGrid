namespace OctaGrid.Data.Models;

/// <summary>
/// An action users changed that the printer's connector left out the last time its agent listed them, with the number of
/// days the printer was online since. Stored with the printer's status.
/// </summary>
/// <param name="ActionId">The action's id.</param>
/// <param name="Days">The days counted so far.</param>
/// <param name="CountedOn">The last day counted, so that a day counts once.</param>
public sealed record PrinterActionAbsence(string ActionId, int Days, DateOnly? CountedOn);
