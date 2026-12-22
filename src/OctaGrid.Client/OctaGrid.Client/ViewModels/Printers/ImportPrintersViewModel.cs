using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>An agent the imported printers can be given to.</summary>
public sealed record ImportAgentChoice(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// One printer from an imported file: whether to import it, the name it gets, and its connector's settings as the chosen
/// agent declares them, filled from the file. Secrets the file holds are kept and not shown; the others are asked for.
/// </summary>
public partial class ImportPrinterRowViewModel : ObservableObject
{
    private readonly PrinterProfileEntry _entry;
    private readonly Dictionary<string, string> _givenSecrets;

    public ImportPrinterRowViewModel(PrinterProfileEntry entry, ConnectorDescriptor? connector, string suggestedName)
    {
        _entry = entry;
        ConnectorName = connector?.DisplayName ?? entry.ConnectorId;
        IsConnectorAvailable = connector is not null;
        Name = suggestedName;
        IsRenamed = !string.Equals(suggestedName, entry.Name, StringComparison.Ordinal);

        _givenSecrets = (entry.Secrets ?? new Dictionary<string, string>())
            .Where(kv => !string.IsNullOrEmpty(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        // The connector may have changed since the file was written: what it declares now is what is shown, so a setting
        // it added can be filled in and one it dropped is left out.
        Fields = connector?.Settings
            .Where(f => !(f.Secret && _givenSecrets.ContainsKey(f.Key)))
            .Select(f => new SettingFieldViewModel(f, InitialValue(f, entry)))
            .ToList() ?? [];

        // A printer whose connector is not there cannot be created, so it is left out unless the user picks it.
        IsSelected = IsConnectorAvailable;
    }

    /// <summary>The name in the file.</summary>
    public string OriginalName => _entry.Name;

    public string ConnectorName { get; }

    public bool IsConnectorAvailable { get; }

    /// <summary>True when the name in the file was taken and another one is suggested.</summary>
    public bool IsRenamed { get; }

    /// <summary>The connector's settings, and the secrets the file does not hold.</summary>
    public IReadOnlyList<SettingFieldViewModel> Fields { get; }

    public bool HasFields => Fields.Count > 0;

    /// <summary>How many custom actions the file holds for the printer.</summary>
    public int ActionCount => _entry.Actions?.Count ?? 0;

    public bool HasActions => ActionCount > 0;

    public string ActionsText => ActionCount == 1 ? "1 custom action in the file" : $"{ActionCount} custom actions in the file";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string? NameError { get; set; }

    public bool HasNameError => !string.IsNullOrEmpty(NameError);

    partial void OnNameChanged(string value) => NameError = null;

    /// <summary>Checks every field against its declared rules and shows what is wrong.</summary>
    public bool ValidateFields() => Fields.Select(f => f.Validate()).ToList().All(valid => valid);

    /// <summary>
    /// The profile to create, with the chosen name and the fields as shown. A printer whose connector is not available
    /// keeps the file's settings, since there is nothing to show them by.
    /// </summary>
    /// <param name="includeActions">Whether the printer gets the custom actions the file holds for it.</param>
    public PrinterProfileEntry ToEntry(bool includeActions = false)
    {
        var entry = _entry with { Name = Name.Trim(), Actions = includeActions ? _entry.Actions : null };
        if (!IsConnectorAvailable)
        {
            return entry;
        }

        var settings = new Dictionary<string, string>();
        var secrets = new Dictionary<string, string>(_givenSecrets);
        foreach (var field in Fields.Where(f => !string.IsNullOrEmpty(f.Value)))
        {
            (field.IsSecret ? secrets : settings)[field.Key] = field.Value;
        }

        return entry with { Settings = settings, Secrets = secrets };
    }

    private static string InitialValue(SettingField field, PrinterProfileEntry entry) =>
        (field.Secret ? null : entry.Settings.GetValueOrDefault(field.Key))
        ?? (field.Secret ? string.Empty : null)
        ?? field.DefaultValue
        ?? (field.Type == SettingFieldType.Boolean ? "false" : string.Empty);
}

/// <summary>
/// Shows the printers of a profile file and lets the user choose the agent, which printers to import, rename those whose
/// name is taken and fill in what the file lacks. The backend checks everything again when they are imported.
/// </summary>
public partial class ImportPrintersViewModel : ViewModelBase, IDialogParticipant<ImportPrinterProfilesRequest>, IDismissibleDialog
{
    private readonly Func<Guid?, IReadOnlyList<ConnectorDescriptor>> _connectorsOf;
    private readonly HashSet<string> _existingNames;
    private readonly PrinterProfilesFile _file;
    private readonly IReadOnlyList<object?> _initial;

    /// <param name="file">The file as the backend read it.</param>
    /// <param name="existingNames">The names of the printers already in the workspace.</param>
    /// <param name="agents">The workspace's agents. With none, the printers wait for one to be assigned.</param>
    /// <param name="connectorsOf">The connectors an agent offers; called with null when there is no agent.</param>
    /// <param name="permissions">What the user may do; custom actions are imported only by those who may send commands.</param>
    /// <param name="isExpertMode">Whether Expert mode is on; custom actions are imported only then.</param>
    public ImportPrintersViewModel(
        PrinterProfilesFile file,
        IEnumerable<string> existingNames,
        IReadOnlyList<ImportAgentChoice> agents,
        Func<Guid?, IReadOnlyList<ConnectorDescriptor>> connectorsOf,
        WorkspacePermissions? permissions = null,
        bool isExpertMode = false)
    {
        _file = file;
        _connectorsOf = connectorsOf;
        _existingNames = existingNames.Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Agents = agents;
        HasSecrets = file.Printers.Any(p => p.Secrets is { Count: > 0 });
        HasActions = file.Printers.Any(p => p.Actions is { Count: > 0 });
        var canSendCommands = (permissions ?? WorkspacePermissions.Unrestricted).CanSendCommands;
        CanIncludeActions = HasActions && canSendCommands && isExpertMode;
        ActionsLeftOutText = (HasActions, canSendCommands, isExpertMode) switch
        {
            (true, false, _) => "This file holds custom actions. They are left out, because you may not send commands to printers in this workspace.",
            (true, true, false) => "This file holds custom actions. They are left out, because Expert mode is off. To import them, turn it on under Settings > Advanced, then import again.",
            _ => null,
        };
        IncludeActions = CanIncludeActions;
        SelectedAgent = agents is [var first, ..] ? first : null;
        if (SelectedAgent is null)
        {
            Printers = BuildRows(null);
        }

        _initial = Entered();
    }

    public IReadOnlyList<ImportAgentChoice> Agents { get; }

    /// <summary>Only a workspace with several agents asks which one connects to the printers.</summary>
    public bool IsAgentChoiceVisible => Agents.Count > 1;

    /// <summary>The agent the printers are given to. Its connectors decide what each printer is asked for.</summary>
    [ObservableProperty]
    public partial ImportAgentChoice? SelectedAgent { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial IReadOnlyList<ImportPrinterRowViewModel> Printers { get; private set; } = [];

    /// <summary>True when the file holds secrets in plain text, so the user is reminded to keep it safe.</summary>
    public bool HasSecrets { get; }

    /// <summary>True when the file holds custom actions, which are G-code someone wrote.</summary>
    public bool HasActions { get; }

    /// <summary>Whether the user may import the custom actions: it takes what editing them takes.</summary>
    public bool CanIncludeActions { get; }

    /// <summary>Why the custom actions in the file are left out, or null when the user decides or there are none.</summary>
    public string? ActionsLeftOutText { get; }

    public bool AreActionsLeftOut => ActionsLeftOutText is not null;

    /// <summary>Whether the printers get the custom actions the file holds for them.</summary>
    [ObservableProperty]
    public partial bool IncludeActions { get; set; }

    // Another agent may offer other connectors, or other versions of them, so the rows are built again for it. What the
    // user already chose and named is kept.
    partial void OnSelectedAgentChanged(ImportAgentChoice? value)
    {
        var previous = Printers;
        var rows = BuildRows(value?.Id);
        for (var i = 0; i < previous.Count && i < rows.Count; i++)
        {
            rows[i].Name = previous[i].Name;
            rows[i].IsSelected = previous[i].IsSelected && rows[i].IsConnectorAvailable;
        }

        Printers = rows;
    }

    private List<ImportPrinterRowViewModel> BuildRows(Guid? agentId)
    {
        var connectors = _connectorsOf(agentId);
        var taken = new HashSet<string>(_existingNames, StringComparer.OrdinalIgnoreCase);
        var rows = _file.Printers
            .Select(entry =>
            {
                var connector = connectors.FirstOrDefault(c => string.Equals(c.Id, entry.ConnectorId, StringComparison.OrdinalIgnoreCase));
                var name = FreeName(entry.Name.Trim(), taken);
                taken.Add(name);
                return new ImportPrinterRowViewModel(entry, connector, name);
            })
            .ToList();
        foreach (var row in rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ImportPrinterRowViewModel.IsSelected))
                {
                    ConfirmCommand.NotifyCanExecuteChanged();
                }
            };
        }

        return rows;
    }

    /// <summary>The first of "name", "name (2)", "name (3)", ... that is not taken.</summary>
    internal static string FreeName(string name, IReadOnlySet<string> taken)
    {
        if (!taken.Contains(name))
        {
            return name;
        }

        for (var n = 2; ; n++)
        {
            var candidate = $"{name} ({n})";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private bool CanConfirm() => Printers.Any(p => p.IsSelected);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        var chosen = Printers.Where(p => p.IsSelected).ToList();
        if (chosen.Count == 0 || !Validate(chosen))
        {
            return;
        }

        this.ReturnResultFromOverlayDialog(new ImportPrinterProfilesRequest(chosen.Select(p => p.ToEntry(IncludeActions && CanIncludeActions)).ToList(), SelectedAgent?.Id));
    }

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(null);

    bool IDismissibleDialog.HasUnsavedChanges => !Entered().SequenceEqual(_initial);

    void IDismissibleDialog.Dismiss() => Cancel();

    private IReadOnlyList<object?> Entered() =>
    [
        SelectedAgent?.Id,
        IncludeActions,
        .. Printers.SelectMany(p => new object?[] { p.IsSelected, p.Name }.Concat(p.Fields.SelectMany(f => new object?[] { f.Key, f.Value }))),
    ];

    private bool Validate(IReadOnlyList<ImportPrinterRowViewModel> chosen)
    {
        var valid = true;
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var printer in chosen)
        {
            var name = printer.Name?.Trim() ?? string.Empty;
            printer.NameError = name switch
            {
                "" => "Enter a name.",
                _ when _existingNames.Contains(name) => "A printer with this name is already in the workspace.",
                _ when !named.Add(name) => "Another printer you import has this name.",
                _ => null,
            };

            valid &= printer.NameError is null;
            valid &= printer.ValidateFields();
        }

        return valid;
    }
}
