using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The printer being created or edited. The connector-specific inputs are not fixed properties:
/// they are <see cref="Fields"/>, built from the settings the selected connector declares.
/// </summary>
public partial class PrinterViewModel : ViewModelValidatorBase
{
    private const string EnterSecretAgain = "The connection settings or another secret changed. Enter this again, or undo the change.";

    private readonly Printer _original;
    private string? _fieldsConnectorId;
    private IReadOnlyList<ConnectorDescriptor> _connectors = [];

    public PrinterViewModel(Printer printer)
    {
        _original = printer;
        Id = printer.Id;
        Name = printer.Name;
        IsEnabled = printer.Enabled;
        ConnectorId = printer.ConnectorId;
    }

    /// <summary>Raised when the user edits a field, so dependent commands can re-check.</summary>
    public event EventHandler? FieldsChanged;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required, Length(3, 100)]
    public partial string ConnectorId { get; set; }

    /// <summary>The inputs of the selected connector. Empty when the connector is not available.</summary>
    public ObservableCollection<SettingFieldViewModel> Fields { get; } = [];

    /// <summary>
    /// Names the saved secrets that saving removes although the form has no input for them, or null when there are none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemovalNotice))]
    public partial string? RemovalNotice { get; private set; }

    public bool HasRemovalNotice => RemovalNotice is not null;

    /// <summary>The selected connector's description, or null when it is not available.</summary>
    public ConnectorDescriptor? Connector =>
        _connectors.FirstOrDefault(c => string.Equals(c.Id, ConnectorId, StringComparison.OrdinalIgnoreCase));

    [ObservableProperty]
    public partial Guid? Id { get; private set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required, Length(2, 100)]
    public partial string Name { get; set; }

    /// <summary>Tells the form which connectors exist and builds the fields of the selected one.</summary>
    public void SetConnectors(IReadOnlyList<ConnectorDescriptor> connectors)
    {
        _connectors = connectors;
        RebuildFields();
    }

    /// <summary>
    /// The saved printer whose secrets still apply to this form, or null: a new printer has none, and after
    /// switching to another connector the saved ones belong to the previous connector.
    /// </summary>
    public Guid? SavedPrinterId =>
        Id is { } id && id != Guid.Empty && string.Equals(ConnectorId, _original.ConnectorId, StringComparison.OrdinalIgnoreCase) ? id : null;

    /// <summary>True when the connection can be tested: a connector is chosen and its required fields are filled in.</summary>
    public bool CanTestConnection() =>
        Connector is not null
        && Fields.All(f => !f.Required || f.Field.Type == SettingFieldType.Boolean || f.HasSavedValue || !string.IsNullOrWhiteSpace(f.Value));

    /// <summary>
    /// All entered values, secrets included, by key; used to test the connection. A saved secret the user did
    /// not retype is not in here: the backend fills it in for <see cref="SavedPrinterId"/>. A saved secret the
    /// user is removing is in here with an empty value, which tells the backend not to fill it in.
    /// </summary>
    public Dictionary<string, string> CollectSettings()
    {
        if (SendsSavedSettings())
        {
            return [with(_original.Settings)];
        }

        var all = new Dictionary<string, string>();
        foreach (var field in Fields)
        {
            if (!string.IsNullOrWhiteSpace(field.Value))
            {
                all[field.Key] = field.Value.Trim();
            }
            else if (field.IsSavedValueRemoved)
            {
                all[field.Key] = string.Empty;
            }
        }

        foreach (var key in SecretsWithoutInput())
        {
            // A setting may have the key now; what was entered for it also replaces the secret.
            all.TryAdd(key, string.Empty);
        }

        return all;
    }

    /// <summary>
    /// Fills in the fields a found printer suggests values for. Secrets are never suggested, so what the user typed in
    /// them stays.
    /// </summary>
    public void UseSuggestedSettings(IReadOnlyDictionary<string, string> settings)
    {
        foreach (var field in Fields)
        {
            if (!field.IsSecret && settings.TryGetValue(field.Key, out var value))
            {
                field.Value = value;
            }
        }
    }

    /// <summary>Checks the name, the connector and every field, showing what is wrong.</summary>
    /// <returns>True when the printer can be saved.</returns>
    public bool ValidateAll()
    {
        Validate();
        var fieldsValid = true;
        foreach (var field in Fields)
        {
            fieldsValid &= field.Validate();
        }

        return !HasErrors && fieldsValid;
    }

    /// <summary>
    /// Whether the user has to enter the saved secrets again to change the connection, because they may not read them.
    /// The form then sends the settings as they were saved until the user changes one or a secret: a setting the connector
    /// added or dropped since would count as such a change. With a change it removes the saved secrets that have no
    /// input to enter them in again.
    /// </summary>
    public bool MustReenterSecrets { get; set; }

    /// <summary>
    /// When the connection or a secret changed, asks for every other saved secret that would be kept. The backend refuses
    /// such a change too, but cannot mark the inputs to fill in.
    /// </summary>
    /// <returns>True when a secret has to be entered again.</returns>
    public bool AskForKeptSecretsAgain()
    {
        if (!MustReenterSecrets || !ConnectionChanged())
        {
            return false;
        }

        var kept = Fields.Where(f => f.HasSavedValue && !f.IsSavedValueRemoved && string.IsNullOrWhiteSpace(f.Value)).ToList();
        foreach (var field in kept)
        {
            field.Error = EnterSecretAgain;
        }

        return kept.Count > 0;
    }

    private void AnnounceRemovedSecrets()
    {
        var removed = ConnectionChanged() ? SecretsWithoutInput().ToList() : [];
        RemovalNotice = removed.Count > 0
            ? $"Saved credentials that this connector has no input for will be removed when you save: {string.Join(", ", removed)}. Undo the change to keep them."
            : null;
    }

    private void ClearResolvedSecretRequests()
    {
        var changed = ConnectionChanged();
        foreach (var field in Fields.Where(f => f.Error == EnterSecretAgain && (f.IsSavedValueRemoved || !changed)))
        {
            field.Error = null;
        }
    }

    // A saved setting that the connector declares as a secret now counts as a change: the backend refuses it as a setting.
    private bool ConnectionChanged() => Fields.Any(f => f.IsSecret
        ? f.IsSavedValueRemoved || !string.IsNullOrWhiteSpace(f.Value) || !string.IsNullOrWhiteSpace(_original.Settings.GetValueOrDefault(f.Key))
        : (f.Value ?? string.Empty).Trim() != (_original.Settings.GetValueOrDefault(f.Key) ?? DefaultOf(f.Field)).Trim());

    private bool SendsSavedSettings() => MustReenterSecrets && SavedPrinterId is not null && !ConnectionChanged();

    private IEnumerable<string> SecretsWithoutInput() =>
        MustReenterSecrets && SavedPrinterId is not null
            ? _original.SavedSecretKeys.Where(key => !Fields.Any(f => f.IsSecret && f.Key == key))
            : [];

    private static string DefaultOf(SettingField setting) =>
        setting.DefaultValue ?? (setting.Type == SettingFieldType.Boolean ? "false" : string.Empty);

    public Printer ToPrinter()
    {
        var settings = new Dictionary<string, string>();
        var secrets = new Dictionary<string, string>();

        if (Connector is null || SendsSavedSettings())
        {
            // Nothing changed, or the connector is not available and its fields are unknown: keep what was saved. Saved
            // secrets stay as they are when none are sent.
            settings = [with(_original.Settings)];
        }
        else
        {
            foreach (var field in Fields)
            {
                if (!string.IsNullOrWhiteSpace(field.Value))
                {
                    (field.IsSecret ? secrets : settings)[field.Key] = field.Value.Trim();
                }
                else if (field.IsSavedValueRemoved)
                {
                    // An empty value asks the backend to remove the saved secret; leaving the key out keeps it.
                    secrets[field.Key] = string.Empty;
                }
            }

            foreach (var key in SecretsWithoutInput())
            {
                secrets[key] = string.Empty;
            }
        }

        return new Printer
        {
            Id = Id ?? Guid.Empty,
            Name = Name ?? "",
            ConnectorId = ConnectorId ?? "",
            Settings = settings,
            Secrets = secrets,
            Enabled = IsEnabled,
        };
    }

    partial void OnConnectorIdChanged(string value)
    {
        RebuildFields();
        OnPropertyChanged(nameof(Connector));
    }

    private bool IsTypedSecret(SettingFieldViewModel field) =>
        !string.IsNullOrWhiteSpace(field.Value) && field.Value != _original.Settings.GetValueOrDefault(field.Key);

    private void RebuildFields()
    {
        // Values already typed win over the saved ones, so switching connector keeps shared inputs
        // (such as the printer address) instead of asking for them again. A secret that was filled in from the saved
        // printer belongs to its connector and is not carried to another one. The key includes whether the field is a
        // secret, so a secret never ends up in a setting, which is saved as plain text.
        var connectorChanged = !string.Equals(_fieldsConnectorId, ConnectorId, StringComparison.OrdinalIgnoreCase);
        var typed = Fields
            .Where(f => !connectorChanged || !f.IsSecret || IsTypedSecret(f))
            .ToDictionary(f => (f.Key, f.IsSecret), f => f.Value);
        _fieldsConnectorId = ConnectorId;

        foreach (var field in Fields)
        {
            field.PropertyChanged -= OnFieldPropertyChanged;
        }

        Fields.Clear();

        var connector = Connector;
        if (connector is null)
        {
            FieldsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Saved secrets belong to the saved connector; after switching to another one they no longer apply.
        var connectorIsSaved = string.Equals(connector.Id, _original.ConnectorId, StringComparison.OrdinalIgnoreCase);
        var savedConnector = _connectors.FirstOrDefault(c => string.Equals(c.Id, _original.ConnectorId, StringComparison.OrdinalIgnoreCase));

        foreach (var setting in connector.Settings)
        {
            // A saved secret is never sent to the client, so its input starts empty and means "keep it".
            var hasSavedValue = setting.Secret && connectorIsSaved && _original.SavedSecretKeys.Contains(setting.Key);

            // A value saved as a setting before the connector declared it as a secret is filled in, so that saving the
            // printer turns it into a secret instead of losing it. Another connector does not get it.
            var usesSavedSetting = setting.Secret
                ? connectorIsSaved && !hasSavedValue
                : savedConnector?.Settings.Any(s => s.Secret && s.Key == setting.Key) != true;
            var value = typed.GetValueOrDefault((setting.Key, setting.Secret))
                        ?? (usesSavedSetting ? _original.Settings.GetValueOrDefault(setting.Key) : null)
                        ?? (setting.Secret ? string.Empty : DefaultOf(setting));
            var field = new SettingFieldViewModel(setting, value, hasSavedValue);
            field.PropertyChanged += OnFieldPropertyChanged;
            Fields.Add(field);
        }

        WarnAboutUnencryptedSecrets();
        AnnounceRemovedSecrets();
        FieldsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnFieldPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingFieldViewModel.Value) or nameof(SettingFieldViewModel.IsSavedValueRemoved))
        {
            WarnAboutUnencryptedSecrets();
            ClearResolvedSecretRequests();
            AnnounceRemovedSecrets();
        }

        if (e.PropertyName == nameof(SettingFieldViewModel.Value))
        {
            FieldsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // Only the connector knows how it encrypts, so it says so on its address fields (SettingField.EncryptedSchemes).
    private void WarnAboutUnencryptedSecrets()
    {
        var schemes = Fields.FirstOrDefault(IsUnencryptedAddress)?.Field.EncryptedSchemes;
        foreach (var field in Fields.Where(f => f.IsSecret))
        {
            var isSent = !string.IsNullOrWhiteSpace(field.Value) || (field.HasSavedValue && !field.IsSavedValueRemoved);
            field.Warning = schemes is not null && isSent
                ? $"Sent without encryption: anyone who can read the traffic between OctaGrid and the printer can copy it. Use it only on a network you trust, or set up TLS on the printer's side and enter an {schemes[0]}:// address."
                : null;
        }
    }

    private static bool IsUnencryptedAddress(SettingFieldViewModel field)
    {
        if (field.IsSecret || field.Field.EncryptedSchemes is not { Count: > 0 } schemes || string.IsNullOrWhiteSpace(field.Value))
        {
            return false;
        }

        var address = field.Value.Trim();
        return !schemes.Any(scheme => address.StartsWith($"{scheme}://", StringComparison.OrdinalIgnoreCase));
    }
}
