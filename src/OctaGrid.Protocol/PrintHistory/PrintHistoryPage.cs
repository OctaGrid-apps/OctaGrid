namespace OctaGrid.Protocol.PrintHistory;

/// <summary>A page of a workspace's print history.</summary>
/// <param name="Jobs">The jobs, newest start first.</param>
/// <param name="NextCursor">
/// What to pass as <see cref="GetPrintHistoryQuery.Cursor"/> for the next page, or null when there are no more jobs.
/// Jobs that start later do not move the pages after this one. A job recorded later with an earlier start, such as a
/// print first seen after it started, is listed by its start, so pages already read do not show it.
/// </param>
public sealed record PrintHistoryPage(IReadOnlyList<PrintJobResponse> Jobs, string? NextCursor);
