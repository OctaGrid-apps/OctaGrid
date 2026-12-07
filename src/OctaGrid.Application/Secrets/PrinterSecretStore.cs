using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Secrets;

/// <summary>
/// Encrypts and decrypts the secrets kept on a printer row. Checks no permission: callers authorize
/// the user first and never return decrypted values to a client.
/// </summary>
public sealed class PrinterSecretStore
{
    private readonly OctaGridContext _context;
    private readonly ILogger<PrinterSecretStore> _logger;
    private readonly ISecretProtector _protector;

    public PrinterSecretStore(OctaGridContext context, ISecretProtector protector, ILogger<PrinterSecretStore>? logger = null)
    {
        _context = context;
        _protector = protector;
        _logger = logger ?? NullLogger<PrinterSecretStore>.Instance;
    }

    /// <summary>Encrypts the secrets, key names included, into the printer row.</summary>
    public void Write(Printer printer, PrinterSecrets secrets) =>
        printer.StoreSecrets(secrets.IsEmpty
            ? null
            : _protector.Protect(JsonSerializer.Serialize(secrets.Values), printer.Id.ToString("N")));

    /// <summary>
    /// Decrypts a printer's secrets. Secrets that cannot be decrypted (lost key, database from another
    /// machine) count as none, so they can be entered again.
    /// </summary>
    public PrinterSecrets Read(Guid printerId, string? protectedSecrets)
    {
        if (string.IsNullOrEmpty(protectedSecrets))
        {
            return PrinterSecrets.None;
        }

        try
        {
            var json = _protector.Unprotect(protectedSecrets, printerId.ToString("N"));
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return values is null ? PrinterSecrets.None : new PrinterSecrets(values);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            // The exception carries no secret material, only why decryption failed.
            _logger.LogWarning(ex, "The saved secrets of printer {PrinterId} cannot be read; they have to be entered again", printerId);
            return PrinterSecrets.None;
        }
    }

    /// <summary>
    /// The saved secrets of a printer, for use with <paramref name="connectorId"/>. Secrets belong to the connector
    /// they were entered for, so they are never handed out for another one, whatever the caller sends.
    /// </summary>
    /// <exception cref="NotFoundException">There is no such printer.</exception>
    /// <exception cref="ValidationException"><paramref name="connectorId"/> is not the printer's connector.</exception>
    public async Task<PrinterSecrets> ReadSavedAsync(Guid printerId, string connectorId, CancellationToken cancellationToken)
    {
        var printer = await _context.Printers
            .AsNoTracking()
            .Where(p => p.Id == printerId)
            .Select(p => new { p.ConnectorId, p.ProtectedSecrets })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(nameof(Printer), printerId);

        if (!string.Equals(printer.ConnectorId, connectorId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException(
                nameof(connectorId), "The saved secrets belong to the printer's own connector; enter them again for this one.");
        }

        return Read(printerId, printer.ProtectedSecrets);
    }
}
