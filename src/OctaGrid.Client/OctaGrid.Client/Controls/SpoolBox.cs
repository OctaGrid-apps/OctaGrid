using Avalonia.Controls;
using Avalonia.Input;

namespace OctaGrid.Client.Controls;

/// <summary>
/// A drop-down list whose selection the mouse wheel changes only while it is open. A closed <see cref="ComboBox"/> with
/// the focus takes the wheel, so scrolling the dialog would change which spool a print uses.
/// </summary>
public sealed class SpoolBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (IsDropDownOpen)
        {
            base.OnPointerWheelChanged(e);
        }
    }
}
