using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Tab and Shift+Tab move row by row through a list whose rows are made only while on screen (a VirtualizingStackPanel).
/// Without it, Tab finds no row after the last one that has been made, leaves the list, and the rows further down can
/// only be reached with the mouse.
/// </summary>
public static class RowTabNavigation
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ItemsControl, bool>("IsEnabled", typeof(RowTabNavigation));

    static RowTabNavigation()
    {
        IsEnabledProperty.Changed.AddClassHandler<ItemsControl>(OnIsEnabledChanged);
    }

    public static bool GetIsEnabled(ItemsControl list) => list.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ItemsControl list, bool value) => list.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(ItemsControl list, AvaloniaPropertyChangedEventArgs e)
    {
        list.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        if (e.NewValue is true)
        {
            // Tunnel: the window's own Tab handling runs as the event bubbles back up, and would leave the list first.
            list.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None || sender is not ItemsControl list
            || TopLevel.GetTopLevel(list)?.FocusManager?.GetFocusedElement() is not Control focused
            || RowOf(list, focused) is not { } row)
        {
            return;
        }

        // The row's own next stop is left to the window's Tab handling.
        var forward = (e.KeyModifiers & KeyModifiers.Shift) == 0;
        var stopsInRow = TabStops(row);
        var at = stopsInRow.FindIndex(stop => ReferenceEquals(stop, focused) || stop.IsVisualAncestorOf(focused));
        if (at >= 0 && (forward ? at < stopsInRow.Count - 1 : at > 0))
        {
            return;
        }

        var step = forward ? 1 : -1;
        for (var index = list.IndexFromContainer(row) + step; index >= 0 && index < list.ItemCount; index += step)
        {
            // Makes the row if it was not on screen.
            list.ScrollIntoView(index);
            var stops = list.ContainerFromIndex(index) is { } container ? TabStops(container) : [];
            if (stops.Count > 0)
            {
                (forward ? stops[0] : stops[^1]).Focus(NavigationMethod.Tab, e.KeyModifiers);
                e.Handled = true;
                return;
            }
        }
    }

    private static Control? RowOf(ItemsControl list, Control focused)
    {
        var panel = list.ItemsPanelRoot;
        return panel is null
            ? null
            : focused.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.GetVisualParent(), panel));
    }

    private static List<InputElement> TabStops(Control row) =>
        row.GetVisualDescendants()
            .OfType<InputElement>()
            .Where(e => e.Focusable && e.IsEffectivelyVisible && e.IsEffectivelyEnabled && KeyboardNavigation.GetIsTabStop(e))
            .ToList();
}
