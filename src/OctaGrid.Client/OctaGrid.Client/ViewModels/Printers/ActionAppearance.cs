using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>One colour an action can be given, as six hex digits, or none.</summary>
public sealed record ActionColorChoice(string? Hex, string Label)
{
    /// <summary>The swatch's colour as <c>#RRGGBB</c>; null for none.</summary>
    public string? Swatch => Hex is null ? null : $"#{Hex}";

    public bool IsNone => Hex is null;
}

/// <summary>Picks an action's colour from a short palette, or none. A colour from elsewhere (a connector's) is kept as a choice.</summary>
public partial class ActionColorPickerViewModel : ObservableObject
{
    // Mid tones that read on the light and the dark theme alike; they are what an action stores, not the app's styling.
    public static IReadOnlyList<ActionColorChoice> Palette { get; } =
    [
        new("3FB68B", "Green"),
        new("22B8CF", "Teal"),
        new("4C9AFF", "Blue"),
        new("B07CE8", "Purple"),
        new("E36BA8", "Pink"),
        new("D64545", "Red"),
        new("F2784B", "Orange"),
        new("E0B03A", "Yellow"),
    ];

    public ActionColorPickerViewModel(string? hex, string noneLabel)
    {
        var none = new ActionColorChoice(null, noneLabel);
        ActionColorChoice? current = null;
        if (PrinterActionRules.IsColor(hex))
        {
            current = Palette.FirstOrDefault(c => string.Equals(c.Hex, hex, StringComparison.OrdinalIgnoreCase))
                      ?? new ActionColorChoice(hex!.ToUpperInvariant(), $"#{hex!.ToUpperInvariant()}");
        }

        Choices = [none, .. Palette, .. current is not null && !Palette.Contains(current) ? [current] : Array.Empty<ActionColorChoice>()];
        Selected = current ?? none;
    }

    /// <summary>Picks from another palette, and always a colour. Nothing is selected until there is one.</summary>
    public ActionColorPickerViewModel(string? hex, IReadOnlyList<ActionColorChoice> palette)
    {
        Selected = palette.FirstOrDefault(c => string.Equals(c.Hex, hex, StringComparison.OrdinalIgnoreCase))
                   ?? (PrinterActionRules.IsColor(hex) ? new ActionColorChoice(hex, $"#{hex}") : null);
        Choices = Selected is null || palette.Contains(Selected) ? palette : [.. palette, Selected];
    }

    public IReadOnlyList<ActionColorChoice> Choices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hex))]
    public partial ActionColorChoice? Selected { get; set; }

    /// <summary>The chosen colour as six hex digits; null for none.</summary>
    public string? Hex => Selected?.Hex;
}

/// <summary>
/// A danger level to choose, named by what clicking the action does; null stands for the printer's own level. Who may
/// run it is said only where other people share the workspace: in Local mode there is no one else.
/// </summary>
public sealed record ActionDangerChoice(PrinterActionDanger? Danger, string Label)
{
    public static IReadOnlyList<ActionDangerChoice> Levels { get; } =
    [
        new(PrinterActionDanger.Low, NameOf(PrinterActionDanger.Low)),
        new(PrinterActionDanger.Medium, NameOf(PrinterActionDanger.Medium)),
        new(PrinterActionDanger.High, NameOf(PrinterActionDanger.High)),
    ];

    public static string NameOf(PrinterActionDanger danger) => danger switch
    {
        PrinterActionDanger.Low => "Runs right away",
        PrinterActionDanger.Medium => "Asks first",
        _ => "Dangerous",
    };

    /// <summary>One line on what the level does, and with <paramref name="shared" /> who may run it.</summary>
    public static string Explain(PrinterActionDanger danger, bool shared)
    {
        var what = danger switch
        {
            PrinterActionDanger.Low => "No confirmation. For harmless actions, like a light.",
            PrinterActionDanger.Medium => "Asks before it runs. For actions that heat or move the printer.",
            _ => "Asks before it runs, with a warning. For actions that can damage the printer or a print.",
        };

        // Follows PrinterActionPermissions.For and the roles' permissions on the backend, which decide it.
        var who = danger >= PrinterActionDanger.High ? "Only admins and owners can run it." : "Operators can run it too.";
        return shared ? $"{what} {who}" : what;
    }

    public override string ToString() => Label;
}
