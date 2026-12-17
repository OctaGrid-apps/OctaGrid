using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// An action a user wrote for a printer: G-code with placeholders for its parameters. Part of the printer aggregate,
/// kept in its own table and changed only through <see cref="Printer"/>. What it may contain is checked by the service
/// that saves it, and again by the agent that runs it.
/// </summary>
public sealed class PrinterUserAction
{
    // For EF.
    private PrinterUserAction()
    {
    }

    internal PrinterUserAction(Guid id) => Id = id;

    public Guid Id { get; private set; }

    /// <summary>Where the action is listed among the printer's own actions, from 0.</summary>
    public int Position { get; internal set; }

    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string? Icon { get; private set; }
    public string? Color { get; private set; }
    public string Gcode { get; private set; } = string.Empty;
    public PrinterActionDanger Danger { get; private set; }
    public List<UniversalPrinterState> AvailableStates { get; private set; } = [];
    public List<SettingField> Parameters { get; private set; } = [];

    /// <summary>What the choices of its choice parameters stand for, when they stand for numbers.</summary>
    public List<PrinterUserActionChoice> ChoiceValues { get; private set; } = [];

    internal void Set(
        string name,
        string? description,
        string? icon,
        string? color,
        string gcode,
        PrinterActionDanger danger,
        IReadOnlyList<UniversalPrinterState> availableStates,
        IReadOnlyList<SettingField> parameters,
        IReadOnlyList<PrinterUserActionChoice> choiceValues)
    {
        Name = name;
        Description = description;
        Icon = icon;
        Color = color;
        Gcode = gcode;
        Danger = danger;
        AvailableStates = [.. availableStates];
        Parameters = [.. parameters];
        ChoiceValues = [.. choiceValues];
    }
}
