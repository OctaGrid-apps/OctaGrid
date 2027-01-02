using System.Globalization;
using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>Puts the dashboard's cards in the order the user chose.</summary>
internal static class DashboardSorting
{
    // "MK-2" before "MK-10".
    internal static readonly StringComparer ByName =
        StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    /// <param name="cards">The cards to sort.</param>
    /// <param name="order">The order the user chose.</param>
    /// <param name="before">What was known about printers whose new card has not heard from them yet.</param>
    public static IEnumerable<PrinterDashboardCardViewModel> Sort(
        IEnumerable<PrinterDashboardCardViewModel> cards,
        DashboardSortOrder order,
        IReadOnlyDictionary<Guid, PrinterStatusWidget> before)
    {
        return order switch
        {
            DashboardSortOrder.NeedsAttention => cards.OrderBy(c => AttentionRank(Known(c))).ThenBy(c => c.Item.Name, ByName),
            DashboardSortOrder.TimeLeft => cards
                .OrderBy(c => FinishRank(Known(c)))
                .ThenBy(c => HasJob(Known(c)) ? Known(c).RemainingTime ?? TimeSpan.MaxValue : TimeSpan.Zero)
                .ThenBy(c => c.Item.Name, ByName),
            _ => cards.OrderBy(c => c.Item.Name, ByName),
        };

        PrinterStatusWidget Known(PrinterDashboardCardViewModel card) =>
            card.Item.IsStateKnown ? card.Item : before.GetValueOrDefault(card.Item.Id, card.Item);
    }

    private static int AttentionRank(PrinterStatusWidget printer) => printer switch
    {
        { NeedsAttention: true } => AttentionItemViewModel.RankOf(printer),
        { DisplayState: UniversalPrinterState.Completed } => 10,
        _ when HasJob(printer) => 11,
        _ => 12 + IdleRank(printer),
    };

    private static int FinishRank(PrinterStatusWidget printer) => printer.DisplayState switch
    {
        UniversalPrinterState.Completed or UniversalPrinterState.Failed or UniversalPrinterState.Cancelled => 0,
        _ when HasJob(printer) => 1,
        _ => 2 + IdleRank(printer),
    };

    private static bool HasJob(PrinterStatusWidget printer) =>
        printer.DisplayState is UniversalPrinterState.Printing or UniversalPrinterState.Preparing or UniversalPrinterState.Paused;

    private static int IdleRank(PrinterStatusWidget printer) =>
        printer.DisplayState is UniversalPrinterState.Offline or UniversalPrinterState.Connecting ? 1 : 0;
}
