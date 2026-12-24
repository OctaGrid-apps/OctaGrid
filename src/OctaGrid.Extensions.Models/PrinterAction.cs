using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>How an action is shown and run.</summary>
[JsonConverter(typeof(WireEnumConverter<PrinterActionKind>))]
public enum PrinterActionKind
{
    /// <summary>Runs once each time the user presses it, for example "Home axes" or a Klipper macro.</summary>
    [WireFallback]
    Button,

    /// <summary>
    /// Switches something on or off, for example a light. It is run with the state the user wants
    /// (<see cref="PrinterActionRun.On"/>), never as "switch over", so running it twice does no harm.
    /// </summary>
    Toggle,
}

/// <summary>How careful the user must be before running an action. Decides who may run it and how it is confirmed.</summary>
[JsonConverter(typeof(WireEnumConverter<PrinterActionDanger>))]
public enum PrinterActionDanger
{
    /// <summary>Harmless, for example a light.</summary>
    Low,

    /// <summary>Changes what the printer does, for example homing the axes or heating the bed.</summary>
    Medium,

    /// <summary>Can damage the printer or a print, or hurt someone, for example raw G-code or power off. Always confirmed.</summary>
    [WireFallback]
    High,
}

/// <summary>Where an action comes from.</summary>
[JsonConverter(typeof(WireEnumConverter<PrinterActionSource>))]
public enum PrinterActionSource
{
    /// <summary>Declared by the connector, which knows what it does (a light, power).</summary>
    BuiltIn,

    /// <summary>
    /// Found on the printer, for example a Klipper macro. The connector does not know what it does, so it usually
    /// declares no <see cref="PrinterActionDescriptor.AvailableStates"/>: the action runs only once a user chose them.
    /// </summary>
    [WireFallback]
    Discovered,

    /// <summary>Written by the user (Expert mode).</summary>
    UserDefined,
}

/// <summary>
/// Something a printer can do on request, such as switching its light or running a macro. A connector lists the actions
/// of each printer (<c>IPrinterActions</c>), the app shows them, and the agent runs only actions on that list.
/// </summary>
/// <param name="Id">Identifies the action among the printer's actions. Stable, so the app can keep the user's choices for it.</param>
/// <param name="Name">Shown on the button.</param>
/// <param name="Kind">A button or a toggle.</param>
/// <param name="Danger">Decides who may run it and how strongly the app asks for confirmation.</param>
/// <param name="AvailableStates">
/// The printer states the action may run in. The agent refuses it in any other state, checked when it starts. Empty
/// when the connector cannot tell (a macro it found, say): the action then never runs until a user chooses its states,
/// and the app shows that it needs setup.
/// </param>
public sealed record PrinterActionDescriptor(
    string Id,
    string Name,
    PrinterActionKind Kind,
    PrinterActionDanger Danger,
    [property: JsonConverter(typeof(WireEnumListConverter<UniversalPrinterState>))]
    IReadOnlyList<UniversalPrinterState> AvailableStates)
{
    /// <summary>What the action does, in a sentence for the user.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// A short fingerprint of what the action does, such as a hash of a macro's code, of at most
    /// <see cref="PrinterActionRules.MaxIdLength"/> characters; null when the connector cannot tell. Set it on actions
    /// whose code can change under the same id: when it differs from the one a user's change was made for, the app
    /// stops applying that change's danger and states, so an edited or replaced action is set up again.
    /// </summary>
    public string? Revision { get; init; }

    /// <summary>Agent fingerprint of the effective definition and target. Refresh before running if absent or unsupported.</summary>
    public string? ConfirmationRevision { get; init; }

    /// <summary>
    /// The icon: the name of a Fluent UI System icon without its size and style, such as <c>lightbulb</c>, <c>fire</c> or
    /// <c>arrow-sync</c>; the app picks the size and style. Names are listed at
    /// <see href="https://icon-sets.iconify.design/fluent/"/>. A name follows <see cref="PrinterActionRules.IsIconName"/>.
    /// The app shows a generic icon for a name it does not have or that breaks that rule, and when there is none.
    /// See <see cref="PrinterActionIcons"/> for suggestions.
    /// </summary>
    public string? Icon { get; init; }

    /// <summary>
    /// An accent colour as six hex digits (RRGGBB, see <see cref="PrinterActionRules.IsColor"/>), or null for the
    /// theme's colour. The app draws the action's icon, name and border in it, and ignores a value of another form.
    /// </summary>
    public string? Color { get; init; }

    /// <summary>Inputs the user fills in before the action runs. A toggle has none.</summary>
    public IReadOnlyList<SettingField> Parameters { get; init; } = [];

    /// <summary>For a toggle: whether it is on now; null when it is not known, and for a button.</summary>
    public bool? IsOn { get; init; }

    /// <summary>
    /// Whether the action is pinned unless a user unpins it. Pinned actions come first on the printer's page, and the first
    /// few are buttons on its dashboard card, so set it only on what people use often. It keeps its place when
    /// users pin more, until they move it.
    /// </summary>
    public bool IsPinnedByDefault { get; init; }

    /// <summary>Where the action comes from.</summary>
    public PrinterActionSource Source { get; init; } = PrinterActionSource.BuiltIn;
}

/// <summary>A request to run one of a printer's actions.</summary>
/// <param name="ActionId">The action, by <see cref="PrinterActionDescriptor.Id"/>.</param>
/// <param name="Arguments">Values for the action's parameters by <see cref="SettingField.Key"/>; empty when it has none.</param>
/// <param name="On">For a toggle: the state it should be in afterwards. Null for a button.</param>
public sealed record PrinterActionRun(string ActionId, IReadOnlyDictionary<string, string> Arguments, bool? On = null)
{
    /// <summary>The displayed action's confirmation revision, captured together with the chosen arguments and toggle state.</summary>
    public string? ConfirmedRevision { get; init; }
}
