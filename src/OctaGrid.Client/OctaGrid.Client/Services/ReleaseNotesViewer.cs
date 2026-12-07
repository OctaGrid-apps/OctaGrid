using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;

namespace OctaGrid.Client.Services;

public sealed class ReleaseNotesViewer : IReleaseNotesViewer
{
    public void Show(string? version, string notes)
    {
        var dark = Avalonia.Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        var background = ThemeColor("OverlayDialogBackground", dark ? Color.Parse("#171B25") : Colors.White);
        var foreground = ThemeColor("SystemControlForegroundBaseHighBrush", dark ? Colors.White : Colors.Black);
        var link = ThemeColor("NavigationRailAccentBrush", foreground);
        var html = BuildHtml(notes, dark, Hex(foreground), Hex(link));

        var dialog = new NativeWebDialog
        {
            Title = $"What's new in {version}",
            CanUserResize = true,
            DefaultBackground = background,
        };
        dialog.NavigateToString(html);

        var owner = (App.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner is not null)
        {
            dialog.Show(owner);
        }
        else
        {
            dialog.Show();
        }
    }

    /// <summary>
    /// Wraps the release notes in a page whose text follows the app theme. The page has no background of its own:
    /// the dialog's <see cref="NativeWebDialog.DefaultBackground"/> paints the window and the web view behind it.
    /// </summary>
    internal static string BuildHtml(string notes, bool dark, string foreground, string link) =>
        "<!DOCTYPE html><html><head><meta charset=\"utf-8\">" +
        $"<meta name=\"color-scheme\" content=\"{(dark ? "dark" : "light")}\">" +
        "<style>" +
        $"body {{ color: {foreground}; font-family: 'Segoe UI', system-ui, sans-serif; margin: 16px; line-height: 1.5; }}" +
        $"a {{ color: {link}; }}" +
        "code, pre { background: color-mix(in srgb, currentColor 12%, transparent); border-radius: 4px; padding: 1px 4px; }" +
        "hr { border: 0; border-top: 1px solid color-mix(in srgb, currentColor 30%, transparent); }" +
        "</style></head><body>" + notes + "</body></html>";

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>Reads a color from the theme resources for the current theme variant.</summary>
    private static Color ThemeColor(string resourceKey, Color fallback)
    {
        var app = Avalonia.Application.Current;
        return app is not null
            && app.TryGetResource(resourceKey, app.ActualThemeVariant, out var value)
            && value is ISolidColorBrush brush
                ? brush.Color
                : fallback;
    }
}
