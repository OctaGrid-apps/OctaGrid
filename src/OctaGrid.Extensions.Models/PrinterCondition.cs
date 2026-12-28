namespace OctaGrid.Extensions.Models;

/// <summary>
/// Something that is wrong with a printer right now, for example "cannot connect" or "Klipper has shut
/// down". Conditions are state, not history: every <see cref="PrinterTelemetry"/> carries the complete
/// current set, and a condition that no longer applies is simply absent. The host records when one
/// appears or disappears as a printer event.
/// </summary>
/// <param name="Code">
/// A stable, machine-readable identifier such as <c>connection.failed</c>. It identifies the condition across
/// snapshots, so a connector must reuse the same code while the same problem persists.
/// </param>
/// <param name="Severity">How serious the condition is.</param>
/// <param name="Message">A short sentence for the user.</param>
public record PrinterCondition(string Code, PrinterSeverity Severity, string Message)
{
    /// <summary>
    /// When the condition appeared or last changed its severity or message, or null when that is not known. The host
    /// sets it on the snapshots it passes on; what a connector puts here is ignored.
    /// </summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>
    /// What the printer identifies itself with now, such as the fingerprint of its certificate, when the connector waits
    /// for the user to trust it; otherwise null. The app shows it in the printer's settings with a button that trusts
    /// exactly this value. At most 128 characters; the host drops a longer one. Set it only when the session implements
    /// <c>IPrinterIdentityTrust</c>.
    /// </summary>
    public string? IdentityToTrust { get; init; }

    /// <summary>
    /// The value the printer's address setting should have, when the connector reached the printer somewhere else than the
    /// saved address and has proved that it is the same printer; otherwise null. The app offers to save exactly this value.
    /// At most 128 characters; the host drops a longer one.
    /// </summary>
    public string? SuggestedAddress { get; init; }
}
