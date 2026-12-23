namespace OctaGrid.Extensions.Abstractions;

/// <summary>
/// Optional: the session remembers what its printer identifies itself with, such as a certificate, and does not connect
/// when that changes until the user agrees. Report the change as a condition with
/// <see cref="Models.PrinterCondition.IdentityToTrust"/> set. There is no capability to declare.
/// </summary>
public interface IPrinterIdentityTrust
{
    /// <summary>
    /// Trusts what the printer identifies itself with now, remembers it in place of the old one and connects again. It can
    /// be called while the printer is offline.
    /// </summary>
    /// <param name="identity">The <see cref="Models.PrinterCondition.IdentityToTrust"/> the user was shown.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the decision is stored. It does not wait for the connection.</returns>
    /// <exception cref="Models.Exceptions.ValidationException">
    /// The printer does not wait for this identity, for example because it shows another one by now. Never trust a value
    /// the user was not shown.
    /// </exception>
    /// <exception cref="Models.Exceptions.StorageUnavailableException">The decision could not be stored, so it does not hold.</exception>
    Task TrustIdentityAsync(string identity, CancellationToken cancellationToken);
}
