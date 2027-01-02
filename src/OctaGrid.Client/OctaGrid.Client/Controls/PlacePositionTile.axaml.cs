using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace OctaGrid.Client.Controls;

/// <summary>
/// A position of a place in the dashboard: its printer, or that it is empty. Its size is fixed, so what it shows is only
/// built once it is scrolled into view, and a farm with hundreds of printers opens as fast as one screen of it. The
/// button itself is always there for the keyboard and screen readers.
/// </summary>
public partial class PlacePositionTile : UserControl
{
    public PlacePositionTile()
    {
        InitializeComponent();
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    internal void FocusButton() => PositionButton.Focus();

    /// <summary>Takes the focus where it is: a scroll view would otherwise scroll to it.</summary>
    internal void FocusButtonInPlace(NavigationMethod method = NavigationMethod.Unspecified)
    {
        AddHandler(RequestBringIntoViewEvent, StayInPlace);
        PositionButton.Focus(method);
        RemoveHandler(RequestBringIntoViewEvent, StayInPlace);
    }

    private static void StayInPlace(object? sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (e.EffectiveViewport.Intersects(new Rect(Bounds.Size)))
        {
            EffectiveViewportChanged -= OnEffectiveViewportChanged;
            Contents.Bind(ContentControl.ContentProperty, this.GetObservable(DataContextProperty));
        }
    }
}
