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
    /// Whether a connection test with these settings still sends the saved secrets where they were saved for. Any other
    /// setting counts as another destination, and so does any change to a secret: a secret wins over a setting with the
    /// same key, and one that is itself an address decides where the others go. Spaces around a value are ignored and an
    /// empty setting counts as none, because a form leaves both out.
    /// </summary>
    /// <param name="settings">The settings to test, with the entered secrets among them.</param>
    public bool AreForTest(IReadOnlyDictionary<string, string> settings) =>
        !settings.Keys.Any(_secrets.Values.ContainsKey) && SameSettings(settings);

    /// <summary>The same as <see cref="AreForTest"/> for saving, where the entered secrets are apart from the settings.</summary>
    /// <param name="settings">The settings to save.</param>
    /// <param name="changes">What the user entered for the secrets, as <see cref="With"/> applies it.</param>
    public bool AreForUpdate(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string>? changes) =>
        !(changes ?? new Dictionary<string, string>()).Any(c => _secrets.Values.ContainsKey(c.Key) || !string.IsNullOrEmpty(c.Value))
        && SameSettings(settings);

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

    private bool SameSettings(IReadOnlyDictionary<string, string> settings)
    {
        var saved = Entered(_settings);
        var requested = Entered(settings);
        return saved.Count == requested.Count
            && saved.All(s => requested.TryGetValue(s.Key, out var value) && string.Equals(s.Value, value, StringComparison.Ordinal));
    }

    private static Dictionary<string, string> Entered(IReadOnlyDictionary<string, string> settings) =>
        settings
            .Where(s => !string.IsNullOrWhiteSpace(s.Value))
            .ToDictionary(s => s.Key, s => s.Value.Trim(), StringComparer.Ordinal);
}
