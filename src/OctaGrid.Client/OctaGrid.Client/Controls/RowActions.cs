using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Opens a row's "More actions" menu on right-click (or the context-menu key), so the row needs no second copy of the menu.
/// </summary>
public static class RowActions
{
    /// <summary>The button whose flyout is the row's menu; while it is hidden or disabled, the row has no context menu.</summary>
    public static readonly AttachedProperty<Button?> MenuButtonProperty =
        AvaloniaProperty.RegisterAttached<Control, Button?>("MenuButton", typeof(RowActions));

    static RowActions()
    {
        MenuButtonProperty.Changed.AddClassHandler<Control>(OnMenuButtonChanged);
    }

    public static Button? GetMenuButton(Control element) => element.GetValue(MenuButtonProperty);

    public static void SetMenuButton(Control element, Button? value) => element.SetValue(MenuButtonProperty, value);

    private static void OnMenuButtonChanged(Control row, AvaloniaPropertyChangedEventArgs e)
    {
        row.RemoveHandler(Control.ContextRequestedEvent, OnContextRequested);
        if (e.NewValue is Button)
        {
            row.AddHandler(Control.ContextRequestedEvent, OnContextRequested);
        }
    }

    private static void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control row
            || GetMenuButton(row) is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Flyout: PopupFlyoutBase menu } button)
        {
            return;
        }

        // From the keyboard there is no pointer, so the menu opens where the button would open it.
        if (e.TryGetPosition(row, out _))
        {
            menu.ShowAt(row, showAtPointer: true);
        }
        else
        {
            menu.ShowAt(button);
        }

        e.Handled = true;
    }
}
