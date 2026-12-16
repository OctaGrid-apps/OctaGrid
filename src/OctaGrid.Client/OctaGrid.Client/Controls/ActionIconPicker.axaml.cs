using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls;

/// <summary>
/// A button that shows an action's icon and opens a grid of common icons to pick from. Picking one sets
/// <see cref="IconName"/>; any other Fluent icon name can still be typed in the field next to it.
/// </summary>
public partial class ActionIconPicker : UserControl
{
    public static readonly StyledProperty<string?> IconNameProperty =
        AvaloniaProperty.Register<ActionIconPicker, string?>(nameof(IconName), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string?> PreviewProperty =
        AvaloniaProperty.Register<ActionIconPicker, string?>(nameof(Preview));

    public ActionIconPicker()
    {
        InitializeComponent();
    }

    /// <summary>The Fluent icon name the action stores.</summary>
    public string? IconName
    {
        get => GetValue(IconNameProperty);
        set => SetValue(IconNameProperty, value);
    }

    /// <summary>The icon the action gets now, as an Iconify key.</summary>
    public string? Preview
    {
        get => GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    private void OnIconPicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ActionIconChoice choice })
        {
            IconName = choice.Name;
            PickButton.Flyout?.Hide();
        }
    }
}
