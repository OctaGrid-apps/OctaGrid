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

    public IReadOnlyList<ActionColorChoice> Choices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hex))]
    public partial ActionColorChoice Selected { get; set; }

    /// <summary>The chosen colour as six hex digits; null for none.</summary>
    public string? Hex => Selected?.Hex;
}

/// <summary>A danger level to choose, with who may run an action of it; null stands for the printer's own level.</summary>
public sealed record ActionDangerChoice(PrinterActionDanger? Danger, string Label)
{
    public static IReadOnlyList<ActionDangerChoice> Levels { get; } =
    [
        new(PrinterActionDanger.Low, "Low: users who may control prints run it without being asked"),
        new(PrinterActionDanger.Medium, "Medium: users who may control prints run it after confirming"),
        new(PrinterActionDanger.High, "High: only users who may send commands run it, after confirming"),
    ];

    public override string ToString() => Label;
}
