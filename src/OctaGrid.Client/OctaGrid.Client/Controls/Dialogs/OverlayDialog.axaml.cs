using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Controls.Dialogs;

/// <summary>
/// A dialog control that displays content over the main application interface.
///
/// This control provides:
/// - An optional semi-transparent overlay background (black with 50% opacity by default)
/// - A header area (inherited from HeaderedContentControl)
/// - Esc to dismiss <see cref="IDismissibleDialog"/> content
/// - The keyboard focus while it is open, given back when it closes
///
/// It works with the TaskCompletionSource to support await/async dialog patterns,
/// allowing callers to wait for user interaction before continuing.
/// </summary>
public partial class OverlayDialog : HeaderedContentControl
{
    /// <summary>
    /// The task completion source used to signal when the dialog is closed.
    ///
    /// The dialog's closing operation is linked to this object — when Close() is called,
    /// it completes the task with the specified result, allowing the awaiter to continue.
    /// </summary>
    private readonly TaskCompletionSource<object?> _tcs;

    private TopLevel? _topLevel;

    // What had the focus when the dialog opened, or before the dialog that led to this one.
    private InputElement? _previousFocus;

    private static readonly AttachedProperty<HeldKeys?> HeldKeysProperty =
        AvaloniaProperty.RegisterAttached<OverlayDialog, TopLevel, HeldKeys?>("HeldKeys");

    // Where a closed dialog still has to return the focus to.
    private static readonly AttachedProperty<WeakReference<InputElement>?> PendingFocusProperty =
        AvaloniaProperty.RegisterAttached<OverlayDialog, TopLevel, WeakReference<InputElement>?>("PendingFocus");

    static OverlayDialog()
    {
        FocusableProperty.OverrideDefaultValue<OverlayDialog>(true);
        IsTabStopProperty.OverrideDefaultValue<OverlayDialog>(false);
        KeyboardNavigation.TabNavigationProperty.OverrideDefaultValue<OverlayDialog>(KeyboardNavigationMode.Cycle);
    }

    /// <summary>
    /// Creates a new OverlayDialog and uses the provided task completion source.
    ///
    /// Called internally by the DialogHost or when a dialog needs to be tied to
    /// an existing awaitable task (e.g., when starting an asynchronous dialog operation).
    /// </summary>
    /// <param name="tcs">The task completion source to use for signaling dialog closure</param>
    public OverlayDialog(TaskCompletionSource<object?> tcs)
    {
        _tcs = tcs;
    }

    /// <summary>
    /// Creates a new OverlayDialog and creates its own task completion source.
    ///
    /// This is useful when creating the dialog directly without external coordination.
    /// The dialog can still be awaited by accessing the Task property on the TCS.
    /// </summary>
    public OverlayDialog()
    {
        _tcs = new TaskCompletionSource<object?>();
    }

    /// <summary>
    /// Gets or sets the brush used to draw the overlay background.
    ///
    /// This fills the area behind the dialog content, dimming the main UI
    /// to draw attention to the dialog. You can customize the appearance
    /// by setting a different brush (e.g., different color or opacity).
    /// The control theme sets it to <c>OverlayDialogScrimBrush</c>: a brush is not a compile-time constant, so it
    /// cannot be the generated property's default.
    /// </summary>
    [GeneratedStyledProperty]
    public partial IBrush? OverlayBrush { get; set; }

    /// <summary>
    /// Closes the dialog and returns the specified result to the awaiter.
    ///
    /// Closing a dialog that is already closed does nothing.
    /// </summary>
    /// <param name="result">The value to return when the dialog completes</param>
    public void Close(object? result)
    {
        _tcs.TrySetResult(result);
    }

    /// <summary>Starts listening for keys on the whole window, so they reach the dialog wherever the focus is.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is null)
        {
            return;
        }

        _previousFocus = IsFocusNowhere(_topLevel)
            ? PendingFocus(_topLevel)
            : OutsidePopups(_topLevel.FocusManager?.GetFocusedElement() as InputElement);

