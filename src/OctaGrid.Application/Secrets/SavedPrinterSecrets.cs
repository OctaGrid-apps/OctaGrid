using OctaGrid.Application.Authorization;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Secrets;

/// <summary>
/// The saved secrets of a printer with the settings they were saved for. Those settings decide where the secrets are
/// sent, and only the connector knows which of them do, so a change to any of them counts as another destination.
/// </summary>
public sealed class SavedPrinterSecrets
{
    private readonly PrinterSecrets _secrets;
    private readonly IReadOnlyDictionary<string, string> _settings;

    public SavedPrinterSecrets(Guid workspaceId, IReadOnlyDictionary<string, string> settings, PrinterSecrets secrets)
    {
        WorkspaceId = workspaceId;
        _settings = settings;
        _secrets = secrets;
    }

    /// <summary>The workspace of the printer.</summary>
    public Guid WorkspaceId { get; }

    public IReadOnlyDictionary<string, string> Values => _secrets.Values;

    /// <inheritdoc cref="PrinterSecrets.With"/>
    public PrinterSecrets With(IReadOnlyDictionary<string, string>? changes) => _secrets.With(changes);

    /// <summary>
    /// Whether the secrets the user leaves alone still go where they were saved for. Any other setting counts as another
    /// destination, and so does any change to a secret: a secret wins over a setting with the same key, and one that is
    /// itself an address decides where the others go. Spaces around a value are ignored and an empty setting counts as
    /// none, because a form leaves both out.
    /// </summary>
    /// <param name="settings">The settings to use. A connection test has the entered secrets among them.</param>
    /// <param name="changes">What the user entered for the secrets, when it is not among the settings.</param>
    public bool AreFor(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string>? changes = null)
    {
        if (settings.Keys.Concat(changes?.Keys ?? []).Any(_secrets.Values.ContainsKey) || (changes is not null && Entered(changes).Count > 0))
        {
            return false;
        }

        var saved = Entered(_settings);
        var requested = Entered(settings);
        return saved.Count == requested.Count
            && saved.All(s => requested.TryGetValue(s.Key, out var value) && string.Equals(s.Value, value, StringComparison.Ordinal));
    }

    /// <summary>
    /// Refuses to let saved secrets go to another destination unless the user replaces or removes every one of them, or
    /// may read them anyway (<see cref="Permission.ExportPrinterSecrets"/>). Otherwise a user who may only replace a
    /// secret could have it sent to a server of their own.
    /// </summary>
    /// <param name="changes">What the user entered for the secrets, by key; other keys in it do not matter.</param>
    /// <returns>
    /// True when the saved secrets may go along, false when the user may not read them: then only what they entered may.
    /// </returns>
    /// <exception cref="ValidationException">A saved secret would go along that the user may not read.</exception>
    public async Task<bool> RequireMayRedirect(
        WorkspaceAccess access, Guid userId, IReadOnlyDictionary<string, string>? changes, CancellationToken cancellationToken)
    {
        if ((await access.GetPermissions(userId, WorkspaceId, cancellationToken)).Contains(Permission.ExportPrinterSecrets))
        {
            return true;
        }

        // Compared the way With applies them, whatever comparer the caller's dictionary has.
        var entered = (changes?.Keys ?? []).ToHashSet(StringComparer.Ordinal);
        if (_secrets.Keys.All(entered.Contains))
        {
            return false;
        }

        throw new ValidationException(
            nameof(UpdatePrinterRequest.Secrets),
            "The saved credentials of this printer are not sent to a new destination. Enter all of them again, or undo the change.");
    }

    private static Dictionary<string, string> Entered(IReadOnlyDictionary<string, string> settings) =>
        settings
            .Where(s => !string.IsNullOrWhiteSpace(s.Value))
            .ToDictionary(s => s.Key, s => s.Value.Trim(), StringComparer.Ordinal);
}
