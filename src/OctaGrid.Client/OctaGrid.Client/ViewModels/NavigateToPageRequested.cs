namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Sent when a page sends the user to another page of the navigation rail, for example the empty dashboard to the
/// printers page. The main view model owns the pages, so it picks the one of the given type.
/// </summary>
/// <param name="PageViewModelType">The type of the view model of the page to show.</param>
public sealed record NavigateToPageRequested(Type PageViewModelType);
