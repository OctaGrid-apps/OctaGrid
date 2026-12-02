using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;

namespace OctaGrid.Client.Controls;

/// <summary>
/// What a page shows instead of blank space when it has nothing to show yet: an icon, a title, a message that says
/// what to do, and the action that does it as <see cref="ContentControl.Content" /> (usually a button).
/// </summary>
public partial class EmptyState : ContentControl
{
    /// <summary>Gets or sets the optional icon shown above the title.</summary>
    [GeneratedStyledProperty]
    public partial StreamGeometry? Icon { get; set; }

    /// <summary>Gets or sets the text under the title that says what to do next.</summary>
    [GeneratedStyledProperty]
    public partial string? Message { get; set; }

    /// <summary>Gets or sets the short title that says what is missing.</summary>
    [GeneratedStyledProperty]
    public partial string? Title { get; set; }

    // The title and message are template parts, which screen readers do not reach, so the control itself is the
    // element they announce: a group named by the title (AutomationProperties.Name and HelpText, set by its theme).
    protected override AutomationPeer OnCreateAutomationPeer() => new EmptyStateAutomationPeer(this);

    private sealed class EmptyStateAutomationPeer : ControlAutomationPeer
    {
        public EmptyStateAutomationPeer(EmptyState owner)
            : base(owner)
        {
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;
    }
}