        IgnoreHeldKeys(_topLevel);
        _topLevel.AddHandler(KeyDownEvent, OnTopLevelPreviewKeyDown, RoutingStrategies.Tunnel);
        _topLevel.AddHandler(KeyDownEvent, OnTopLevelKeyDown);
    }

    /// <summary>Stops listening for keys and gives the focus back to where it was before the dialog opened.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_topLevel is not { } topLevel)
        {
            return;
        }

        _topLevel = null;
        topLevel.RemoveHandler(KeyDownEvent, OnTopLevelPreviewKeyDown);
        topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        IgnoreHeldKeys(topLevel);

        if (_previousFocus is { } previous)
        {
            _previousFocus = null;
            topLevel.SetValue(PendingFocusProperty, new WeakReference<InputElement>(previous));

            // The focused content is still being removed here, which clears the focus again.
            Dispatcher.UIThread.Post(() => RestoreFocus(topLevel, previous), DispatcherPriority.Input);
        }
    }

    /// <summary>Moves the focus into the dialog, unless its content has already taken it.</summary>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        if (IsTopmost && !HoldsFocus())
        {
            FocusContent();
        }
    }

    private bool IsTopmost => Parent is not Panel layer || layer.Children.OfType<OverlayDialog>().LastOrDefault() == this;

    /// <summary>
    /// Starts following which key is held in each window. Called before the first dialog exists, because the key that
    /// opens a dialog goes down before it.
    /// </summary>
    internal static void FollowHeldKeys()
    {
        KeyDownEvent.AddClassHandler<TopLevel>(OnWindowKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyUpEvent.AddClassHandler<TopLevel>(OnWindowKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);

        // The key-up goes to the window that became active, such as a file picker.
        WindowBase.IsActiveProperty.Changed.AddClassHandler<WindowBase>((window, _) => window.ClearValue(HeldKeysProperty));
    }

    private static void OnWindowKeyDown(TopLevel window, KeyEventArgs e)
    {
        if (e.Key == Key.None)
        {
            return;
        }

        if (window.GetValue(HeldKeysProperty) is not { } keys)
        {
            keys = new HeldKeys();
            window.SetValue(HeldKeysProperty, keys);
        }

        // One press of Esc closes one thing: a dropdown, an edit or a dialog.
        var isRepeat = !keys.Down.Add(e.Key);
        if ((isRepeat && e.Key == Key.Escape) || keys.Ignored.Contains(e.Key))
        {
            e.Handled = true;
        }
    }

    private static void OnWindowKeyUp(TopLevel window, KeyEventArgs e)
    {
        if (window.GetValue(HeldKeysProperty) is { } keys)
        {
            keys.Down.Remove(e.Key);
            keys.Ignored.Remove(e.Key);
        }
    }

    /// <summary>
    /// Ignores the keys that are held now until they are released, because their repeats were not meant for what takes
    /// the focus next.
    /// </summary>
    internal static void IgnoreHeldKeys(TopLevel window)
    {
        if (window.GetValue(HeldKeysProperty) is { } keys)
        {
            keys.Ignored.UnionWith(keys.Down);
        }
    }

    private static InputElement? PendingFocus(TopLevel window) =>
        window.GetValue(PendingFocusProperty) is { } pending && pending.TryGetTarget(out var element) ? element : null;

    // A menu item is gone once its menu closes, so the focus has to return to the control that opened the menu.
    private static InputElement? OutsidePopups(InputElement? focused)
    {
        var result = focused;
        for (StyledElement? element = focused; element is not null; element = element.Parent)
        {
            if (element is Popup popup)
            {
                var owner = popup.PlacementTarget ?? popup.Parent as Control;

                // A right-clicked row shows the menu of its button at the pointer, so the popup knows only the row.
                result = (owner is null ? null : RowActions.GetMenuButton(owner) ?? owner) ?? result;
            }
        }

        // The owner of a context menu can be a panel around the control that had the focus.
        return result is { Focusable: false }
            ? FocusManager.FindFirstFocusableElement(result) as InputElement ?? result
            : result;
    }

    // Shows the focus ring only to a user who is already navigating with the keyboard.
    private static NavigationMethod MethodFor(InputElement? previous) =>
        previous is not null && previous.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;

    private void FocusContent()
    {
        // A dialog that Esc cannot dismiss needs a deliberate answer, so none of its buttons is one key press away.
        var first = Content is IDismissibleDialog
            ? FocusManager.FindFirstFocusableElement(this) as InputElement
            : null;
        (first ?? this).Focus(MethodFor(_previousFocus));
    }

    // A dropdown or flyout opened from the dialog lives in a popup, which only the logical tree ties to the dialog.
    private bool HoldsFocus()
    {
        var element = _topLevel?.FocusManager?.GetFocusedElement() as Visual;
        while (element is not null && element != this)
        {
            element = element is OverlayPopupHost or PopupRoot
                ? element.Parent as Visual
                : element.GetVisualParent();
        }

        return element is not null;
    }

    private void OnTopLevelPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // The focused control can disappear, such as a deleted row. Tab would then walk the page behind the dialog.
        if (e.Key == Key.Tab && !e.Handled && IsTopmost && !HoldsFocus())
        {
            FocusContent();
            e.Handled = true;
        }
    }

    // Runs after the focused control, so one that uses the key itself, such as an open dropdown, keeps it.
    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsTopmost && e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            // Handled before the dialog closes: the one beneath it is topmost from then on and gets this event too.
            e.Handled = true;
            Dismiss();
        }
    }

    private async void Dismiss()
    {
        // Until the content's view is shown, the content cannot find the dialog to close.
        if (!IsLoaded || Content is not IDismissibleDialog { CanDismiss: true } content)
        {
            return;
        }

        if (content.HasUnsavedChanges)
        {
            var discard = new ConfirmViewModel("Your changes are not saved and will be lost.", "Discard", cancelText: "Keep editing");
            if (await content.ShowOverlayDialogAsync("Discard changes?", discard) != true)
            {
                return;
            }
        }

        content.Dismiss();
    }

    private static void RestoreFocus(TopLevel topLevel, InputElement previous)
    {
        if (!IsFocusNowhere(topLevel))
        {
            return;
        }

        if (previous.Focus(MethodFor(previous)))
        {
            topLevel.ClearValue(PendingFocusProperty);
            return;
        }

        // The button that opened the dialog is disabled until its command ends, which is after the dialog closes.
        previous.PropertyChanged += FocusWhenEnabled;

        void FocusWhenEnabled(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != IsEffectivelyEnabledProperty || !previous.IsEffectivelyEnabled)
            {
                return;
            }

            previous.PropertyChanged -= FocusWhenEnabled;
            if (IsFocusNowhere(topLevel))
            {
                previous.Focus();
                topLevel.ClearValue(PendingFocusProperty);
            }
        }
    }

    private static bool IsFocusNowhere(TopLevel topLevel) =>
        topLevel.FocusManager?.GetFocusedElement() is not { } focused || focused == topLevel;

    private sealed class HeldKeys
    {
        public HashSet<Key> Down { get; } = [];

        /// <summary>
        /// Keys that were down when a dialog opened or closed, or when a name box opened in one. Their repeats were not
        /// meant for what has the focus now.
        /// </summary>
        public HashSet<Key> Ignored { get; } = [];
    }
}
